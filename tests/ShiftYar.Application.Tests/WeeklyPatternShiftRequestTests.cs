using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.OrTools;
using ShiftYar.Application.Features.ShiftModel.OrTools.Models;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using ShiftYar.Application.Features.ShiftRequestModel.Services;
using ShiftYar.Domain.Entities.ShiftRequestModel;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class WeeklyPatternShiftRequestTests
{
    private static SimulatedAnnealingParameters FastSaParams => new()
    {
        InitialTemperature = 400,
        FinalTemperature = 0.1,
        CoolingRate = 0.93,
        MaxIterations = 1200,
        MaxIterationsWithoutImprovement = 200,
        PenaltyWeight = 1000,
        RandomSeed = 42
    };

    private static ShiftConstraints BuildSaConstraints(
        DateTime start,
        int days,
        List<UserConstraint> users,
        int morningReq = 1,
        int eveningReq = 1,
        int nightReq = 1,
        int maxShiftsPerDay = 2)
    {
        return new ShiftConstraints
        {
            DepartmentId = 1,
            StartDate = start.Date,
            EndDate = start.Date.AddDays(days - 1),
            GlobalConstraints = new GlobalConstraints
            {
                MaxShiftsPerDay = maxShiftsPerDay,
                RequireShiftManager = false,
                RequireGenderBalance = false
            },
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = true,
                EnforceMaxConsecutiveShifts = false,
                EnforceSpecialtyCapacity = true,
                EnforceProductivityHours = false,
                EnforceMaxConsecutiveWorkHours = false,
                EnforceOvertimeConsent = false
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    DepartmentId = 1,
                    StartTime = new TimeSpan(7, 0, 0),
                    EndTime = new TimeSpan(13, 0, 0),
                    DurationHours = 6,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = morningReq }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftLabel = ShiftLabel.Evening,
                    DepartmentId = 1,
                    StartTime = new TimeSpan(13, 0, 0),
                    EndTime = new TimeSpan(19, 0, 0),
                    DurationHours = 6,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = eveningReq }
                    }
                },
                new()
                {
                    ShiftId = 3,
                    ShiftLabel = ShiftLabel.Night,
                    DepartmentId = 1,
                    StartTime = new TimeSpan(19, 0, 0),
                    EndTime = new TimeSpan(7, 0, 0),
                    DurationHours = 12,
                    DurationMinutes = 720,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = nightReq }
                    }
                }
            },
            UserConstraints = users
        };
    }

    private static UserConstraint CreateSaUser(
        int id,
        UserShiftPermission perms = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night | UserShiftPermission.MorningEveningSameDay | UserShiftPermission.MorningNightSameDay)
    {
        return new UserConstraint
        {
            UserId = id,
            UserName = $"User {id}",
            Gender = id % 2 == 0 ? UserGender.Female : UserGender.Male,
            SpecialtyId = 1,
            IsActive = true,
            ShiftType = ShiftTypes.RotatingShift,
            ShiftSubType = ShiftSubTypes.ThreeShifts,
            AllowedShiftPermissions = perms,
            AllowedShiftLabels = ShiftEligibilityResolver.GetStandaloneLabels(perms).ToList(),
            MaxConsecutiveShifts = 10,
            MinRestDaysBetweenShifts = 1,
            MaxShiftsPerWeek = 7,
            MaxNightShiftsPerMonth = 15,
            OvertimeConsent = true
        };
    }

    private static OrToolsConstraints BuildOrToolsConstraints(
        DateTime start,
        int days,
        List<OrToolsUserConstraint> users,
        int morningReq = 1,
        int eveningReq = 1,
        int nightReq = 1,
        int maxShiftsPerDay = 2)
    {
        return new OrToolsConstraints
        {
            DepartmentId = 1,
            StartDate = start.Date,
            EndDate = start.Date.AddDays(days - 1),
            GlobalConstraints = new OrToolsGlobalConstraints
            {
                MaxShiftsPerDay = maxShiftsPerDay
            },
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = true,
                EnforceMaxConsecutiveShifts = false,
                EnforceSpecialtyCapacity = true,
                EnforceProductivityHours = false,
                AllowEveningAfterNightShift = false,
                AllowNightShiftAfterNightShift = false
            },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 1, ShiftIndex = 0, ShiftLabel = ShiftLabel.Morning, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = morningReq } }
                },
                new()
                {
                    ShiftId = 2, ShiftIndex = 1, ShiftLabel = ShiftLabel.Evening, DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = eveningReq } }
                },
                new()
                {
                    ShiftId = 3, ShiftIndex = 2, ShiftLabel = ShiftLabel.Night, DurationMinutes = 720,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement> { new() { SpecialtyId = 1, RequiredTotalCount = nightReq } }
                }
            },
            UserConstraints = users
        };
    }

    private static OrToolsUserConstraint CreateOrToolsUser(int id)
    {
        return new OrToolsUserConstraint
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
            AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night | UserShiftPermission.MorningEveningSameDay | UserShiftPermission.MorningNightSameDay,
            MaxConsecutiveShifts = 10,
            MinRestDaysBetweenShifts = 1,
            MaxShiftsPerWeek = 7,
            MaxNightShiftsPerMonth = 15,
            OvertimeConsent = true
        };
    }

    [Fact]
    public void Type1_ConditionalWeeklyPatternME_OnWedThu_SA_NeverAssignsPartialOrNightOnThoseDays()
    {
        // 2026-12-19 is Saturday
        var start = new DateTime(2026, 12, 19);
        var users = Enumerable.Range(1, 6).Select(id => CreateSaUser(id)).ToList();
        users[0].WeeklyDayPatternRules.Add(new WeeklyDayPatternRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            WeekdaysMask = WeekdayMask.Wednesday | WeekdayMask.Thursday,
            TargetPattern = ShiftRequestPattern.MorningEvening,
            IsMandatory = false
        });

        var constraints = BuildSaConstraints(start, 14, users, morningReq: 1, eveningReq: 1, nightReq: 1);
        var solution = new SimulatedAnnealingScheduler(constraints, FastSaParams).Optimize();

        Assert.Empty(ShiftEligibilityGuard.GetViolations(solution, constraints));
        Assert.Empty(CoupledShiftRuleGuard.GetViolations(solution, constraints));

        for (var i = 0; i < 14; i++)
        {
            var d = start.AddDays(i);
            if (d.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday)
            {
                var labels = solution.GetUserAssignments(1, d).Select(a => a.ShiftLabel).OrderBy(x => x).ToList();
                Assert.True(
                    labels.Count == 0 || (labels.Count == 2 && labels.Contains(ShiftLabel.Morning) && labels.Contains(ShiftLabel.Evening)),
                    $"Expected OFF or ME on {d:yyyy-MM-dd} ({d.DayOfWeek}), got [{string.Join(",", labels)}]");
            }
        }
    }

    [Fact]
    public void Type1_ConditionalWeeklyPatternME_OnWedThu_OrTools_NeverAssignsPartialOrNightOnThoseDays()
    {
        var start = new DateTime(2026, 12, 19);
        var users = Enumerable.Range(1, 6).Select(CreateOrToolsUser).ToList();
        users[0].WeeklyDayPatternRules.Add(new WeeklyDayPatternRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            WeekdaysMask = WeekdayMask.Wednesday | WeekdayMask.Thursday,
            TargetPattern = ShiftRequestPattern.MorningEvening,
            IsMandatory = false
        });

        var constraints = BuildOrToolsConstraints(start, 14, users);
        var solution = new OrToolsCPSatScheduler(constraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 1 }).Optimize();

        Assert.True(solution.Status is OrToolsSolverStatus.Optimal or OrToolsSolverStatus.Feasible);

        for (var i = 0; i < 14; i++)
        {
            var d = start.AddDays(i);
            if (d.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday)
            {
                var labels = solution.Assignments.Values
                    .Where(a => a.UserId == 1 && a.Date.Date == d.Date)
                    .Select(a => a.ShiftLabel)
                    .OrderBy(x => x)
                    .ToList();
                Assert.True(
                    labels.Count == 0 || (labels.Count == 2 && labels.Contains(ShiftLabel.Morning) && labels.Contains(ShiftLabel.Evening)),
                    $"Expected OFF or ME on {d:yyyy-MM-dd} ({d.DayOfWeek}), got [{string.Join(",", labels)}]");
            }
        }
    }

    [Fact]
    public void Type2_NightAllowedWeekdays_SA_And_OrTools_PlaceAllNightsOnlyOnAllowedWeekdays()
    {
        // 2026-12-19 (Sat) .. 2027-01-01 (Fri) = 14 days (2 Wednesdays, 2 Thursdays)
        var start = new DateTime(2026, 12, 19);

        // SA
        var saUsers = Enumerable.Range(1, 6).Select(id => CreateSaUser(id)).ToList();
        saUsers[0].ExactNightShiftCount = 2;
        saUsers[0].NightAllowedWeekdaysRules.Add(new NightAllowedWeekdaysRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            AllowedWeekdaysMask = WeekdayMask.Wednesday | WeekdayMask.Thursday
        });
        var saConstraints = BuildSaConstraints(start, 14, saUsers);
        var saSolution = new SimulatedAnnealingScheduler(saConstraints, FastSaParams).Optimize();

        var saNights = saSolution.GetUserAllAssignments(1).Where(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall).ToList();
        Assert.True(saNights.Count >= 2, $"Expected at least 2 nights, got {saNights.Count}");
        Assert.All(saNights, n => Assert.True(
            n.Date.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday,
            $"Night assigned on disallowed weekday {n.Date:yyyy-MM-dd} ({n.Date.DayOfWeek})"));

        // OR-Tools
        var otUsers = Enumerable.Range(1, 6).Select(CreateOrToolsUser).ToList();
        otUsers[0].ExactNightShiftCount = 2;
        otUsers[0].NightAllowedWeekdaysRules.Add(new NightAllowedWeekdaysRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            AllowedWeekdaysMask = WeekdayMask.Wednesday | WeekdayMask.Thursday
        });
        var otConstraints = BuildOrToolsConstraints(start, 14, otUsers);
        var otSolution = new OrToolsCPSatScheduler(otConstraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 1 }).Optimize();

        Assert.True(otSolution.Status is OrToolsSolverStatus.Optimal or OrToolsSolverStatus.Feasible);
        var otNights = otSolution.Assignments.Values.Where(a => a.UserId == 1 && a.ShiftLabel == ShiftLabel.Night).ToList();
        Assert.True(otNights.Count >= 2);
        Assert.All(otNights, n => Assert.True(
            n.Date.DayOfWeek is DayOfWeek.Wednesday or DayOfWeek.Thursday,
            $"OR-Tools night assigned on disallowed weekday {n.Date:yyyy-MM-dd} ({n.Date.DayOfWeek})"));
    }

    [Fact]
    public void Type2_NightQuotaEligibility_MaxFeasibleNights_RespectsAllowedWeekdaysAndNonConsecutiveRule()
    {
        // 14 days (2 Wed + 2 Thu). Since Wed+Thu are consecutive and AllowNightShiftAfterNightShift=false, max = 2!
        var start = new DateTime(2026, 12, 19);
        var user = CreateSaUser(1);
        user.NightAllowedWeekdaysRules.Add(new NightAllowedWeekdaysRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            AllowedWeekdaysMask = WeekdayMask.Wednesday | WeekdayMask.Thursday
        });

        var constraints = BuildSaConstraints(start, 14, new List<UserConstraint> { user });
        var maxFeasible = NightQuotaEligibility.CalculateMaxFeasibleNightShifts(user, constraints);
        Assert.Equal(2, maxFeasible);
    }

    [Fact]
    public void Type3_OddEvenWeekdayPattern_RespectsOddM_EvenE_FridayFree_NightExempt_And_WedMorningOnBecomesME()
    {
        // 2026-12-19 = Saturday (Even)
        // 2026-12-23 = Wednesday (Even) -> User 1 has explicit ON Morning! Without Evening OFF -> should become ME!
        // 2026-12-30 = Wednesday (Even) -> User 1 has explicit ON Morning + explicit OFF Evening -> should become M only!
        var start = new DateTime(2026, 12, 19);
        var wed1 = new DateTime(2026, 12, 23); // Even Wednesday
        var wed2 = new DateTime(2026, 12, 30); // Even Wednesday

        // SA test
        var saUsers = Enumerable.Range(1, 6).Select(id => CreateSaUser(id)).ToList();
        saUsers[0].OddEvenWeekdayPatternRules.Add(new OddEvenWeekdayPatternRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            OddDayPattern = ShiftRequestPattern.Morning,
            EvenDayPattern = ShiftRequestPattern.Evening
        });
        saUsers[0].RequiredShiftSlots.Add(new ShiftSlotConstraint { Date = wed1, ShiftLabel = ShiftLabel.Morning });
        saUsers[0].RequiredShiftSlots.Add(new ShiftSlotConstraint { Date = wed2, ShiftLabel = ShiftLabel.Morning });
        saUsers[0].UnavailableShiftSlots.Add(new ShiftSlotConstraint { Date = wed2, ShiftLabel = ShiftLabel.Evening });

        var saConstraints = BuildSaConstraints(start, 14, saUsers, morningReq: 1, eveningReq: 1, nightReq: 1, maxShiftsPerDay: 2);
        var saSolution = new SimulatedAnnealingScheduler(saConstraints, FastSaParams).Optimize();

        Assert.Empty(ShiftEligibilityGuard.GetViolations(saSolution, saConstraints));
        Assert.Empty(CoupledShiftRuleGuard.GetViolations(saSolution, saConstraints));

        var wed1Labels = saSolution.GetUserAssignments(1, wed1).Select(a => a.ShiftLabel).ToHashSet();
        Assert.Contains(ShiftLabel.Morning, wed1Labels);
        Assert.Contains(ShiftLabel.Evening, wed1Labels); // Explicit ON M on Even Wed -> ME!

        var wed2Labels = saSolution.GetUserAssignments(1, wed2).Select(a => a.ShiftLabel).ToHashSet();
        Assert.Contains(ShiftLabel.Morning, wed2Labels);
        Assert.DoesNotContain(ShiftLabel.Evening, wed2Labels); // Evening OFF -> M only!

        for (var i = 0; i < 14; i++)
        {
            var d = start.AddDays(i);
            if (d.Date == wed1.Date || d.Date == wed2.Date || d.DayOfWeek == DayOfWeek.Friday)
            {
                continue;
            }

            var labels = saSolution.GetUserAssignments(1, d).Select(a => a.ShiftLabel).ToList();
            if (ShiftRequestEnumHelpers.IsEvenPersianWeekday(d.DayOfWeek))
            {
                Assert.DoesNotContain(ShiftLabel.Morning, labels);
                Assert.False(labels.Contains(ShiftLabel.Evening) && labels.Contains(ShiftLabel.Night), "EN is forbidden");
            }
            else if (ShiftRequestEnumHelpers.IsOddPersianWeekday(d.DayOfWeek))
            {
                Assert.DoesNotContain(ShiftLabel.Evening, labels);
            }
        }

        // OR-Tools test
        var otUsers = Enumerable.Range(1, 6).Select(CreateOrToolsUser).ToList();
        otUsers[0].OddEvenWeekdayPatternRules.Add(new OddEvenWeekdayPatternRule
        {
            StartDate = start,
            EndDate = start.AddDays(13),
            OddDayPattern = ShiftRequestPattern.Morning,
            EvenDayPattern = ShiftRequestPattern.Evening
        });
        otUsers[0].RequiredShiftSlots.Add((4, ShiftLabel.Morning));  // wed1
        otUsers[0].RequiredShiftSlots.Add((11, ShiftLabel.Morning)); // wed2
        otUsers[0].UnavailableShiftSlots.Add((11, ShiftLabel.Evening)); // wed2 Evening OFF

        var otConstraints = BuildOrToolsConstraints(start, 14, otUsers, maxShiftsPerDay: 2);
        var otSolution = new OrToolsCPSatScheduler(otConstraints, new OrToolsParameters { MaxTimeInSeconds = 10, NumSearchWorkers = 1 }).Optimize();

        Assert.True(otSolution.Status is OrToolsSolverStatus.Optimal or OrToolsSolverStatus.Feasible);

        var otWed1 = otSolution.Assignments.Values.Where(a => a.UserId == 1 && a.Date.Date == wed1).Select(a => a.ShiftLabel).ToHashSet();
        Assert.Contains(ShiftLabel.Morning, otWed1);
        Assert.Contains(ShiftLabel.Evening, otWed1);

        var otWed2 = otSolution.Assignments.Values.Where(a => a.UserId == 1 && a.Date.Date == wed2).Select(a => a.ShiftLabel).ToHashSet();
        Assert.Contains(ShiftLabel.Morning, otWed2);
        Assert.DoesNotContain(ShiftLabel.Evening, otWed2);
    }

    [Fact]
    public void Type3_OddEvenWeekdayPattern_AllowsMorningNightComboOnOddDays_AndFridayUnrestricted()
    {
        var tuesday = new DateTime(2026, 12, 22); // Odd
        var friday = new DateTime(2026, 12, 25);  // Friday (neither even nor odd)
        var monday = new DateTime(2026, 12, 21);  // Even

        var user = CreateSaUser(1);
        user.OddEvenWeekdayPatternRules.Add(new OddEvenWeekdayPatternRule
        {
            StartDate = monday,
            EndDate = friday,
            OddDayPattern = ShiftRequestPattern.Morning,
            EvenDayPattern = ShiftRequestPattern.Evening
        });

        // Odd Tuesday: M allowed, N allowed, M+N allowed, E blocked
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Morning, 2, true, tuesday));
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, new[] { ShiftLabel.Morning }, ShiftLabel.Night, 2, true, tuesday));
        Assert.False(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Evening, 2, true, tuesday));

        // Even Monday: E allowed, N allowed (alone), M blocked, E+N blocked
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Evening, 2, true, monday));
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Night, 2, true, monday));
        Assert.False(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Morning, 2, true, monday));
        Assert.False(ShiftEligibilityResolver.IsAssignmentAllowed(user, new[] { ShiftLabel.Evening }, ShiftLabel.Night, 2, true, monday));

        // Friday: M, E, N all allowed
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Morning, 2, true, friday));
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Evening, 2, true, friday));
        Assert.True(ShiftEligibilityResolver.IsAssignmentAllowed(user, Array.Empty<ShiftLabel>(), ShiftLabel.Night, 2, true, friday));
    }

    [Fact]
    public void ConflictChecks_DetectConflictingMonthlyRules_ButAllowNonConflictingOnes()
    {
        var conflictMethod = typeof(ShiftRequestService).GetMethod(
            "CheckRecurringRuleConflict",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(conflictMethod);

        var oddEven1 = new ShiftRequest
        {
            RequestType = RequestType.OddEvenWeekdayPattern,
            OddDayPattern = ShiftRequestPattern.Morning,
            EvenDayPattern = ShiftRequestPattern.Evening
        };
        var oddEven2 = new ShiftRequest
        {
            RequestType = RequestType.OddEvenWeekdayPattern,
            OddDayPattern = ShiftRequestPattern.Evening,
            EvenDayPattern = ShiftRequestPattern.Morning
        };
        Assert.NotNull((string?)conflictMethod!.Invoke(null, new object[] { oddEven1, oddEven2 }));

        // WeeklyDayPattern on Wednesday = ME conflicts with OddEven (Even=E)
        var weeklyWedMe = new ShiftRequest
        {
            RequestType = RequestType.WeeklyDayPattern,
            WeekdaysMask = WeekdayMask.Wednesday,
            TargetPattern = ShiftRequestPattern.MorningEvening,
            IsMandatoryRule = false
        };
        Assert.NotNull((string?)conflictMethod.Invoke(null, new object[] { weeklyWedMe, oddEven1 }));

        // WeeklyDayPattern on Friday = ME does NOT conflict with OddEven (Friday is unrestricted)
        var weeklyFriMe = new ShiftRequest
        {
            RequestType = RequestType.WeeklyDayPattern,
            WeekdaysMask = WeekdayMask.Friday,
            TargetPattern = ShiftRequestPattern.MorningEvening,
            IsMandatoryRule = false
        };
        Assert.Null((string?)conflictMethod.Invoke(null, new object[] { weeklyFriMe, oddEven1 }));

        // Two WeeklyDayPattern on disjoint weekdays (Wed vs Thu) do NOT conflict
        var weeklyThuM = new ShiftRequest
        {
            RequestType = RequestType.WeeklyDayPattern,
            WeekdaysMask = WeekdayMask.Thursday,
            TargetPattern = ShiftRequestPattern.Morning
        };
        Assert.Null((string?)conflictMethod.Invoke(null, new object[] { weeklyWedMe, weeklyThuM }));

        // Two NightAllowedWeekdays in same range conflict
        var night1 = new ShiftRequest { RequestType = RequestType.NightAllowedWeekdays, WeekdaysMask = WeekdayMask.Wednesday };
        var night2 = new ShiftRequest { RequestType = RequestType.NightAllowedWeekdays, WeekdaysMask = WeekdayMask.Thursday };
        Assert.NotNull((string?)conflictMethod.Invoke(null, new object[] { night1, night2 }));
    }
}
