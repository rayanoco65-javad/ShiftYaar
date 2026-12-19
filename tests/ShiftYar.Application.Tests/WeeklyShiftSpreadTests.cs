using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class WeeklyShiftSpreadTests
{
    [Fact]
    public void GetWeeksInRange_Dey1405CrossingGregorianYear_CoversAll30DaysWithoutYearBoundarySplit()
    {
        var start = new DateTime(2026, 12, 22); // 1 Dey 1405 (Tuesday)
        var end = new DateTime(2027, 1, 20);   // 30 Dey 1405 (Wednesday)

        var weeks = WeeklyShiftSpreadRules.GetWeeksInRange(start, end);

        Assert.Equal(30, weeks.Sum(w => w.DayCount));
        Assert.Equal(5, weeks.Count); // Tue..Fri (4), Sat..Fri (7), Sat..Fri (7), Sat..Fri (7), Sat..Wed (5)
        Assert.Equal(4, weeks[0].DayCount);
        Assert.Equal(7, weeks[1].DayCount);
        Assert.Equal(7, weeks[2].DayCount);
        Assert.Equal(7, weeks[3].DayCount);
        Assert.Equal(5, weeks[4].DayCount);
    }

    [Fact]
    public void CalculateUserWeeklySpreadPenalty_FrontLoadedVsBalanced_PenalizesFrontLoaded()
    {
        var start = new DateTime(2026, 12, 22);
        var end = new DateTime(2027, 1, 20);

        // متعادل: ۱۵ شیفت در طول ۳۰ روز (هر روز در میان)
        var balanced = Enumerable.Range(0, 15)
            .Select(i => new SaShiftAssignment
            {
                UserId = 1,
                ShiftId = 1,
                ShiftLabel = ShiftLabel.Morning,
                Date = start.AddDays(i * 2)
            })
            .ToList();

        // نامتناسب: ۹ شیفت در ۱۰ روز اول، ۶ شیفت در ۲۰ روز باقیمانده
        var frontLoadedDates = new[]
        {
            0, 1, 2, 3, 4, 5, 6, 7, 8, // 9 shifts in first 9 days
            12, 16, 20, 24, 27, 29     // 6 shifts in remaining 20 days
        };
        var frontLoaded = frontLoadedDates
            .Select(d => new SaShiftAssignment
            {
                UserId = 1,
                ShiftId = 1,
                ShiftLabel = ShiftLabel.Morning,
                Date = start.AddDays(d)
            })
            .ToList();

        var balancedPenalty = WeeklyShiftSpreadRules.CalculateUserWeeklySpreadPenalty(balanced, start, end);
        var frontLoadedPenalty = WeeklyShiftSpreadRules.CalculateUserWeeklySpreadPenalty(frontLoaded, start, end);

        Assert.Equal(0.0, balancedPenalty);
        Assert.True(frontLoadedPenalty > 20.0, $"Expected high penalty for front-loaded schedule, got {frontLoadedPenalty}");
    }

    [Fact]
    public void WeeklyShiftSpreadGuard_OptimizeSpread_RebalancesFrontLoadedAndBackLoadedUsers()
    {
        var start = new DateTime(2026, 12, 22);
        var end = new DateTime(2027, 1, 20);

        var constraints = new ShiftConstraints
        {
            DepartmentId = 1,
            StartDate = start,
            EndDate = end,
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMaxConsecutiveShifts = false
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning
                }
            },
            UserConstraints = new List<UserConstraint>
            {
                new()
                {
                    UserId = 1,
                    SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Morning
                },
                new()
                {
                    UserId = 2,
                    SpecialtyId = 1,
                    ShiftType = ShiftTypes.RotatingShift,
                    AllowedShiftPermissions = UserShiftPermission.Morning
                }
            }
        };
        constraints.GlobalConstraints.MaxShiftsPerDay = 1;

        var solution = new ShiftSolution();
        // روزهای ۰..۱۴ برای کاربر ۱، روزهای ۱۵..۲۹ برای کاربر ۲ (به‌شدت نامتوازن در نیمهٔ اول و دوم ماه)
        for (int d = 0; d < 30; d++)
        {
            var userId = d < 15 ? 1 : 2;
            var date = start.AddDays(d);
            solution.Assignments[ShiftSolution.GetAssignmentKey(userId, 1, date)] = new SaShiftAssignment
            {
                UserId = userId,
                ShiftId = 1,
                ShiftLabel = ShiftLabel.Morning,
                Date = date
            };
        }

        var swaps = WeeklyShiftSpreadGuard.OptimizeSpread(solution, constraints);

        Assert.True(swaps > 0);
        Assert.Equal(15, solution.Assignments.Values.Count(a => a.UserId == 1));
        Assert.Equal(15, solution.Assignments.Values.Count(a => a.UserId == 2));

        var user1First10Days = solution.Assignments.Values.Count(a => a.UserId == 1 && a.Date < start.AddDays(10));
        var user2First10Days = solution.Assignments.Values.Count(a => a.UserId == 2 && a.Date < start.AddDays(10));

        // پس از متعادل‌سازی، هیچ‌کدام نباید تمام ۹-۱۰ روز اول را یکجا داشته باشند
        Assert.InRange(user1First10Days, 3, 7);
        Assert.InRange(user2First10Days, 3, 7);
    }
}
