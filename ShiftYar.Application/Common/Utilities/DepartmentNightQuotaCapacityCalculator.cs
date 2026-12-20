using ShiftYar.Application.Features.UserModel.Services;
using ShiftYar.Domain.Entities.ShiftModel;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Common.Utilities;

/// <summary>
/// ظرفیت مجموع سهمیه شب ماهانه دپارتمان = تعداد شب‌های ماه × نفر موردنیاز در هر شیفت شب
/// (جمع <see cref="ShiftRequiredSpecialty.RequiredTottalCount"/> برای شیفت‌های شب).
/// </summary>
public static class DepartmentNightQuotaCapacityCalculator
{
    public static (int TotalNightSlots, int HolidayWeekendNightSlots, int HeadcountPerRegularNight, int HeadcountPerHolidayNight)
        Calculate(
            IEnumerable<Shift> departmentShifts,
            IReadOnlyCollection<DateTime> monthDates,
            ISet<DateTime> holidayDates,
            bool includeNightBeforeNonFridayHoliday = true)
    {
        var nightShifts = (departmentShifts ?? Enumerable.Empty<Shift>())
            .Where(s => s.Label == ShiftLabel.Night)
            .ToList();

        var headcountPerRegularNight = SumRequiredHeadcount(nightShifts, DayStaffingType.Regular);
        var headcountPerFridayHolidayNight = SumRequiredHeadcount(nightShifts, DayStaffingType.FridayHoliday);
        var headcountPerNonFridayHolidayNight = SumRequiredHeadcount(nightShifts, DayStaffingType.NonFridayHoliday);

        if (headcountPerRegularNight <= 0 && headcountPerFridayHolidayNight <= 0 && headcountPerNonFridayHolidayNight <= 0)
        {
            headcountPerRegularNight = 1;
            headcountPerFridayHolidayNight = 1;
            headcountPerNonFridayHolidayNight = 1;
        }
        else
        {
            if (headcountPerFridayHolidayNight <= 0)
            {
                headcountPerFridayHolidayNight = headcountPerRegularNight;
            }
            if (headcountPerNonFridayHolidayNight <= 0)
            {
                headcountPerNonFridayHolidayNight = headcountPerFridayHolidayNight;
            }
        }

        var distinctDays = monthDates.Select(d => d.Date).Distinct().OrderBy(d => d).ToList();
        var totalNightSlots = 0;
        var holidayWeekendNightSlots = 0;

        foreach (var date in distinctDays)
        {
            var isHoliday = holidayDates.Contains(date);
            var dayType = ResolveDayStaffingType(date, isHoliday);
            var dailyCapacity = dayType switch
            {
                DayStaffingType.NonFridayHoliday => headcountPerNonFridayHolidayNight,
                DayStaffingType.FridayHoliday => headcountPerFridayHolidayNight,
                _ => headcountPerRegularNight
            };
            totalNightSlots += dailyCapacity;

            if (HolidayWeekendNightRules.IsHolidayWeekendNight(date, holidayDates, includeNightBeforeNonFridayHoliday))
            {
                holidayWeekendNightSlots += dailyCapacity;
            }
        }

        return (totalNightSlots, holidayWeekendNightSlots, headcountPerRegularNight, headcountPerFridayHolidayNight);
    }

    private static int SumRequiredHeadcount(IReadOnlyCollection<Shift> nightShifts, DayStaffingType dayType)
    {
        var sum = 0;
        foreach (var shift in nightShifts)
        {
            foreach (var requirement in shift.RequiredSpecialties ?? Enumerable.Empty<ShiftRequiredSpecialty>())
            {
                sum += ApprovedOnShiftCapacityValidator.GetEffectiveRequiredTotalCount(requirement, dayType);
            }
        }

        return sum;
    }
}
