using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.OrTools.Models;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using ShiftYar.Domain.Entities.ShiftModel;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class HolidayStaffingRequirementTests
{
    [Fact]
    public void SpecialtyRequirement_ForDay_FallsBackToWeekday_WhenHolidayNull()
    {
        var req = new SpecialtyRequirement
        {
            RequiredMaleCount = 2,
            RequiredFemaleCount = 1,
            RequiredTotalCount = 3,
            OnCallTotalCount = 1
        };

        var holiday = req.ForDay(isHoliday: true);
        Assert.Equal(2, holiday.RequiredMaleCount);
        Assert.Equal(1, holiday.RequiredFemaleCount);
        Assert.Equal(3, holiday.RequiredTotalCount);
        Assert.Equal(1, holiday.OnCallTotalCount);
    }

    [Fact]
    public void SpecialtyRequirement_ForDay_UsesHolidayOverrides()
    {
        var req = new SpecialtyRequirement
        {
            RequiredMaleCount = 2,
            RequiredFemaleCount = 1,
            RequiredTotalCount = 3,
            HolidayRequiredMaleCount = 1,
            HolidayRequiredFemaleCount = 1,
            HolidayRequiredTotalCount = 2
        };

        var weekday = req.ForDay(false);
        var holiday = req.ForDay(true);

        Assert.Equal(3, weekday.RequiredTotalCount);
        Assert.Equal(2, holiday.RequiredTotalCount);
        Assert.Equal(1, holiday.RequiredMaleCount);
        Assert.Equal(1, holiday.RequiredFemaleCount);
    }

    [Fact]
    public void Optimize_UsesLowerHolidayStaffingCounts()
    {
        var start = new DateTime(2026, 8, 23);
        var holiday = start.AddDays(2);

        var users = Enumerable.Range(1, 6).Select(i => new UserConstraint
        {
            UserId = i,
            Gender = i % 2 == 0 ? UserGender.Female : UserGender.Male,
            SpecialtyId = 10,
            IsActive = true,
            ShiftType = ShiftTypes.RotatingShift,
            ShiftSubType = ShiftSubTypes.ThreeShifts,
            AllowedShiftLabels = [ShiftLabel.Morning],
            MaxConsecutiveShifts = 14,
            MinRestDaysBetweenShifts = 0,
            MaxShiftsPerWeek = 7
        }).ToList();

        var specialty = new SpecialtyRequirement
        {
            SpecialtyId = 10,
            RequiredMaleCount = 2,
            RequiredFemaleCount = 1,
            RequiredTotalCount = 3,
            HolidayRequiredMaleCount = 1,
            HolidayRequiredFemaleCount = 1,
            HolidayRequiredTotalCount = 2
        };

        var constraints = new ShiftConstraints
        {
            DepartmentId = 1,
            StartDate = start,
            EndDate = start.AddDays(4),
            HolidayDates = [holiday.Date],
            UserConstraints = users,
            ShiftRequirements =
            [
                new ShiftRequirement
                {
                    ShiftId = 1,
                    ShiftLabel = ShiftLabel.Morning,
                    DepartmentId = 1,
                    DurationHours = 8,
                    SpecialtyRequirements = [specialty]
                }
            ],
            HardRules = new HardRuleSet
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceMinRestDays = false,
                EnforceMaxConsecutiveShifts = false,
                EnforceSpecialtyCapacity = true
            },
            GlobalConstraints = new GlobalConstraints { MaxShiftsPerDay = 1 }
        };

        var parameters = new SimulatedAnnealingParameters
        {
            InitialTemperature = 400,
            FinalTemperature = 0.1,
            CoolingRate = 0.93,
            MaxIterations = 2000,
            MaxIterationsWithoutImprovement = 300,
            PenaltyWeight = 1000
        };

        for (var run = 0; run < 3; run++)
        {
            var solution = new SimulatedAnnealingScheduler(constraints, parameters).Optimize();

            for (var d = start.Date; d <= constraints.EndDate.Date; d = d.AddDays(1))
            {
                var regular = solution.GetShiftAssignments(1, d).Where(a => !a.IsOnCall).ToList();
                var expected = constraints.IsHoliday(d) ? 2 : 3;
                Assert.True(
                    regular.Count <= expected,
                    $"Run {run}: {d:yyyy-MM-dd} has {regular.Count} regulars but capacity is {expected}");

                if (constraints.IsHoliday(d))
                {
                    Assert.Equal(1, regular.Count(a => users.First(u => u.UserId == a.UserId).Gender == UserGender.Male));
                    Assert.Equal(1, regular.Count(a => users.First(u => u.UserId == a.UserId).Gender == UserGender.Female));
                }
            }
        }
    }

    [Fact]
    public void SpecialtyAndResponsibility_ForDate_DistinguishesFridayAndNonFridayHolidays_WithFallback()
    {
        var friday = new DateTime(2026, 12, 18); // Friday
        var wednesday = new DateTime(2026, 12, 23); // Wednesday

        var spec = new SpecialtyRequirement
        {
            RequiredTotalCount = 5,
            HolidayRequiredTotalCount = 2,
            NonFridayHolidayRequiredTotalCount = 3,
            OnCallTotalCount = 1,
            HolidayOnCallTotalCount = 2,
            NonFridayHolidayOnCallTotalCount = null // should fall back to HolidayOnCallTotalCount (2)
        };

        Assert.Equal(5, spec.ForDate(wednesday, isHoliday: false).RequiredTotalCount);
        Assert.Equal(2, spec.ForDate(friday, isHoliday: true).RequiredTotalCount);
        Assert.Equal(3, spec.ForDate(wednesday, isHoliday: true).RequiredTotalCount);
        Assert.Equal(2, spec.ForDate(wednesday, isHoliday: true).OnCallTotalCount);

        var resp = new ResponsibilityRequirement
        {
            RequiredTotalCount = 4,
            HolidayRequiredTotalCount = 1,
            NonFridayHolidayRequiredTotalCount = 2
        };

        Assert.Equal(4, resp.ForDate(wednesday, isHoliday: false).RequiredTotalCount);
        Assert.Equal(1, resp.ForDate(friday, isHoliday: true).RequiredTotalCount);
        Assert.Equal(2, resp.ForDate(wednesday, isHoliday: true).RequiredTotalCount);

        var respFallback = new ResponsibilityRequirement
        {
            RequiredTotalCount = 4,
            HolidayRequiredTotalCount = 1,
            NonFridayHolidayRequiredTotalCount = null
        };
        Assert.Equal(1, respFallback.ForDate(wednesday, isHoliday: true).RequiredTotalCount);
    }

    [Fact]
    public void ShiftRequirement_GetManagerRequirementForDate_SupportsThreeDayTypesAndFallback()
    {
        var friday = new DateTime(2026, 12, 18);
        var wednesday = new DateTime(2026, 12, 23);

        var shift = new ShiftRequirement
        {
            ManagerRequiredCount = 3,
            ManagerMinLevel1Count = 2,
            HolidayManagerRequiredCount = 1,
            HolidayManagerMinLevel1Count = 1,
            NonFridayHolidayManagerRequiredCount = 2,
            NonFridayHolidayManagerMinLevel1Count = null // falls back to HolidayManagerMinLevel1Count (1)
        };

        Assert.Equal((3, 2), shift.GetManagerRequirementForDate(wednesday, isHoliday: false));
        Assert.Equal((1, 1), shift.GetManagerRequirementForDate(friday, isHoliday: true));
        Assert.Equal((2, 1), shift.GetManagerRequirementForDate(wednesday, isHoliday: true));
    }

    [Fact]
    public void OrToolsConstraints_SupportsThreeDayTypes()
    {
        var friday = new DateTime(2026, 12, 18);
        var wednesday = new DateTime(2026, 12, 23);

        var spec = new OrToolsSpecialtyRequirement
        {
            RequiredTotalCount = 6,
            HolidayRequiredTotalCount = 2,
            NonFridayHolidayRequiredTotalCount = 4
        };
        Assert.Equal(6, spec.ForDate(wednesday, isHoliday: false).RequiredTotalCount);
        Assert.Equal(2, spec.ForDate(friday, isHoliday: true).RequiredTotalCount);
        Assert.Equal(4, spec.ForDate(wednesday, isHoliday: true).RequiredTotalCount);

        var shift = new OrToolsShiftRequirement
        {
            ManagerRequiredCount = 3,
            ManagerMinLevel1Count = 1,
            HolidayManagerRequiredCount = 1,
            HolidayManagerMinLevel1Count = 1,
            NonFridayHolidayManagerRequiredCount = 2,
            NonFridayHolidayManagerMinLevel1Count = 2
        };
        Assert.Equal((3, 1), shift.GetManagerRequirementForDate(wednesday, isHoliday: false));
        Assert.Equal((1, 1), shift.GetManagerRequirementForDate(friday, isHoliday: true));
        Assert.Equal((2, 2), shift.GetManagerRequirementForDate(wednesday, isHoliday: true));
    }

    [Fact]
    public void CapacityCalculators_DistinguishFridayAndNonFridayHolidays()
    {
        var friday = new DateTime(2026, 12, 18);
        var wednesday = new DateTime(2026, 12, 23);
        var thursday = new DateTime(2026, 12, 24);

        var shifts = new List<Shift>
        {
            new()
            {
                Id = 1,
                Label = ShiftLabel.Morning,
                RequiredSpecialties =
                [
                    new ShiftRequiredSpecialty
                    {
                        SpecialtyId = 1,
                        RequiredTottalCount = 5,
                        HolidayRequiredTottalCount = 2,
                        NonFridayHolidayRequiredTottalCount = 3
                    }
                ]
            },
            new()
            {
                Id = 2,
                Label = ShiftLabel.Night,
                RequiredSpecialties =
                [
                    new ShiftRequiredSpecialty
                    {
                        SpecialtyId = 1,
                        RequiredTottalCount = 4,
                        HolidayRequiredTottalCount = 1,
                        NonFridayHolidayRequiredTottalCount = 2
                    }
                ]
            }
        };

        var holidays = new HashSet<DateTime> { friday.Date, wednesday.Date };
        var monthDates = new List<DateTime> { friday, wednesday, thursday };

        var dayCap = DepartmentDayShiftQuotaCapacityCalculator.Calculate(ShiftLabel.Morning, shifts, monthDates, holidays);
        // Friday (2) + Wednesday (3) + Thursday regular (5) = 10 total, 5 holiday
        Assert.Equal(10, dayCap.TotalShiftSlots);
        Assert.Equal(5, dayCap.HolidayShiftSlots);

        var nightCap = DepartmentNightQuotaCapacityCalculator.Calculate(shifts, monthDates, holidays);
        // Friday (1) + Wednesday (2) + Thursday regular (4) = 7 total
        Assert.Equal(7, nightCap.TotalNightSlots);
    }
}
