using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class ExactHolidayDayShiftQuotaTests
{
    [Fact]
    public void EnforceAll_SatisfiesHolidayMorningAndEveningQuotas_EvenWhenExactHolidayShiftCountReachedByWeekendNights()
    {
        var start = new DateTime(2026, 12, 22);
        var end = new DateTime(2027, 1, 20);
        var holidays = new List<DateTime>
        {
            new(2026, 12, 25),
            new(2027, 1, 1),
            new(2027, 1, 4),
            new(2027, 1, 8),
            new(2027, 1, 15),
            new(2027, 1, 19),
        };

        var constraints = new ShiftConstraints
        {
            StartDate = start,
            EndDate = end,
            HolidayDates = holidays.ToHashSet(),
            GlobalConstraints = new GlobalConstraints
            {
                MaxShiftsPerDay = 1
            },
            ShiftRequirements = new List<ShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 2, HolidayRequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftLabel = ShiftLabel.Evening,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 2, HolidayRequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 3,
                    ShiftLabel = ShiftLabel.Night,
                    SpecialtyRequirements = new List<SpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1, HolidayRequiredTotalCount = 1 }
                    }
                }
            }
        };

        for (var i = 1; i <= 8; i++)
        {
            var isFemale = i <= 4;
            constraints.UserConstraints.Add(new UserConstraint
            {
                UserId = i,
                IsActive = true,
                SpecialtyId = 1,
                ShiftType = ShiftTypes.RotatingShift,
                Gender = isFemale ? UserGender.Female : UserGender.Male,
                MaxConsecutiveShifts = 6,
                ExactHolidayMorningShiftCount = isFemale ? 1 : (i <= 6 ? 1 : 0),
                ExactHolidayEveningShiftCount = isFemale ? 1 : (i >= 7 ? 1 : 0),
                ExactHolidayShiftCount = isFemale ? 2 : 1
            });
        }

        var solution = new ShiftSolution();
        // Give user 1 & 2 weekend nights (non-holiday Fridays) so CountTotalHolidayShifts >= ExactHolidayShiftCount
        solution.AddAssignment(1, 3, new DateTime(2026, 12, 24), ShiftLabel.Night, false);
        solution.AddAssignment(1, 3, new DateTime(2027, 1, 7), ShiftLabel.Night, false);

        // Fill all 6 holiday Morning & Evening slots with users 1..3 (creating surplus on them and deficit on 4..8)
        for (var h = 0; h < holidays.Count; h++)
        {
            solution.AddAssignment((h % 2) + 1, 1, holidays[h], ShiftLabel.Morning, false);
            solution.AddAssignment((h % 2) + 1, 2, holidays[h], ShiftLabel.Evening, false);
        }

        ExactDayShiftQuotaGuard.EnforceAll(solution, constraints);

        var morningViolations = ExactDayShiftQuotaGuard.GetViolations(solution, constraints, ShiftLabel.Morning);
        var eveningViolations = ExactDayShiftQuotaGuard.GetViolations(solution, constraints, ShiftLabel.Evening);

        Assert.Empty(morningViolations);
        Assert.Empty(eveningViolations);
    }
}
