using ShiftYar.Domain.Entities.ShiftModel;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Common.Utilities;

public static class DepartmentDayShiftQuotaCapacityCalculator
{
    public static (int TotalShiftSlots, int HolidayShiftSlots, int HeadcountPerRegularDay, int HeadcountPerHolidayDay)
        Calculate(
            ShiftLabel shiftLabel,
            IEnumerable<Shift> departmentShifts,
            IReadOnlyCollection<DateTime> monthDates,
            ISet<DateTime> holidayDates)
    {
        var labelShifts = (departmentShifts ?? Enumerable.Empty<Shift>())
            .Where(s => s.Label == shiftLabel)
            .ToList();

        var headcountPerRegularDay = SumRequiredHeadcount(labelShifts, DayStaffingType.Regular);
        var headcountPerFridayHolidayDay = SumRequiredHeadcount(labelShifts, DayStaffingType.FridayHoliday);
        var headcountPerNonFridayHolidayDay = SumRequiredHeadcount(labelShifts, DayStaffingType.NonFridayHoliday);

        if (headcountPerRegularDay <= 0 && headcountPerFridayHolidayDay <= 0 && headcountPerNonFridayHolidayDay <= 0)
        {
            headcountPerRegularDay = 1;
            headcountPerFridayHolidayDay = 1;
            headcountPerNonFridayHolidayDay = 1;
        }
        else
        {
            if (headcountPerFridayHolidayDay <= 0)
            {
                headcountPerFridayHolidayDay = headcountPerRegularDay;
            }
            if (headcountPerNonFridayHolidayDay <= 0)
            {
                headcountPerNonFridayHolidayDay = headcountPerFridayHolidayDay;
            }
        }

        var distinctDays = monthDates.Select(d => d.Date).Distinct().OrderBy(d => d).ToList();
        var totalShiftSlots = 0;
        var holidayShiftSlots = 0;

        foreach (var date in distinctDays)
        {
            var isHoliday = holidayDates.Contains(date);
            var dayType = ResolveDayStaffingType(date, isHoliday);
            var dailyCapacity = dayType switch
            {
                DayStaffingType.NonFridayHoliday => headcountPerNonFridayHolidayDay,
                DayStaffingType.FridayHoliday => headcountPerFridayHolidayDay,
                _ => headcountPerRegularDay
            };
            totalShiftSlots += dailyCapacity;
            if (isHoliday)
            {
                holidayShiftSlots += dailyCapacity;
            }
        }

        return (totalShiftSlots, holidayShiftSlots, headcountPerRegularDay, headcountPerFridayHolidayDay);
    }

    private static int SumRequiredHeadcount(IReadOnlyCollection<Shift> labelShifts, DayStaffingType dayType)
    {
        var sum = 0;
        foreach (var shift in labelShifts)
        {
            foreach (var requirement in shift.RequiredSpecialties ?? Enumerable.Empty<ShiftRequiredSpecialty>())
            {
                sum += ApprovedOnShiftCapacityValidator.GetEffectiveRequiredTotalCount(requirement, dayType);
            }
        }

        return sum;
    }
}
