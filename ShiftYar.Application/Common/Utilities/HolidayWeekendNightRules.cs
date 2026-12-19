using System;
using System.Collections.Generic;

namespace ShiftYar.Application.Common.Utilities;

/// <summary>
/// شبِ «آخر هفته / تعطیل» برای سهمیه دقیق:
/// - شب همان روز تعطیل (جمعه یا غیرجمعه)، یا
/// - در صورت فعال بودن <c>includeNightBeforeNonFridayHoliday</c> (پیش‌فرض true): شبِ قبل از هر تعطیل رسمی (جمعه یا غیرجمعه)؛
/// - در صورت false بودن: فقط پنجشنبه شب (قبل از جمعه تعطیل) + شب خود روز تعطیل.
/// </summary>
public static class HolidayWeekendNightRules
{
    public static bool IsHolidayWeekendNight(
        DateTime nightDate,
        Func<DateTime, bool> isHoliday,
        bool includeNightBeforeNonFridayHoliday = true)
    {
        var d = nightDate.Date;
        if (isHoliday(d))
        {
            return true;
        }

        if (!isHoliday(d.AddDays(1)))
        {
            return false;
        }

        return includeNightBeforeNonFridayHoliday || d.DayOfWeek == DayOfWeek.Thursday;
    }

    public static bool IsHolidayWeekendNight(
        DateTime nightDate,
        ISet<DateTime> holidayDates,
        bool includeNightBeforeNonFridayHoliday = true)
    {
        return IsHolidayWeekendNight(
            nightDate,
            d => holidayDates.Contains(d),
            includeNightBeforeNonFridayHoliday);
    }
}
