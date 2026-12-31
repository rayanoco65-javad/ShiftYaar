using ShiftYar.Application.Features.ShiftModel.OrTools;
using ShiftYar.Application.Features.ShiftModel.OrTools.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class OrToolsCPSatSchedulerTests
{
    [Fact]
    public void Optimize_WithDepartmentDefaultsAndAllRules_FindsFeasibleSolutionAndRespectsConstraints()
    {
        // 10 days starting Tuesday 2026-12-22 (1 Dey 1405), Friday 2026-12-25 is holiday, Tuesday 2026-12-29 is non-Friday holiday
        var startDate = new DateTime(2026, 12, 22);
        var endDate = startDate.AddDays(9);

        var constraints = new OrToolsConstraints
        {
            DepartmentId = 1,
            StartDate = startDate,
            EndDate = endDate,
            IncludeNightBeforeNonFridayHoliday = false,
            HolidayDates = new HashSet<DateTime>
            {
                new(2026, 12, 25), // Friday
                new(2026, 12, 29)  // Non-Friday holiday
            },
            GlobalConstraints = new OrToolsGlobalConstraints
            {
                MaxShiftsPerDay = 1
            },
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = true, // حتی با فعال بودن پیش‌فرض دپارتمان نباید مسأله ناممکن شود
                EnforceMaxConsecutiveShifts = true,
                EnforceSpecialtyCapacity = true,
                EnforceProductivityHours = true,
                AllowEveningAfterNightShift = false,
                AllowNightShiftAfterNightShift = false
            },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftIndex = 0,
                    ShiftLabel = ShiftLabel.Morning,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftIndex = 1,
                    ShiftLabel = ShiftLabel.Evening,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 3,
                    ShiftIndex = 2,
                    ShiftLabel = ShiftLabel.Night,
                    DurationMinutes = 720,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = Enumerable.Range(1, 6).Select(id => new OrToolsUserConstraint
            {
                UserId = id,
                UserIndex = id - 1,
                UserName = $"User {id}",
                IsActive = true,
                Gender = id % 2 == 0 ? UserGender.Female : UserGender.Male,
                GenderIndex = id % 2 == 0 ? 1 : 0,
                SpecialtyId = 1,
                ShiftType = ShiftTypes.RotatingShift,
                ShiftSubType = ShiftSubTypes.ThreeShifts,
                AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
                MaxConsecutiveShifts = 3,
                MinRestDaysBetweenShifts = 1,
                MaxShiftsPerWeek = 5,
                MaxNightShiftsPerMonth = 5,
                ProductivityRequiredHours = 12, // کمتر از ساعات پوشش واقعی، تا مطمئن شویم اضافه کار اجباری باعث Infeasible نمی‌شود
                OvertimeConsent = false,
                HadNightShiftOnPreviousDay = id == 1, // کاربر ۱ در آخرین روز ماه قبل شب بوده
                UnavailableDateIndices = id == 2 ? new List<int> { 0, 1 } : new List<int>(), // کاربر ۲ روز ۰ و ۱ مرخصی دارد
                RequiredShiftSlots = id == 3 ? new List<(int, ShiftLabel)> { (2, ShiftLabel.Night) } : new List<(int, ShiftLabel)>()
            }).ToList()
        };

        var scheduler = new OrToolsCPSatScheduler(constraints, new OrToolsParameters
        {
            MaxTimeInSeconds = 10,
            NumSearchWorkers = 2
        });

        var solution = scheduler.Optimize();

        Assert.True(
            solution.Status == OrToolsSolverStatus.Optimal || solution.Status == OrToolsSolverStatus.Feasible,
            $"Expected Optimal/Feasible, got {solution.Status}: {string.Join("; ", solution.Violations)}");

        // ۳ شیفت در روز × ۱۰ روز = ۳۰ انتساب کامل
        Assert.Equal(30, solution.Assignments.Count);

        // کاربر ۱ در روز اول نباید شیفت بگیرد (چون روز قبل شب بوده)
        Assert.DoesNotContain(solution.Assignments.Values, a => a.UserId == 1 && a.Date.Date == startDate);

        // کاربر ۲ در روز ۰ و ۱ نباید شیفت بگیرد
        Assert.DoesNotContain(solution.Assignments.Values, a => a.UserId == 2 && (a.Date.Date == startDate || a.Date.Date == startDate.AddDays(1)));

        // کاربر ۳ باید در روز ۲ شیفت شب داشته باشد
        Assert.Contains(solution.Assignments.Values, a => a.UserId == 3 && a.Date.Date == startDate.AddDays(2) && a.ShiftLabel == ShiftLabel.Night);
    }

    [Fact]
    public void Optimize_DistributesOvertimeProportionallyToSeniorityPreference()
    {
        var startDate = new DateTime(2026, 12, 22);
        var endDate = startDate.AddDays(9); // 10 days, 2 shifts/day = 20 shifts * 6h = 120h total

        var constraints = new OrToolsConstraints
        {
            DepartmentId = 1,
            StartDate = startDate,
            EndDate = endDate,
            EnableOvertimeDistributionBySeniority = true,
            OvertimePreferenceType = 0, // علاقه‌مند به اضافه کار: سابقه بیشتر = اضافه کار بیشتر
            OvertimeSeniorityDistributionSlope = 1.0,
            GlobalConstraints = new OrToolsGlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMaxConsecutiveShifts = true,
                EnforceSpecialtyCapacity = true,
                EnforceProductivityHours = true
            },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 1, ShiftIndex = 0, ShiftLabel = ShiftLabel.Morning, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = 1 } }
                },
                new()
                {
                    ShiftId = 2, ShiftIndex = 1, ShiftLabel = ShiftLabel.Evening, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = 1 } }
                }
            },
            UserConstraints = new List<OrToolsUserConstraint>
            {
                new()
                {
                    UserId = 1, UserIndex = 0, UserName = "Senior", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6,
                    ProductivityRequiredHours = 18, ExperienceYears = 15, OvertimeConsent = true
                },
                new()
                {
                    UserId = 2, UserIndex = 1, UserName = "Junior", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6,
                    ProductivityRequiredHours = 18, ExperienceYears = 1, OvertimeConsent = true
                },
                new()
                {
                    UserId = 3, UserIndex = 2, UserName = "NoConsent", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6,
                    ProductivityRequiredHours = 18, ExperienceYears = 5, OvertimeConsent = false
                }
            }
        };

        var scheduler = new OrToolsCPSatScheduler(constraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 2 });
        var solution = scheduler.Optimize();

        Assert.True(solution.Status == OrToolsSolverStatus.Optimal || solution.Status == OrToolsSolverStatus.Feasible);

        var seniorCount = solution.Assignments.Values.Count(a => a.UserId == 1);
        var juniorCount = solution.Assignments.Values.Count(a => a.UserId == 2);
        var noConsentCount = solution.Assignments.Values.Count(a => a.UserId == 3);

        // کاربر بدون رضایت اضافه‌کار نباید از کاربر باسابقهٔ متقاضی بیشتر کار کند
        Assert.True(seniorCount >= juniorCount, $"Expected Senior ({seniorCount}) >= Junior ({juniorCount})");
        Assert.True(seniorCount >= noConsentCount, $"Expected Senior ({seniorCount}) >= NoConsent ({noConsentCount})");
    }

    [Fact]
    public void Optimize_NightOnDayBeforeApprovedMorningSlot_EnforcesAdjacentRestWhenOnlyNextDayIsRequired()
    {
        var startDate = new DateTime(2026, 12, 22);
        var endDate = startDate.AddDays(1);

        var constraints = new OrToolsConstraints
        {
            DepartmentId = 1,
            StartDate = startDate,
            EndDate = endDate,
            GlobalConstraints = new OrToolsGlobalConstraints { MaxShiftsPerDay = 2 },
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMaxConsecutiveShifts = true,
                EnforceSpecialtyCapacity = true,
                AllowEveningAfterNightShift = false,
                AllowNightShiftAfterNightShift = false
            },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 1, ShiftIndex = 0, ShiftLabel = ShiftLabel.Morning, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 2, ShiftIndex = 1, ShiftLabel = ShiftLabel.Night, DurationMinutes = 720,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = 1 } }
                }
            },
            UserConstraints = new List<OrToolsUserConstraint>
            {
                new()
                {
                    UserId = 1, UserIndex = 0, UserName = "User1", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Night | UserShiftPermission.MorningNightSameDay,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6,
                    ExactNightShiftCount = 1,
                    RequiredShiftSlots = new List<(int DateIndex, ShiftLabel Label)> { (1, ShiftLabel.Morning) }
                },
                new()
                {
                    UserId = 2, UserIndex = 1, UserName = "User2", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Night | UserShiftPermission.MorningNightSameDay,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6,
                    ExactNightShiftCount = 1
                }
            }
        };

        var scheduler = new OrToolsCPSatScheduler(constraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 1 });
        var solution = scheduler.Optimize();

        Assert.True(solution.Status == OrToolsSolverStatus.Optimal || solution.Status == OrToolsSolverStatus.Feasible);
        var u1Day0Night = solution.Assignments.Values.Any(a => a.UserId == 1 && a.Date.Date == startDate && a.ShiftLabel == ShiftLabel.Night);
        var u1Day1Morning = solution.Assignments.Values.Any(a => a.UserId == 1 && a.Date.Date == endDate && a.ShiftLabel == ShiftLabel.Morning);
        Assert.False(u1Day0Night);
        Assert.True(u1Day1Morning);
    }

    [Fact]
    public void Optimize_EnforcesSameDayComboPermission_DoesNotDoubleBookSingleShiftUsers()
    {
        var startDate = new DateTime(2026, 12, 22);
        var constraints = new OrToolsConstraints
        {
            DepartmentId = 1,
            StartDate = startDate,
            EndDate = startDate,
            GlobalConstraints = new OrToolsGlobalConstraints { MaxShiftsPerDay = 2 },
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMaxConsecutiveShifts = true,
                EnforceSpecialtyCapacity = true
            },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 1, ShiftIndex = 0, ShiftLabel = ShiftLabel.Morning, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = 1 } }
                },
                new()
                {
                    ShiftId = 2, ShiftIndex = 1, ShiftLabel = ShiftLabel.Evening, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = 1 } }
                }
            },
            UserConstraints = new List<OrToolsUserConstraint>
            {
                new()
                {
                    UserId = 1, UserIndex = 0, UserName = "SingleShiftA", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6
                },
                new()
                {
                    UserId = 2, UserIndex = 1, UserName = "SingleShiftB", IsActive = true, SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 5, MaxShiftsPerWeek = 6
                }
            }
        };

        var scheduler = new OrToolsCPSatScheduler(constraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 1 });
        var solution = scheduler.Optimize();

        Assert.True(solution.Status == OrToolsSolverStatus.Optimal || solution.Status == OrToolsSolverStatus.Feasible);
        Assert.Single(solution.Assignments.Values, a => a.UserId == 1);
        Assert.Single(solution.Assignments.Values, a => a.UserId == 2);
    }
}
