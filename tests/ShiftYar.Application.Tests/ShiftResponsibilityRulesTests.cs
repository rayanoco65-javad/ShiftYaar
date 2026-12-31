using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.OrTools;
using ShiftYar.Application.Features.ShiftModel.OrTools.Models;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static ShiftYar.Domain.Enums.DepartmentModel.DepartmentEnums;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class ShiftResponsibilityRulesTests
{
    [Fact]
    public void ResponsibilityRequirement_ForDay_WeekdayAndHoliday()
    {
        var req = new ResponsibilityRequirement
        {
            DepartmentResponsibilityId = 1,
            ResponsibilityTitle = "اسکراب اول",
            RequiredMaleCount = 1,
            RequiredFemaleCount = 1,
            RequiredTotalCount = 2,
            HolidayRequiredMaleCount = 0,
            HolidayRequiredFemaleCount = 1,
            HolidayRequiredTotalCount = 1
        };

        var weekday = req.ForDay(isHoliday: false);
        Assert.Equal(1, weekday.RequiredMaleCount);
        Assert.Equal(1, weekday.RequiredFemaleCount);
        Assert.Equal(2, weekday.RequiredTotalCount);

        var holiday = req.ForDay(isHoliday: true);
        Assert.Equal(0, holiday.RequiredMaleCount);
        Assert.Equal(1, holiday.RequiredFemaleCount);
        Assert.Equal(1, holiday.RequiredTotalCount);
    }

    [Fact]
    public void CanPerformResponsibility_AllowsDefaultRoleForAnyUser_AndEnforcesSpecificRole()
    {
        var user = new UserConstraint
        {
            UserId = 1,
            UserName = "علی رضایی",
            ResponsibilityIds = new HashSet<int> { 101 } // فقط اسکراب اول
        };

        // نقش غیراستاندارد با شناسه ۱۰۱ -> مجاز
        Assert.True(user.CanPerformResponsibility(101, isDefault: false));

        // نقش غیراستاندارد با شناسه ۱۰۲ (اسکراب دوم) که کاربر ندارد -> غیرمجاز
        Assert.False(user.CanPerformResponsibility(102, isDefault: false));

        // نقش پیش‌فرض (سیرکولر با شناسه ۱۰۳) -> برای همه پرسنل مجاز است
        Assert.True(user.CanPerformResponsibility(103, isDefault: true));
    }

    [Fact]
    public void AssignResponsibilitiesToSlot_AssignsPrioritizedRolesAndFallbackDefault()
    {
        // آماده‌سازی کاربران
        var users = new List<UserConstraint>
        {
            new() { UserId = 1, UserName = "سارا", Gender = UserGender.Female, ResponsibilityIds = new HashSet<int> { 101, 102 } }, // اسکراب ۱ و ۲
            new() { UserId = 2, UserName = "رضا", Gender = UserGender.Male, ResponsibilityIds = new HashSet<int> { 102 } },       // اسکراب ۲
            new() { UserId = 3, UserName = "مریم", Gender = UserGender.Female, ResponsibilityIds = new HashSet<int>() },          // فقط سیرکولر (پیش‌فرض)
            new() { UserId = 4, UserName = "حسین", Gender = UserGender.Male, ResponsibilityIds = new HashSet<int>() }            // فقط سیرکولر (پیش‌فرض)
        };

        // نیازهای شیفت اتاق عمل:
        // ۱- اسکراب اول (اولویت ۱۰، تعداد ۱)
        // ۲- اسکراب دوم (اولویت ۵، تعداد ۱)
        // ۳- سیرکولر (پیش‌فرض، تعداد ۱ حداقل)
        var shiftReq = new ShiftRequirement
        {
            ShiftId = 1,
            ShiftLabel = ShiftLabel.Morning,
            ResponsibilityRequirements = new List<ResponsibilityRequirement>
            {
                new() { DepartmentResponsibilityId = 101, ResponsibilityTitle = "اسکراب اول", Priority = 10, RequiredTotalCount = 1 },
                new() { DepartmentResponsibilityId = 102, ResponsibilityTitle = "اسکراب دوم", Priority = 5, RequiredTotalCount = 1 },
                new() { DepartmentResponsibilityId = 103, ResponsibilityTitle = "سیرکولر", Priority = 1, IsDefault = true, RequiredTotalCount = 1 }
            }
        };

        var assignments = new List<SaShiftAssignment>
        {
            new() { UserId = 1, ShiftId = 1, Date = new DateTime(2026, 10, 10) },
            new() { UserId = 2, ShiftId = 1, Date = new DateTime(2026, 10, 10) },
            new() { UserId = 3, ShiftId = 1, Date = new DateTime(2026, 10, 10) },
            new() { UserId = 4, ShiftId = 1, Date = new DateTime(2026, 10, 10) }
        };

        ShiftResponsibilityRules.AssignResponsibilitiesToSlot(
            assignments,
            shiftReq,
            new DateTime(2026, 10, 10),
            isHoliday: false,
            users,
            defaultDepartmentResponsibilityId: 103);

        // کاربر ۱ تنها کسی بود که اسکراب ۱ بلد بود -> باید اسکراب ۱ بگیرد
        Assert.Equal(101, assignments.First(a => a.UserId == 1).ResponsibilityId);

        // کاربر ۲ اسکراب ۲ بلد بود -> باید اسکراب ۲ بگیرد
        Assert.Equal(102, assignments.First(a => a.UserId == 2).ResponsibilityId);

        // کاربران ۳ و ۴ باید نقش پیش‌فرض سیرکولر (۱۰۳) بگیرند
        Assert.Equal(103, assignments.First(a => a.UserId == 3).ResponsibilityId);
        Assert.Equal(103, assignments.First(a => a.UserId == 4).ResponsibilityId);
    }

    [Fact]
    public void AssignResponsibilitiesToSlot_RespectsGenderBreakdown()
    {
        var users = new List<UserConstraint>
        {
            new() { UserId = 1, UserName = "سارا", Gender = UserGender.Female, ResponsibilityIds = new HashSet<int> { 101 } },
            new() { UserId = 2, UserName = "علی", Gender = UserGender.Male, ResponsibilityIds = new HashSet<int> { 101 } }
        };

        // نیاز به ۱ نفر مرد برای اسکراب ۱
        var shiftReq = new ShiftRequirement
        {
            ShiftId = 1,
            ShiftLabel = ShiftLabel.Morning,
            ResponsibilityRequirements = new List<ResponsibilityRequirement>
            {
                new()
                {
                    DepartmentResponsibilityId = 101,
                    ResponsibilityTitle = "اسکراب اول",
                    Priority = 10,
                    RequiredMaleCount = 1,
                    RequiredFemaleCount = 0,
                    RequiredTotalCount = 1
                }
            }
        };

        var assignments = new List<SaShiftAssignment>
        {
            new() { UserId = 1, ShiftId = 1, Date = new DateTime(2026, 10, 10) },
            new() { UserId = 2, ShiftId = 1, Date = new DateTime(2026, 10, 10) }
        };

        ShiftResponsibilityRules.AssignResponsibilitiesToSlot(
            assignments,
            shiftReq,
            new DateTime(2026, 10, 10),
            isHoliday: false,
            users,
            defaultDepartmentResponsibilityId: 103);

        // سهمیه مرد بوده، پس کاربر ۲ (علی) باید اسکراب ۱ بگیرد
        Assert.Equal(101, assignments.First(a => a.UserId == 2).ResponsibilityId);
        // سارا نقش پیش‌فرض ۱۰۳ را می‌گیرد
        Assert.Equal(103, assignments.First(a => a.UserId == 1).ResponsibilityId);
    }

    [Fact]
    public void GetViolations_DetectsDeficits_WhenRequiredResponsibilityCannotBeCovered()
    {
        var users = new List<UserConstraint>
        {
            new() { UserId = 1, UserName = "کاربر عادی ۱", Gender = UserGender.Male, ResponsibilityIds = new HashSet<int>() },
            new() { UserId = 2, UserName = "کاربر عادی ۲", Gender = UserGender.Female, ResponsibilityIds = new HashSet<int>() }
        };

        var constraints = new ShiftConstraints
        {
            DepartmentId = 10,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            StartDate = new DateTime(2026, 10, 10),
            EndDate = new DateTime(2026, 10, 10),
            UserConstraints = users,
            ResponsibilityTitles = new Dictionary<int, string> { { 101, "اسکراب اول" } }
        };

        var shiftReq = new ShiftRequirement
        {
            ShiftId = 1,
            ShiftLabel = ShiftLabel.Morning,
            ResponsibilityRequirements = new List<ResponsibilityRequirement>
            {
                new() { DepartmentResponsibilityId = 101, ResponsibilityTitle = "اسکراب اول", RequiredTotalCount = 1 }
            }
        };
        constraints.ShiftRequirements.Add(shiftReq);

        var solution = new ShiftSolution();
        solution.Assignments["1_1_2026-10-10"] = new SaShiftAssignment { UserId = 1, ShiftId = 1, Date = new DateTime(2026, 10, 10) };
        solution.Assignments["2_1_2026-10-10"] = new SaShiftAssignment { UserId = 2, ShiftId = 1, Date = new DateTime(2026, 10, 10) };

        ShiftResponsibilityRules.AssignResponsibilitiesToAllSlots(solution, constraints);
        var violations = ShiftResponsibilityRules.GetViolations(solution, constraints);

        Assert.NotEmpty(violations);
        Assert.Contains("اسکراب اول", violations[0]);
    }

    [Fact]
    public void CalculateDeficitPenalty_ReturnsZeroWhenSatisfied_AndPenaltyWhenUnmet()
    {
        var users = new List<UserConstraint>
        {
            new() { UserId = 1, UserName = "متخصص ۱", Gender = UserGender.Male, ResponsibilityIds = new HashSet<int> { 101 } }
        };

        var constraints = new ShiftConstraints
        {
            DepartmentId = 10,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            StartDate = new DateTime(2026, 10, 10),
            EndDate = new DateTime(2026, 10, 10),
            UserConstraints = users
        };

        var shiftReq = new ShiftRequirement
        {
            ShiftId = 1,
            ShiftLabel = ShiftLabel.Morning,
            ResponsibilityRequirements = new List<ResponsibilityRequirement>
            {
                new() { DepartmentResponsibilityId = 101, ResponsibilityTitle = "اسکراب اول", RequiredTotalCount = 1 }
            }
        };
        constraints.ShiftRequirements.Add(shiftReq);

        var satisfiedSolution = new ShiftSolution();
        satisfiedSolution.Assignments["1_1_2026-10-10"] = new SaShiftAssignment { UserId = 1, ShiftId = 1, Date = new DateTime(2026, 10, 10) };

        var satisfiedPenalty = ShiftResponsibilityRules.CalculateDeficitPenalty(satisfiedSolution, constraints);
        Assert.Equal(0, satisfiedPenalty);

        // راه‌حل خالی یا با کاربری که این مهارت را ندارد
        var emptySolution = new ShiftSolution();
        var deficitPenalty = ShiftResponsibilityRules.CalculateDeficitPenalty(emptySolution, constraints);
        Assert.True(deficitPenalty > 0);
    }

    [Fact]
    public void SimulatedAnnealingScheduler_ResponsibilityBasedScheduling_AssignsRolesToSlots()
    {
        var start = new DateTime(2026, 10, 10);
        var constraints = new ShiftConstraints
        {
            DepartmentId = 5,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            StartDate = start,
            EndDate = start.AddDays(1), // ۲ روز
            DefaultDepartmentResponsibilityId = 103, // سیرکولر
            ResponsibilityTitles = new Dictionary<int, string>
            {
                { 101, "اسکراب اول" },
                { 102, "اسکراب دوم" },
                { 103, "سیرکولر" }
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    DurationHours = 7,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 101, ResponsibilityTitle = "اسکراب اول", Priority = 10, RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 102, ResponsibilityTitle = "اسکراب دوم", Priority = 5, RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 103, ResponsibilityTitle = "سیرکولر", Priority = 1, IsDefault = true, RequiredTotalCount = 1 }
                    },
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 3 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new() { UserId = 1, UserName = "اسکراب ۱ کار", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int> { 101 } },
                new() { UserId = 2, UserName = "اسکراب ۲ کار", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int> { 102 } },
                new() { UserId = 3, UserName = "سیرکولر کار", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int>() }
            },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true
            },
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 }
        };

        var scheduler = new SimulatedAnnealingScheduler(constraints, new SimulatedAnnealingParameters
        {
            InitialTemperature = 100,
            FinalTemperature = 1,
            CoolingRate = 0.9,
            MaxIterations = 100
        });

        var solution = scheduler.Optimize();

        // بررسی انتساب روز اول
        var day1Assignments = solution.GetShiftAssignments(1, start).Where(a => !a.IsOnCall).ToList();
        Assert.Equal(3, day1Assignments.Count);

        // انتساب مسئولیت‌ها باید مقداردهی شده باشند
        var u1 = day1Assignments.FirstOrDefault(a => a.UserId == 1);
        var u2 = day1Assignments.FirstOrDefault(a => a.UserId == 2);
        var u3 = day1Assignments.FirstOrDefault(a => a.UserId == 3);

        Assert.NotNull(u1);
        Assert.NotNull(u2);
        Assert.NotNull(u3);

        Assert.Equal(101, u1.ResponsibilityId);
        Assert.Equal(102, u2.ResponsibilityId);
        Assert.Equal(103, u3.ResponsibilityId);

        // خطای عدم پوشش نباید وجود داشته باشد
        var violations = ShiftResponsibilityRules.GetViolations(solution, constraints);
        Assert.Empty(violations);
    }

    [Fact]
    public void ResponsibilityBased_WithLegacyShiftManagerRequirement_DoesNotEnforceShiftManagerMix()
    {
        // شبیه‌سازی وضعیت دپارتمان ۳ (اتاق عمل قلب باز) که چیدمان آن ResponsibilityBased است
        // اما در دیتابیس شیفت شب دارای ManagerRequiredCount = 1 باقی مانده است.
        var start = new DateTime(2026, 10, 22); // 1405/08/01
        var end = start.AddDays(2);
        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            StartDate = start,
            EndDate = end,
            DefaultDepartmentResponsibilityId = 103, // سیرکولر
            ResponsibilityTitles = new Dictionary<int, string>
            {
                { 101, "اسکراب اول" },
                { 102, "اسکراب دوم" },
                { 103, "سیرکولر" }
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Night,
                    DurationHours = 12,
                    ManagerRequiredCount = 1, // مانده از قبل در دیتابیس
                    ManagerMinLevel1Count = 0,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 101, ResponsibilityTitle = "اسکراب اول", Priority = 10, RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 103, ResponsibilityTitle = "سیرکولر", Priority = 1, IsDefault = true, RequiredTotalCount = 1 }
                    },
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 2 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                // هیچ‌کدام مسئول شیفت سطح ۱ یا ۲ نیستند
                new() { UserId = 1, UserName = "اسکراب ۱ کار", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int> { 101 }, CanBeShiftManager = false, ShiftManagerLevel = null },
                new() { UserId = 2, UserName = "سیرکولر کار", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int>(), CanBeShiftManager = false, ShiftManagerLevel = null }
            },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true
            },
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 }
        };

        // ۱. قاعده کلی: برای حالت ResponsibilityBased سطح‌بندی مسئول شیفت فعال نیست
        Assert.False(ShiftManagerRules.IsApplicable(constraints));
        Assert.False(ShiftManagerRules.IsApplicable(constraints.StaffingMode));

        // ۲. اعتبارسنجی امکان‌پذیری اولیه
        var infeasibility = ManagerMixFeasibilityChecker.TryGetInfeasibilityReason(constraints);
        Assert.Null(infeasibility);

        // ۳. تست حل‌کننده SA: نباید خطای ترکیب مسئول شیفت پرتاب کند
        var scheduler = new SimulatedAnnealingScheduler(constraints, new SimulatedAnnealingParameters
        {
            InitialTemperature = 10,
            FinalTemperature = 1,
            CoolingRate = 0.9,
            MaxIterations = 20
        });

        var solution = scheduler.Optimize();
        Assert.NotNull(solution);

        // ۴. گاردهای ترکیب مسئول نباید خطا گزارش کنند یا پرتاب کنند
        var managerViolations = ShiftManagerMixGuard.GetViolations(solution, constraints);
        Assert.Empty(managerViolations);

        ShiftManagerMixGuard.EnsureOrThrow(solution, constraints);
    }

    [Fact]
    public void SimulatedAnnealingScheduler_ResponsibilityBasedMode_UsesResponsibilitySpecialtyRequirementsDirectly()
    {
        // در این سناریو، ظرفیت شیفت دقیقاً بر اساس رکوردهای نقش‌های ذخیره‌شده در جدول ShiftRequiredSpecialties تنظیم شده است
        // و هیچ نیازمندی تخصص عمومی مجزایی ثبت نشده است.
        var startDate = new DateTime(2026, 10, 1);
        var endDate = new DateTime(2026, 10, 1); // تک‌روزه برای تست سریع

        var constraints = new ShiftConstraints
        {
            StartDate = startDate,
            EndDate = endDate,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    DurationHours = 8,
                    // دو نقش متفاوت که هر کدام به صورت یک رکورد با ظرفیت در SpecialtyRequirements قرار دارند
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new()
                        {
                            SpecialtyId = 1,
                            DepartmentResponsibilityId = 101,
                            RequiredTotalCount = 1
                        },
                        new()
                        {
                            SpecialtyId = 1,
                            DepartmentResponsibilityId = 102,
                            RequiredTotalCount = 1
                        }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 101, ResponsibilityTitle = "اسکراب اول", Priority = 10, RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 102, ResponsibilityTitle = "سیرکولر", Priority = 1, IsDefault = true, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new() { UserId = 1, UserName = "سارا", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int> { 101 } },
                new() { UserId = 2, UserName = "رضا", SpecialtyId = 1, IsActive = true, ShiftType = ShiftTypes.RotatingShift, ResponsibilityIds = new HashSet<int>() }
            },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true
            },
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 }
        };

        var scheduler = new SimulatedAnnealingScheduler(constraints, new SimulatedAnnealingParameters
        {
            InitialTemperature = 10,
            FinalTemperature = 1,
            CoolingRate = 0.9,
            MaxIterations = 20
        });

        var solution = scheduler.Optimize();
        Assert.NotNull(solution);

        // هر دو اسلات شیفت (مجموع ظرفیت = ۲) باید پر شده باشند
        var dayAssignments = solution.Assignments.Values.Where(a => a.ShiftId == 1 && a.Date.Date == startDate.Date).ToList();
        Assert.Equal(2, dayAssignments.Count);

        // نقش‌ها باید به درستی تخصیص داده شده باشند
        var scrubAssignment = dayAssignments.FirstOrDefault(a => a.ResponsibilityId == 101);
        var circulatorAssignment = dayAssignments.FirstOrDefault(a => a.ResponsibilityId == 102);

        Assert.NotNull(scrubAssignment);
        Assert.Equal(1, scrubAssignment.UserId); // سارا صلاحیت اسکراب اول را داشت

        Assert.NotNull(circulatorAssignment);
        Assert.Equal(2, circulatorAssignment.UserId); // رضا به عنوان نقش پیش‌فرض (سیرکولر) قرار گرفت
    }

    [Fact]
    public void AssignResponsibilitiesToSlot_AvoidsGreedyTrap_WhenSingleRoleUserPresent()
    {
        // کاربری که فقط می‌تواند سیرکولر باشد
        var users = new List<UserConstraint>
        {
            new() { UserId = 42, UserName = "زینب", ResponsibilityIds = new HashSet<int> { 36 } }, // فقط سیرکولر
            new() { UserId = 43, UserName = "نسیم", ResponsibilityIds = new HashSet<int> { 38, 36 } } // اسکراب اول + سیرکولر
        };

        // سیرکولر اولویت عددی بالاتری در دیتابیس دارد (۱۰) ولی پیش‌فرض است
        // اسکراب اول اولویت ۱ دارد ولی تخصصی و غیرپیش‌فرض است
        var shiftReq = new ShiftRequirement
        {
            ShiftId = 1,
            ShiftLabel = ShiftLabel.Morning,
            ResponsibilityRequirements = new List<ResponsibilityRequirement>
            {
                new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", Priority = 10, IsDefault = true, RequiredTotalCount = 1 },
                new() { DepartmentResponsibilityId = 38, ResponsibilityTitle = "اسکراب اول", Priority = 1, IsDefault = false, RequiredTotalCount = 1 }
            }
        };

        var assignments = new List<SaShiftAssignment>
        {
            new() { UserId = 43, ShiftId = 1, Date = new DateTime(2026, 10, 24) },
            new() { UserId = 42, ShiftId = 1, Date = new DateTime(2026, 10, 24) }
        };

        ShiftResponsibilityRules.AssignResponsibilitiesToSlot(
            assignments,
            shiftReq,
            new DateTime(2026, 10, 24),
            isHoliday: false,
            users,
            defaultDepartmentResponsibilityId: 36);

        // نسیم باید حتماً اسکراب اول شود و زینب سیرکولر
        var scrub = assignments.FirstOrDefault(a => a.ResponsibilityId == 38);
        var circ = assignments.FirstOrDefault(a => a.ResponsibilityId == 36);

        Assert.NotNull(scrub);
        Assert.Equal(43, scrub.UserId);

        Assert.NotNull(circ);
        Assert.Equal(42, circ.UserId);
    }

    [Fact]
    public void GetViolations_AutoAssignsResponsibilities_AndIncludesPersianDate()
    {
        var date = new DateTime(2026, 10, 24);
        var constraints = new ShiftConstraints
        {
            StartDate = date,
            EndDate = date,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 38, ResponsibilityTitle = "اسکراب اول", RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", IsDefault = true, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new() { UserId = 1, UserName = "کاربر ۱", ResponsibilityIds = new HashSet<int> { 38 } },
                new() { UserId = 2, UserName = "کاربر ۲", ResponsibilityIds = new HashSet<int> { 36 } }
            }
        };

        var solution = new ShiftSolution();
        // انتساب‌ها بدون ResponsibilityId (null) ساخته می‌شوند
        solution.AddAssignment(1, 1, date, ShiftLabel.Morning);
        solution.AddAssignment(2, 1, date, ShiftLabel.Morning);

        Assert.Null(solution.Assignments.Values.First().ResponsibilityId);

        // فراخوانی GetViolations باید خودکار انتساب را انجام دهد و هیچ نقضی گزارش نکند
        var violations = ShiftResponsibilityRules.GetViolations(solution, constraints);
        Assert.Empty(violations);

        // انتساب‌ها باید نقش گرفته باشند
        Assert.Equal(38, solution.Assignments.Values.First(a => a.UserId == 1).ResponsibilityId);
        Assert.Equal(36, solution.Assignments.Values.First(a => a.UserId == 2).ResponsibilityId);
    }

    [Fact]
    public void RepairResponsibilityDeficits_WhenDeptAllowsTwoShifts_ConsidersUserWithMorningEveningSameDay()
    {
        var date = new DateTime(2026, 10, 24);
        var constraints = new ShiftConstraints
        {
            StartDate = date,
            EndDate = date,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 2 },
            HardRules = new HardRuleSet
            {
                EnforceMaxShiftsPerDay = true,
                ForbidDuplicateDailyAssignments = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", IsDefault = true, RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftLabel = ShiftLabel.Evening,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 38, ResponsibilityTitle = "اسکراب اول", RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", IsDefault = true, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                // کاربر ۱: دارای تخصص اسکراب اول، در صبح شیفت دارد، و مجوز دو شیفت در روز (MorningEveningSameDay) دارد
                new()
                {
                    UserId = 1,
                    UserName = "کاربر مجاز دوشیفت",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.MorningEveningSameDay,
                    ResponsibilityIds = new HashSet<int> { 38 }
                },
                // کاربر ۲: فقط سیرکولر
                new()
                {
                    UserId = 2,
                    UserName = "کاربر عصر",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 36 }
                },
                // کاربر ۳: سیرکولر اضافی در عصر
                new()
                {
                    UserId = 3,
                    UserName = "کاربر مازاد عصر",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 36 }
                }
            }
        };

        var solution = new ShiftSolution();
        solution.AddAssignment(1, 1, date, ShiftLabel.Morning); // کاربر ۱ در صبح
        solution.AddAssignment(2, 2, date, ShiftLabel.Evening); // کاربر ۲ در عصر
        solution.AddAssignment(3, 2, date, ShiftLabel.Evening); // کاربر ۳ در عصر (مازاد سیرکولر)

        // در عصر کمبود اسکراب اول (۳۸) داریم. کاربر ۳ جایگزین‌پذیر است و کاربر ۱ واجد شرایط است و مجوز دوشیفت دارد
        ShiftResponsibilityRules.RepairResponsibilityDeficits(solution, constraints);

        // باید کاربر ۱ به عصر اضافه شده باشد (دو شیفت در روز) تا کسری اسکراب جبران شود
        var eveningAssignees = solution.GetShiftAssignments(2, date).ToList();
        Assert.Equal(2, eveningAssignees.Count);
        Assert.Contains(eveningAssignees, a => a.UserId == 1);
        Assert.True(eveningAssignees.Any(a => a.UserId == 2) || eveningAssignees.Any(a => a.UserId == 3));

        var violations = ShiftResponsibilityRules.GetViolations(solution, constraints);
        Assert.Empty(violations);

        var dailyViolations = DailyDuplicateAssignmentGuard.GetViolations(solution, constraints);
        Assert.Empty(dailyViolations);

        var eligibilityViolations = ShiftEligibilityGuard.GetViolations(solution, constraints);
        Assert.Empty(eligibilityViolations);
    }

    [Fact]
    public void RepairResponsibilityDeficits_ResolvesDeficit_ViaSameDayInterShiftSwap_WhenMultiSkilledUserIsBottlenecked()
    {
        var date = new DateTime(2026, 10, 28);
        var constraints = new ShiftConstraints
        {
            StartDate = date,
            EndDate = date,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new HardRuleSet
            {
                EnforceMaxShiftsPerDay = true,
                ForbidDuplicateDailyAssignments = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 42, ResponsibilityTitle = "مسئول شیفت", RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 41, ResponsibilityTitle = "وینیست", RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftLabel = ShiftLabel.Evening,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 41, ResponsibilityTitle = "وینیست", RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", RequiredTotalCount = 1, IsDefault = true }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                // کاربر ۱: هم مسئول شیفت (۴۲) و هم وینیست (۴۱) دارد، در صبح است
                new()
                {
                    UserId = 1,
                    UserName = "کاربر چند مهارته صبح",
                    IsActive = true,
                    ShiftType = ShiftTypes.FixedShift,
                    ShiftSubType = ShiftSubTypes.FixedMorning,
                    AllowedShiftPermissions = UserShiftPermission.Morning,
                    ResponsibilityIds = new HashSet<int> { 41, 42 }
                },
                // کاربر ۲: فقط سیرکولر (۳۶) دارد، در صبح است
                new()
                {
                    UserId = 2,
                    UserName = "کاربر سیرکولر صبح",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 36 }
                },
                // کاربر ۳: وینیست (۴۱) و سیرکولر (۳۶) دارد، در عصر است و می‌تواند صبح هم بیاید
                new()
                {
                    UserId = 3,
                    UserName = "کاربر وینیست عصر",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 41, 36 }
                },
                // کاربر ۴: وینیست (۴۱) و سیرکولر (۳۶) دارد، در عصر است (باعث می‌شود کاربر ۳ در عصر مازاد باشد و بتواند به صبح برود)
                new()
                {
                    UserId = 4,
                    UserName = "کاربر وینیست دوم عصر",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 41, 36 }
                }
            }
        };

        var solution = new ShiftSolution();
        // صبح: کاربر ۱ و کاربر ۲
        solution.AddAssignment(1, 1, date, ShiftLabel.Morning);
        solution.AddAssignment(2, 1, date, ShiftLabel.Morning);

        // عصر: کاربر ۳ و کاربر ۴
        solution.AddAssignment(3, 2, date, ShiftLabel.Evening);
        solution.AddAssignment(4, 2, date, ShiftLabel.Evening);

        // قبل از تعمیر، در صبح فقط کاربر ۱ است که می‌تواند ۴۱ یا ۴۲ را پوشش دهد. یکی از آن‌ها خالی می‌ماند (کسری)
        var preViolations = ShiftResponsibilityRules.GetViolations(solution, constraints);
        Assert.NotEmpty(preViolations);

        // اجرای تعمیر کسری‌ها
        ShiftResponsibilityRules.RepairResponsibilityDeficits(solution, constraints);

        // بعد از تعمیر، باید کاربر ۳ با کاربر ۲ جابه‌جا شده باشد تا صبح هر دو نقش ۴۱ و ۴۲ پوشش داده شود و عصر هم تامین باشد
        var postViolations = ShiftResponsibilityRules.GetViolations(solution, constraints);
        Assert.Empty(postViolations);

        var morningUsers = solution.GetShiftAssignments(1, date).Select(a => a.UserId).ToHashSet();
        Assert.Contains(1, morningUsers);
        Assert.Contains(3, morningUsers); // کاربر ۳ از عصر به صبح منتقل شده

        var eveningUsers = solution.GetShiftAssignments(2, date).Select(a => a.UserId).ToHashSet();
        Assert.Contains(2, eveningUsers); // کاربر ۲ به عصر منتقل شده
        Assert.Contains(4, eveningUsers);
    }

    [Fact]
    public void RepairResponsibilityDeficits_PreservesApprovedShiftSlot_WhenUserHasDoubleShiftOnSameDay()
    {
        var date = new DateTime(2026, 10, 25);
        var constraints = new ShiftConstraints
        {
            StartDate = date,
            EndDate = date,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 2 },
            HardRules = new HardRuleSet
            {
                EnforceMaxShiftsPerDay = true,
                ForbidDuplicateDailyAssignments = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 42, ResponsibilityTitle = "مسئول شیفت", RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", RequiredTotalCount = 1, IsDefault = true }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftLabel = ShiftLabel.Evening,
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 41, ResponsibilityTitle = "وینیست", RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", RequiredTotalCount = 1, IsDefault = true }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                // کاربر ۱: دارای درخواست تأییدشده در صبح، و دو شیفت مجاز
                new()
                {
                    UserId = 1,
                    UserName = "کاربر دارای حضور اجباری",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.MorningEveningSameDay,
                    ResponsibilityIds = new HashSet<int> { 36 },
                    RequiredShiftSlots = new List<ShiftSlotConstraint>
                    {
                        new() { Date = date, ShiftLabel = ShiftLabel.Morning, ShiftId = 1 }
                    }
                },
                // کاربر ۲: در صبح، دارای نقش مسئول شیفت
                new()
                {
                    UserId = 2,
                    UserName = "کاربر مسئول شیفت صبح",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 42 }
                },
                // کاربر ۳: در عصر، فقط سیرکولر
                new()
                {
                    UserId = 3,
                    UserName = "کاربر سیرکولر عصر",
                    IsActive = true,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    ResponsibilityIds = new HashSet<int> { 36 }
                }
            }
        };

        var solution = new ShiftSolution();
        // کاربر ۱ در هر دو شیفت صبح و عصر قرار دارد
        solution.AddAssignment(1, 1, date, ShiftLabel.Morning);
        solution.AddAssignment(2, 1, date, ShiftLabel.Morning);

        solution.AddAssignment(1, 2, date, ShiftLabel.Evening);
        solution.AddAssignment(3, 2, date, ShiftLabel.Evening);

        // اجرای تعمیر کسری‌ها
        ShiftResponsibilityRules.RepairResponsibilityDeficits(solution, constraints);

        // تحت هیچ شرایطی نباید حضور اجباری کاربر ۱ در صبح حذف شده باشد
        var unmet = ApprovedRequestGuard.GetUnmetViolations(solution, constraints);
        Assert.Empty(unmet);

        var morningAssignees = solution.GetShiftAssignments(1, date).Select(a => a.UserId).ToList();
        Assert.Contains(1, morningAssignees);
    }

    [Fact]
    public void ApplyOptionalResponsibilityPrecheck_ReducesDailyCapacityWhenSoleOptionalRoleHolderIsUnavailable()
    {
        var day1 = new DateTime(2026, 10, 10);
        var day2 = new DateTime(2026, 10, 11); // در این روز مسئول شیفت مرخصی است

        var constraints = new ShiftConstraints
        {
            DepartmentId = 1,
            StartDate = day1,
            EndDate = day2,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 10, SpecialtyName = "اتاق عمل", RequiredTotalCount = 6 }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new()
                        {
                            DepartmentResponsibilityId = 201,
                            SpecialtyId = 10,
                            ResponsibilityTitle = "مسئول شیفت",
                            IsOptional = true,
                            RequiredTotalCount = 1
                        },
                        new()
                        {
                            DepartmentResponsibilityId = 202,
                            SpecialtyId = 10,
                            ResponsibilityTitle = "سیرکولر",
                            IsDefault = true,
                            IsOptional = false,
                            RequiredTotalCount = 5
                        }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new()
                {
                    UserId = 1,
                    UserName = "تنها مسئول شیفت",
                    IsActive = true,
                    SpecialtyId = 10,
                    AllowedShiftPermissions = UserShiftPermission.Morning,
                    ResponsibilityIds = new HashSet<int> { 201, 202 },
                    UnavailableDates = new List<DateTime> { day2 }
                },
                new() { UserId = 2, UserName = "پرسنل ۲", IsActive = true, SpecialtyId = 10, AllowedShiftPermissions = UserShiftPermission.Morning },
                new() { UserId = 3, UserName = "پرسنل ۳", IsActive = true, SpecialtyId = 10, AllowedShiftPermissions = UserShiftPermission.Morning },
                new() { UserId = 4, UserName = "پرسنل ۴", IsActive = true, SpecialtyId = 10, AllowedShiftPermissions = UserShiftPermission.Morning },
                new() { UserId = 5, UserName = "پرسنل ۵", IsActive = true, SpecialtyId = 10, AllowedShiftPermissions = UserShiftPermission.Morning },
                new() { UserId = 6, UserName = "پرسنل ۶", IsActive = true, SpecialtyId = 10, AllowedShiftPermissions = UserShiftPermission.Morning }
            }
        };

        ShiftResponsibilityRules.ApplyOptionalResponsibilityPrecheck(constraints);

        var shiftReq = constraints.ShiftRequirements[0];
        var specReq = shiftReq.SpecialtyRequirements[0];
        var managerReq = shiftReq.ResponsibilityRequirements[0];

        // روز اول: مسئول شیفت حضور دارد -> ظرفیت ۶ نفر و نیاز مسئول شیفت ۱ نفر
        Assert.Equal(6, specReq.ForDate(day1, isHoliday: false).RequiredTotalCount);
        Assert.Equal(1, managerReq.ForDate(day1, isHoliday: false).RequiredTotalCount);

        // روز دوم: مسئول شیفت مرخصی است -> ظرفیت کل ۵ نفر و نیاز مسئول شیفت ۰ نفر
        Assert.Equal(5, specReq.ForDate(day2, isHoliday: false).RequiredTotalCount);
        Assert.Equal(0, managerReq.ForDate(day2, isHoliday: false).RequiredTotalCount);

        // هشدار غیربحرانی ثبت شده است
        Assert.Single(constraints.OptionalResponsibilityWarnings);
        Assert.Contains("مسئول شیفت", constraints.OptionalResponsibilityWarnings[0]);
    }

    [Fact]
    public void OptionalResponsibility_MissingAtRuntime_DoesNotProduceFatalViolation_OnlyOptionalWarning()
    {
        var date = new DateTime(2026, 10, 12);

        var constraints = new ShiftConstraints
        {
            DepartmentId = 1,
            StartDate = date,
            EndDate = date,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 10, RequiredTotalCount = 2 }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new()
                        {
                            DepartmentResponsibilityId = 201,
                            SpecialtyId = 10,
                            ResponsibilityTitle = "مسئول شیفت",
                            IsOptional = true,
                            RequiredTotalCount = 1
                        },
                        new()
                        {
                            DepartmentResponsibilityId = 202,
                            SpecialtyId = 10,
                            ResponsibilityTitle = "سیرکولر",
                            IsDefault = true,
                            IsOptional = false,
                            RequiredTotalCount = 1
                        }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new() { UserId = 1, UserName = "مسئول شیفت", IsActive = true, SpecialtyId = 10, ResponsibilityIds = new HashSet<int> { 201 } },
                new() { UserId = 2, UserName = "کاربر ۲", IsActive = true, SpecialtyId = 10 },
                new() { UserId = 3, UserName = "کاربر ۳", IsActive = true, SpecialtyId = 10 }
            }
        };

        var solution = new ShiftSolution();
        // فرض: به دلیل محدودیت‌های دیگر، دو نفر عادی (۲ و ۳) چیده شده‌اند و کاربر ۱ چیده نشده است
        solution.AddAssignment(2, 1, date, ShiftLabel.Morning);
        solution.AddAssignment(3, 1, date, ShiftLabel.Morning);

        var violations = ShiftResponsibilityRules.GetViolations(solution, constraints);
        var optionalWarnings = ShiftResponsibilityRules.GetOptionalWarnings(solution, constraints);
        var penalty = ShiftResponsibilityRules.CalculateDeficitPenalty(solution, constraints);

        Assert.Empty(violations); // نباید خطای کشنده بدهد
        Assert.Single(optionalWarnings); // باید هشدار اختیاری بدهد
        Assert.Contains("هشدار (نقش اختیاری)", optionalWarnings[0]);
        Assert.True(penalty > 0); // جریمه نرم برای ترغیب الگوریتم در صورت امکان همچنان برقرار است
    }

    [Fact]
    public void ResponsibilityBased_UserWithMismatchedSpecialtyId_IsAlignedToSingleShiftSpecialty()
    {
        var start = new DateTime(2026, 12, 22);
        var end = new DateTime(2026, 12, 24);

        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StartDate = start,
            EndDate = end,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = false,
                EnforceMaxConsecutiveShifts = false,
                EnforceWeeklyMaxShifts = false,
                EnforceSpecialtyCapacity = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 8,
                    ShiftLabel = ShiftLabel.Evening,
                    DepartmentId = 3,
                    DurationHours = 6,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 3, SpecialtyName = "اتاق عمل", RequiredTotalCount = 2 }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", IsDefault = true, RequiredTotalCount = 2 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new()
                {
                    UserId = 48,
                    UserName = "فیکس عصر با تخصص ناهماهنگ",
                    IsActive = true,
                    SpecialtyId = 1, // تخصص ناهماهنگ با شیفت دپارتمان
                    ShiftType = ShiftTypes.FixedShift,
                    ShiftSubType = ShiftSubTypes.FixedEvening,
                    AllowedShiftPermissions = UserShiftPermission.Evening,
                    AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening },
                    MinRestDaysBetweenShifts = 0,
                    MaxConsecutiveShifts = 6,
                    MaxShiftsPerWeek = 6,
                    RequiredShiftSlots = new List<ShiftSlotConstraint>
                    {
                        new() { Date = start, ShiftLabel = ShiftLabel.Evening, ShiftId = 8 },
                        new() { Date = start.AddDays(1), ShiftLabel = ShiftLabel.Evening, ShiftId = 8 },
                        new() { Date = start.AddDays(2), ShiftLabel = ShiftLabel.Evening, ShiftId = 8 }
                    }
                },
                new()
                {
                    UserId = 36,
                    UserName = "کاربر ۲",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Evening,
                    AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening },
                    MinRestDaysBetweenShifts = 0,
                    MaxConsecutiveShifts = 6,
                    MaxShiftsPerWeek = 6
                }
            }
        };

        var scheduler = new SimulatedAnnealingScheduler(constraints, new SimulatedAnnealingParameters
        {
            InitialTemperature = 400,
            FinalTemperature = 0.1,
            CoolingRate = 0.93,
            MaxIterations = 500,
            MaxIterationsWithoutImprovement = 100,
            PenaltyWeight = 1000
        });
        var solution = scheduler.Optimize();
        ShiftCoverageGuard.ForceFillAllMissingCoverage(solution, constraints);
        ShiftCoverageGuard.StripExcessCoverage(solution, constraints);

        Assert.Equal(3, constraints.UserConstraints.First(u => u.UserId == 48).SpecialtyId);
        Assert.Empty(ShiftCoverageGuard.GetUnderCapacityViolations(solution, constraints));
    }

    [Fact]
    public void RepairResponsibilityDeficits_MultipleMissingResponsibilities_DoesNotExceedSlotCapacity()
    {
        var date = new DateTime(2026, 12, 22);
        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StartDate = date,
            EndDate = date,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            DefaultDepartmentResponsibilityId = 36,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = false,
                EnforceMaxConsecutiveShifts = false,
                EnforceWeeklyMaxShifts = false,
                EnforceSpecialtyCapacity = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 8,
                    ShiftLabel = ShiftLabel.Evening,
                    DepartmentId = 3,
                    DurationHours = 6,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 3, SpecialtyName = "اتاق عمل", RequiredTotalCount = 5 }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", Priority = 1, IsDefault = true, RequiredTotalCount = 3 },
                        new() { DepartmentResponsibilityId = 37, ResponsibilityTitle = "اسکراب ۱", Priority = 10, IsDefault = false, RequiredTotalCount = 1 },
                        new() { DepartmentResponsibilityId = 38, ResponsibilityTitle = "اسکراب ۲", Priority = 8, IsDefault = false, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new() { UserId = 1, UserName = "کاربر ۱", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 36 } },
                new() { UserId = 2, UserName = "کاربر ۲", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 36 } },
                new() { UserId = 3, UserName = "کاربر ۳", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 36 } },
                new() { UserId = 4, UserName = "کاربر ۴", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 36 } },
                new() { UserId = 5, UserName = "کاربر ۵", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 36 } },
                new() { UserId = 6, UserName = "کاربر ۶", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 37 } },
                new() { UserId = 7, UserName = "کاربر ۷", IsActive = true, SpecialtyId = 3, ShiftType = ShiftTypes.RotatingShift, AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night, AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }, MaxConsecutiveShifts = 6, MaxShiftsPerWeek = 6, ResponsibilityIds = new HashSet<int> { 38 } }
            }
        };

        var solution = new ShiftSolution();
        // اسکلتون نباید باعث شکست RemoveAssignment و اضافه شدن نفر ششم شود
        solution.AddAssignment(1, 8, date, ShiftLabel.Evening, isSkeleton: true);
        solution.AddAssignment(2, 8, date, ShiftLabel.Evening);
        solution.AddAssignment(3, 8, date, ShiftLabel.Evening);
        solution.AddAssignment(4, 8, date, ShiftLabel.Evening);
        solution.AddAssignment(5, 8, date, ShiftLabel.Evening);

        ShiftResponsibilityRules.RepairResponsibilityDeficits(solution, constraints);

        var assignedCount = solution.GetShiftAssignments(8, date).Count(a => !a.IsOnCall);
        Assert.Equal(5, assignedCount);
        Assert.Empty(ShiftCoverageGuard.GetOverCapacityViolations(solution, constraints));
        Assert.Empty(ShiftCoverageGuard.GetUnderCapacityViolations(solution, constraints));
        Assert.Empty(ShiftResponsibilityRules.GetViolations(solution, constraints));
    }

    [Fact]
    public void ShiftCoverageGuard_CanAcceptShift_And_OptimizeSpread_RespectUnavailableDatesAndSlots()
    {
        var start = new DateTime(2026, 12, 22);
        var day5 = start.AddDays(4);
        var day6 = start.AddDays(5);

        var userFullDayOff = new UserConstraint
        {
            UserId = 47,
            UserName = "کاربر عدم حضور",
            IsActive = true,
            SpecialtyId = 3,
            ShiftType = ShiftTypes.RotatingShift,
            ShiftSubType = ShiftSubTypes.ThreeShifts,
            AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
            AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Evening, ShiftLabel.Night },
            MaxConsecutiveShifts = 6,
            MaxShiftsPerWeek = 6,
            UnavailableDates = new List<DateTime> { day5 },
            UnavailableShiftSlots = new List<ShiftSlotConstraint>
            {
                new() { Date = day6, ShiftLabel = ShiftLabel.Evening, ShiftId = 8 }
            }
        };

        var userSpread = new UserConstraint
        {
            UserId = 35,
            UserName = "کاربر شب",
            IsActive = true,
            SpecialtyId = 3,
            ShiftType = ShiftTypes.RotatingShift,
            ShiftSubType = ShiftSubTypes.ThreeShifts,
            AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
            AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Evening, ShiftLabel.Night },
            MaxConsecutiveShifts = 6,
            MaxShiftsPerWeek = 6
        };

        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StartDate = start,
            EndDate = day6,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = false,
                EnforceMaxConsecutiveShifts = false,
                EnforceWeeklyMaxShifts = false,
                EnforceSpecialtyCapacity = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 7,
                    ShiftLabel = ShiftLabel.Morning,
                    DepartmentId = 3,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } }
                },
                new()
                {
                    ShiftId = 8,
                    ShiftLabel = ShiftLabel.Evening,
                    DepartmentId = 3,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } }
                },
                new()
                {
                    ShiftId = 9,
                    ShiftLabel = ShiftLabel.Night,
                    DepartmentId = 3,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } }
                }
            },
            UserConstraints = new List<UserConstraint> { userSpread, userFullDayOff }
        };

        var solution = new ShiftSolution();
        Assert.False(ShiftCoverageGuard.CanAcceptShift(solution, constraints, userFullDayOff, day5, ShiftLabel.Morning));
        Assert.False(ShiftCoverageGuard.CanAcceptShift(solution, constraints, userFullDayOff, day5, ShiftLabel.Evening));
        Assert.False(ShiftCoverageGuard.CanAcceptShift(solution, constraints, userFullDayOff, day6, ShiftLabel.Evening));
        Assert.True(ShiftCoverageGuard.CanAcceptShift(solution, constraints, userFullDayOff, day6, ShiftLabel.Morning));

        // شبیه‌سازی پاک‌شدن شیفت عصر در روز ۵ هنگام OptimizeSpread در حالی که کاربر ۴۷ در روز ۵ عدم‌حضور کل‌روز دارد
        solution.AddAssignment(35, 9, start, ShiftLabel.Night);
        solution.AddAssignment(35, 9, start.AddDays(1), ShiftLabel.Night);
        solution.AddAssignment(35, 8, day5, ShiftLabel.Evening);

        ExactNightQuotaGuard.OptimizeSpread(solution, constraints);

        Assert.Empty(ApprovedRequestGuard.GetUnmetViolations(solution, constraints));
    }

    [Fact]
    public void OvertimeBalanceGuard_PreservesResponsibilities_AndEqualizesUndertime()
    {
        var start = new DateTime(2026, 12, 22);
        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StartDate = start,
            EndDate = start.AddDays(3),
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            DefaultDepartmentResponsibilityId = 36,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = false,
                EnforceMaxConsecutiveShifts = false,
                EnforceWeeklyMaxShifts = false,
                EnforceSpecialtyCapacity = true,
                EnforceProductivityHours = true
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 7,
                    ShiftLabel = ShiftLabel.Morning,
                    DepartmentId = 3,
                    DurationHours = 6,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 36, ResponsibilityTitle = "سیرکولر", Priority = 1, IsDefault = true, RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 8,
                    ShiftLabel = ShiftLabel.Evening,
                    DepartmentId = 3,
                    DurationHours = 6,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 41, ResponsibilityTitle = "وینیست", Priority = 10, IsDefault = false, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new()
                {
                    UserId = 35,
                    UserName = "وینیست",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Evening },
                    IncludedInProductivityPlan = true,
                    ProductivityRequiredHours = 48m, // بسیار پایین‌تر نیست؛ 48 در برابر 48 => دلتا مثبت یا صفر
                    OvertimeConsent = false,
                    ExperienceYears = 25,
                    ResponsibilityIds = new HashSet<int> { 36, 41 }
                },
                new()
                {
                    UserId = 42,
                    UserName = "فقط سیرکولر",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Evening },
                    IncludedInProductivityPlan = true,
                    ProductivityRequiredHours = 48m,
                    OvertimeConsent = false,
                    ExperienceYears = 14,
                    ResponsibilityIds = new HashSet<int> { 36 }
                },
                new()
                {
                    UserId = 36,
                    UserName = "وینیست ۲",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                    AllowedShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Evening },
                    IncludedInProductivityPlan = true,
                    ProductivityRequiredHours = 48m,
                    OvertimeConsent = false,
                    ExperienceYears = 20,
                    ResponsibilityIds = new HashSet<int> { 36, 41 }
                }
            }
        };

        var solution = new ShiftSolution();
        // هر ۴ روز ۱ عصر (نیازمند وینیست) و ۱ صبح (سیرکولر) داریم:
        // کاربر 35 هر ۴ عصر (24h) و ۲ صبح (12h) => 36h (Delta = -12h)
        // کاربر 36 دو صبح (12h) => 12h (Delta = -36h)
        // کاربر 42 هیچ شیفتی ندارد => 0h (Delta = -48h)
        // از آنجا که عصر نیازمند وینیست است، عصرهای کاربر 35 نباید به کاربر 42 (بدون وینیست) منتقل شود؛
        // در عوض صبح‌ها باید جهت توازن کسر کار به کاربر 42 منتقل شوند (حتی با وجود اینکه همه زیر ۴۸ ساعت موظفی هستند).
        solution.AddAssignment(35, 8, start, ShiftLabel.Evening);
        solution.AddAssignment(35, 8, start.AddDays(1), ShiftLabel.Evening);
        solution.AddAssignment(35, 8, start.AddDays(2), ShiftLabel.Evening);
        solution.AddAssignment(35, 8, start.AddDays(3), ShiftLabel.Evening);

        solution.AddAssignment(35, 7, start, ShiftLabel.Morning);
        solution.AddAssignment(35, 7, start.AddDays(1), ShiftLabel.Morning);
        solution.AddAssignment(36, 7, start.AddDays(2), ShiftLabel.Morning);
        solution.AddAssignment(36, 7, start.AddDays(3), ShiftLabel.Morning);

        OvertimeBalanceGuard.Enforce(solution, constraints);
        ShiftResponsibilityRules.AssignResponsibilitiesToAllSlots(solution, constraints);

        Assert.Empty(ShiftResponsibilityRules.GetViolations(solution, constraints));
        // کاربر ۴۲ فاقد وینیست نباید هیچ شیفت عصری گرفته باشد و باید حداقل ۱ شیفت صبح برای توازن کسر کار دریافت کرده باشد
        Assert.Equal(0, solution.GetUserAllAssignments(42).Count(a => a.ShiftLabel == ShiftLabel.Evening));
        Assert.True(solution.GetUserAllAssignments(42).Count(a => a.ShiftLabel == ShiftLabel.Morning) >= 1);
    }

    [Fact]
    public void OrToolsCPSatScheduler_RespectsResponsibilities_AndEqualizesUndertime()
    {
        var start = new DateTime(2026, 12, 22);
        var otConstraints = new OrToolsConstraints
        {
            DepartmentId = 3,
            StaffingMode = DepartmentStaffingMode.ResponsibilityBased,
            StartDate = start,
            EndDate = start.AddDays(3), // ۴ روز، هر روز ۱ شیفت عصر ۶ ساعته = ۲۴ ساعت کل برای ۲ نفر (مقابل ۶۰ ساعت موظفی کل)
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = false,
                EnforceMaxConsecutiveShifts = false,
                EnforceWeeklyMaxShifts = false,
                EnforceSpecialtyCapacity = true,
                EnforceProductivityHours = true
            },
            GlobalConstraints = new OrToolsGlobalConstraints { MaxShiftsPerDay = 1 },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 8,
                    ShiftIndex = 0,
                    ShiftLabel = ShiftLabel.Evening,
                    DepartmentId = 3,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 3, SpecialtyIndex = 0, RequiredTotalCount = 1 }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 41, ResponsibilityTitle = "وینیست", Priority = 10, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<OrToolsUserConstraint>
            {
                new()
                {
                    UserId = 1,
                    UserIndex = 0,
                    UserName = "وینیست ۱",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 6,
                    MaxShiftsPerWeek = 6,
                    ProductivityRequiredHours = 30,
                    IncludedInProductivityPlan = true,
                    OvertimeConsent = false,
                    ResponsibilityIds = new HashSet<int> { 41 }
                },
                new()
                {
                    UserId = 2,
                    UserIndex = 1,
                    UserName = "وینیست ۲",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 6,
                    MaxShiftsPerWeek = 6,
                    ProductivityRequiredHours = 30,
                    IncludedInProductivityPlan = true,
                    OvertimeConsent = false,
                    ResponsibilityIds = new HashSet<int> { 41 }
                },
                new()
                {
                    UserId = 3,
                    UserIndex = 2,
                    UserName = "فاقد وینیست",
                    IsActive = true,
                    SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Evening,
                    MaxConsecutiveShifts = 6,
                    MaxShiftsPerWeek = 6,
                    ProductivityRequiredHours = 30,
                    IncludedInProductivityPlan = true,
                    OvertimeConsent = false,
                    ResponsibilityIds = new HashSet<int>()
                }
            }
        };

        var solver = new OrToolsCPSatScheduler(otConstraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 1 });
        var result = solver.Optimize();

        Assert.True(result.Status == OrToolsSolverStatus.Optimal || result.Status == OrToolsSolverStatus.Feasible);
        var u1Count = result.Assignments.Values.Count(a => a.UserId == 1);
        var u2Count = result.Assignments.Values.Count(a => a.UserId == 2);
        var u3Count = result.Assignments.Values.Count(a => a.UserId == 3);

        // کاربر ۳ فاقد وینیست است پس نباید گرفته باشد، و ۴ شیفت باید بین دو وینیست ۲-۲ تقسیم شده باشد
        Assert.Equal(0, u3Count);
        Assert.Equal(2, u1Count);
        Assert.Equal(2, u2Count);
    }

    [Fact]
    public void RepairResponsibilityDeficits_PreservesExactNightShiftCount_WhenReplacingNightSlot()
    {
        var day = new DateTime(2026, 12, 22);
        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StartDate = day,
            EndDate = day,
            StaffingMode = DepartmentStaffingMode.Hybrid,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new HardRuleSet { EnforceMaxShiftsPerDay = true, ForbidDuplicateDailyAssignments = true },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 9,
                    ShiftLabel = ShiftLabel.Night,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 3, RequiredTotalCount = 1 }
                    },
                    ResponsibilityRequirements = new List<ResponsibilityRequirement>
                    {
                        new() { DepartmentResponsibilityId = 36, SpecialtyId = 3, ResponsibilityTitle = "سیرکولر", RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new()
                {
                    UserId = 1, UserName = "بدون سیرکولر", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Night,
                    ExactNightShiftCount = 1,
                    ResponsibilityIds = new HashSet<int>()
                },
                new()
                {
                    UserId = 2, UserName = "دارای سیرکولر", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Night,
                    ExactNightShiftCount = 0,
                    ResponsibilityIds = new HashSet<int> { 36 }
                }
            }
        };

        var solution = new ShiftSolution();
        solution.AddAssignment(1, 9, day, ShiftLabel.Night);

        ShiftResponsibilityRules.RepairResponsibilityDeficits(solution, constraints);

        // جایگزینی نباید سهمیه شب کاربر ۱ (حداقل ۱ شب) یا سقف ۰ شب کاربر ۲ را نقض کند
        var nightAsg = Assert.Single(solution.GetShiftAssignments(9, day));
        Assert.Equal(1, nightAsg.UserId);
    }

    [Fact]
    public void ShiftCoverageGuard_ForceFill_SwapsNightWithOccupiedSwapDateAndHandsOffConflictingNextEvening()
    {
        var day0 = new DateTime(2026, 12, 22);
        var day1 = day0.AddDays(1);
        var day2 = day0.AddDays(2);
        var day3 = day0.AddDays(3);

        var constraints = new ShiftConstraints
        {
            DepartmentId = 3,
            StartDate = day0,
            EndDate = day3,
            StaffingMode = DepartmentStaffingMode.Hybrid,
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 2 },
            HardRules = new HardRuleSet
            {
                EnforceMaxShiftsPerDay = true,
                ForbidDuplicateDailyAssignments = true,
                AllowEveningAfterNightShift = false,
                AllowNightShiftAfterNightShift = false
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 7, ShiftLabel = ShiftLabel.Morning,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } }
                },
                new()
                {
                    ShiftId = 8, ShiftLabel = ShiftLabel.Evening,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } }
                },
                new()
                {
                    ShiftId = 9, ShiftLabel = ShiftLabel.Night,
                    SpecialtyRequirements = new List<SpecialtyRequirement> { new() { SpecialtyId = 3, RequiredTotalCount = 1 } }
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new()
                {
                    UserId = 1, UserName = "ComboUser", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night | UserShiftPermission.MorningEveningSameDay,
                    ExactNightShiftCount = 1
                },
                new()
                {
                    UserId = 2, UserName = "SingleShiftDonor", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
                    ExactNightShiftCount = 1
                },
                new()
                {
                    UserId = 3, UserName = "Helper3", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
                    ExactNightShiftCount = 1,
                    UnavailableDates = new List<DateTime> { day3 }
                },
                new()
                {
                    UserId = 4, UserName = "Helper4", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
                    ExactNightShiftCount = 1,
                    UnavailableShiftSlots = new List<ShiftSlotConstraint>
                    {
                        new() { Date = day3, ShiftLabel = ShiftLabel.Morning },
                        new() { Date = day3, ShiftLabel = ShiftLabel.Evening }
                    }
                },
                new()
                {
                    UserId = 5, UserName = "Helper5", IsActive = true, SpecialtyId = 3,
                    ShiftType = ShiftTypes.RotatingShift, ShiftSubType = ShiftSubTypes.ThreeShifts,
                    AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night,
                    ExactNightShiftCount = 0,
                    UnavailableDates = new List<DateTime> { day3 }
                }
            }
        };

        var solution = new ShiftSolution();
        // day0 (swapDate): U2 Night, U1 Evening (target already occupies swapDate), U3 Morning
        solution.AddAssignment(2, 9, day0, ShiftLabel.Night);
        solution.AddAssignment(1, 8, day0, ShiftLabel.Evening);
        solution.AddAssignment(3, 7, day0, ShiftLabel.Morning);
        // day1: U3 Night, U4 Morning, U5 Evening (U1 and U2 are free)
        solution.AddAssignment(3, 9, day1, ShiftLabel.Night);
        solution.AddAssignment(4, 7, day1, ShiftLabel.Morning);
        solution.AddAssignment(5, 8, day1, ShiftLabel.Evening);
        // day2 (nightDate): U1 Night (blocks U1 on day3 Morning!), U4 Morning, U5 Evening
        solution.AddAssignment(1, 9, day2, ShiftLabel.Night);
        solution.AddAssignment(4, 7, day2, ShiftLabel.Morning);
        solution.AddAssignment(5, 8, day2, ShiftLabel.Evening);
        // day3 (reliefDate): U4 Night, U2 Evening (conflicts if U2 takes day2 Night!), Morning MISSING (0/1)
        solution.AddAssignment(4, 9, day3, ShiftLabel.Night);
        solution.AddAssignment(2, 8, day3, ShiftLabel.Evening);

        ShiftCoverageGuard.ForceFillAllMissingCoverage(solution, constraints);

        // باید U1 از شب day2 آزاد شود، شب day0 را با U2 جابه‌جا کند (با واگذاری عصر day0 به U2)، عصر day3 را تحویل بگیرد و صبح day3 را تکمیل کند
        Assert.Empty(ShiftCoverageGuard.GetUnderCapacityViolations(solution, constraints));
        Assert.Empty(AdjacentShiftRestGuard.GetViolations(solution, constraints));
        Assert.Equal(1, solution.GetUserAllAssignments(1).Count(a => a.ShiftLabel == ShiftLabel.Night));
        Assert.Equal(1, solution.GetUserAllAssignments(2).Count(a => a.ShiftLabel == ShiftLabel.Night));
        Assert.Single(solution.GetShiftAssignments(7, day3), a => a.UserId == 1);
    }
}

