using ShiftYar.Application.Common.Utilities;
using Xunit;

namespace ShiftYar.Application.Tests;

public class HolidayWeekendNightRulesTests
{
    [Fact]
    public void FridayHoliday_ThursdayNightAndFridayNight_CountAsWeekend()
    {
        var holidays = new HashSet<DateTime> { new(2026, 7, 24) }; // Friday
        var thursday = new DateTime(2026, 7, 23);
        var friday = new DateTime(2026, 7, 24);
        var wednesday = new DateTime(2026, 7, 22);

        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(friday, holidays));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(thursday, holidays));
        Assert.False(HolidayWeekendNightRules.IsHolidayWeekendNight(wednesday, holidays));
    }

    [Fact]
    public void ThursdayAndFridayHoliday_WednesdayNightAlsoCounts()
    {
        var holidays = new HashSet<DateTime>
        {
            new(2026, 7, 23), // Thursday
            new(2026, 7, 24)  // Friday
        };
        var wednesday = new DateTime(2026, 7, 22);
        var thursday = new DateTime(2026, 7, 23);
        var friday = new DateTime(2026, 7, 24);
        var tuesday = new DateTime(2026, 7, 21);

        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(wednesday, holidays));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(thursday, holidays));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(friday, holidays));
        Assert.False(HolidayWeekendNightRules.IsHolidayWeekendNight(tuesday, holidays));
    }

    [Fact]
    public void NonFridayHoliday_WhenIncludeEveDisabled_OnlyHolidayNightAndThursdayBeforeFridayCount()
    {
        var holidays = new HashSet<DateTime>
        {
            new(2026, 7, 21), // Tuesday (official non-Friday holiday)
            new(2026, 7, 24)  // Friday
        };
        var monday = new DateTime(2026, 7, 20);
        var tuesday = new DateTime(2026, 7, 21);
        var wednesday = new DateTime(2026, 7, 22);
        var thursday = new DateTime(2026, 7, 23);
        var friday = new DateTime(2026, 7, 24);

        // Default (true): Monday night before Tuesday holiday counts
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(monday, holidays, includeNightBeforeNonFridayHoliday: true));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(tuesday, holidays, includeNightBeforeNonFridayHoliday: true));

        // Disabled (false): Monday night does NOT count, but Tuesday (holiday itself), Thursday (before Friday), and Friday still count
        Assert.False(HolidayWeekendNightRules.IsHolidayWeekendNight(monday, holidays, includeNightBeforeNonFridayHoliday: false));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(tuesday, holidays, includeNightBeforeNonFridayHoliday: false));
        Assert.False(HolidayWeekendNightRules.IsHolidayWeekendNight(wednesday, holidays, includeNightBeforeNonFridayHoliday: false));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(thursday, holidays, includeNightBeforeNonFridayHoliday: false));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(friday, holidays, includeNightBeforeNonFridayHoliday: false));
    }

    [Fact]
    public void ThursdayAndFridayHoliday_WhenIncludeEveDisabled_WednesdayDoesNotCount()
    {
        var holidays = new HashSet<DateTime>
        {
            new(2026, 7, 23), // Thursday (non-Friday holiday)
            new(2026, 7, 24)  // Friday
        };
        var wednesday = new DateTime(2026, 7, 22);
        var thursday = new DateTime(2026, 7, 23);
        var friday = new DateTime(2026, 7, 24);

        Assert.False(HolidayWeekendNightRules.IsHolidayWeekendNight(wednesday, holidays, includeNightBeforeNonFridayHoliday: false));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(thursday, holidays, includeNightBeforeNonFridayHoliday: false));
        Assert.True(HolidayWeekendNightRules.IsHolidayWeekendNight(friday, holidays, includeNightBeforeNonFridayHoliday: false));
    }
}
