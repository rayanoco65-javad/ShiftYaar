using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.UserModel.Services;
using ShiftYar.Domain.Entities.ShiftModel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Tests;

public class DepartmentNightQuotaCapacityCalculatorTests
{
    [Fact]
    public void Calculate_WithFourPediatriciansPerNightAnd31Days_Returns124TotalSlots()
    {
        var (start, _, days) = PersianMonthNightCalendar.GetMonthBounds(1405, 6);
        var monthDates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToList();
        var holidays = new HashSet<DateTime>();

        var nightShift = new Shift
        {
            Id = 1,
            DepartmentId = 10,
            Label = ShiftLabel.Night,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new()
                {
                    SpecialtyId = 1,
                    RequiredTottalCount = 4
                }
            }
        };

        var (totalSlots, _, headcountRegular, _) =
            DepartmentNightQuotaCapacityCalculator.Calculate(new[] { nightShift }, monthDates, holidays);

        Assert.Equal(4, headcountRegular);
        Assert.Equal(31 * 4, totalSlots);
        Assert.Equal(124, totalSlots);
    }

    [Fact]
    public void Calculate_WithoutSpecialtyRequirements_FallsBackToOnePersonPerNight()
    {
        var (start, _, days) = PersianMonthNightCalendar.GetMonthBounds(1405, 6);
        var monthDates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToList();

        var nightShift = new Shift
        {
            Id = 1,
            DepartmentId = 10,
            Label = ShiftLabel.Night,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>()
        };

        var (totalSlots, _, headcountRegular, _) =
            DepartmentNightQuotaCapacityCalculator.Calculate(new[] { nightShift }, monthDates, new HashSet<DateTime>());

        Assert.Equal(1, headcountRegular);
        Assert.Equal(days, totalSlots);
    }

    [Fact]
    public void Calculate_SumsMultipleSpecialtyRowsOnNightShift()
    {
        var monthDates = new[] { new DateTime(2026, 8, 17) };
        var nightShift = new Shift
        {
            Label = ShiftLabel.Night,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new() { RequiredTottalCount = 2 },
                new() { RequiredTottalCount = 4 }
            }
        };

        var (totalSlots, _, headcountRegular, _) =
            DepartmentNightQuotaCapacityCalculator.Calculate(new[] { nightShift }, monthDates, new HashSet<DateTime>());

        Assert.Equal(6, headcountRegular);
        Assert.Equal(6, totalSlots);
    }

    [Fact]
    public void Calculate_HolidayWeekendNightSlots_UseHolidayHeadcountWhenDefined()
    {
        var pc = new PersianCalendar();
        var year = 1405;
        var month = 4;
        var (start, end, days) = PersianMonthNightCalendar.GetMonthBounds(year, month);
        var monthDates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToList();
        var holidays = monthDates
            .Append(end.AddDays(1))
            .Where(d => d.DayOfWeek == DayOfWeek.Friday)
            .ToHashSet();

        var nightShift = new Shift
        {
            Label = ShiftLabel.Night,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new()
                {
                    RequiredTottalCount = 4,
                    HolidayRequiredTottalCount = 5
                }
            }
        };

        var (_, holidayWeekendSlots, _, headcountHoliday) =
            DepartmentNightQuotaCapacityCalculator.Calculate(new[] { nightShift }, monthDates, holidays);

        var holidayWeekendNightDays = monthDates.Count(d =>
            HolidayWeekendNightRules.IsHolidayWeekendNight(d, holidays));

        var expectedHolidayWeekendSlots = monthDates
            .Where(d => HolidayWeekendNightRules.IsHolidayWeekendNight(d, holidays))
            .Sum(d => holidays.Contains(d) ? headcountHoliday : 4);

        Assert.Equal(5, headcountHoliday);
        Assert.Equal(holidayWeekendNightDays, monthDates.Count(d =>
            HolidayWeekendNightRules.IsHolidayWeekendNight(d, holidays)));
        Assert.Equal(expectedHolidayWeekendSlots, holidayWeekendSlots);
    }

    [Fact]
    public void Calculate_WhenIncludeNightBeforeNonFridayHolidayDisabled_ExcludesEveOfNonFridayHolidayFromSlots()
    {
        var (start, end, days) = PersianMonthNightCalendar.GetMonthBounds(1405, 6);
        var monthDates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToList();
        var nonFridayHoliday = monthDates.First(d => d.DayOfWeek == DayOfWeek.Tuesday && d > start);
        var holidays = monthDates
            .Append(end.AddDays(1))
            .Where(d => d.DayOfWeek == DayOfWeek.Friday || d == nonFridayHoliday)
            .ToHashSet();

        var nightShift = new Shift
        {
            Id = 1,
            DepartmentId = 10,
            Label = ShiftLabel.Night,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new()
                {
                    SpecialtyId = 1,
                    RequiredTottalCount = 2,
                    HolidayRequiredTottalCount = 3
                }
            }
        };

        var (_, slotsWithEve, _, _) = DepartmentNightQuotaCapacityCalculator.Calculate(
            new[] { nightShift }, monthDates, holidays, includeNightBeforeNonFridayHoliday: true);
        var (_, slotsWithoutEve, headcountRegular, _) = DepartmentNightQuotaCapacityCalculator.Calculate(
            new[] { nightShift }, monthDates, holidays, includeNightBeforeNonFridayHoliday: false);

        Assert.Equal(slotsWithEve - headcountRegular, slotsWithoutEve);
    }

    [Fact]
    public void Calculate_WhenGeneralAndResponsibilityRowsCoexist_DoesNotDoubleCount()
    {
        var (start, _, days) = PersianMonthNightCalendar.GetMonthBounds(1405, 10);
        var monthDates = Enumerable.Range(0, days).Select(i => start.AddDays(i)).ToList();

        var nightShift = new Shift
        {
            Id = 9,
            DepartmentId = 3,
            Label = ShiftLabel.Night,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new() { SpecialtyId = 3, DepartmentResponsibilityId = null, RequiredTottalCount = 1 },
                new() { SpecialtyId = 3, DepartmentResponsibilityId = 36, RequiredTottalCount = 1 }
            }
        };

        var morningShift = new Shift
        {
            Id = 7,
            DepartmentId = 3,
            Label = ShiftLabel.Morning,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new() { SpecialtyId = 3, DepartmentResponsibilityId = null, RequiredTottalCount = 6 },
                new() { SpecialtyId = 3, DepartmentResponsibilityId = 36, RequiredTottalCount = 1 },
                new() { SpecialtyId = 3, DepartmentResponsibilityId = 41, RequiredTottalCount = 1 }
            }
        };

        var (nightSlots, _, nightHeadcount, _) =
            DepartmentNightQuotaCapacityCalculator.Calculate(new[] { nightShift }, monthDates, new HashSet<DateTime>());
        var (morningSlots, _, morningHeadcount, _) =
            DepartmentDayShiftQuotaCapacityCalculator.Calculate(ShiftLabel.Morning, new[] { morningShift }, monthDates, new HashSet<DateTime>());

        Assert.Equal(1, nightHeadcount);
        Assert.Equal(days, nightSlots);
        Assert.Equal(6, morningHeadcount);
        Assert.Equal(days * 6, morningSlots);
    }
}
