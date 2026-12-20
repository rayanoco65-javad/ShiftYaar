using ShiftYar.Domain.Entities.ShiftModel;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Common.Utilities;

/// <summary>
/// بررسی اینکه تأیید درخواست حضور (ON) از ظرفیت شیفت/تخصص در یک روز عبور نکند.
/// </summary>
public static class ApprovedOnShiftCapacityValidator
{
    public static int GetEffectiveRequiredTotalCount(ShiftRequiredSpecialty specialty, bool isHoliday) =>
        GetEffectiveRequiredTotalCount(specialty, isHoliday ? DayStaffingType.FridayHoliday : DayStaffingType.Regular);

    public static int GetEffectiveRequiredTotalCount(ShiftRequiredSpecialty specialty, DayStaffingType dayType) => dayType switch
    {
        DayStaffingType.NonFridayHoliday => specialty.NonFridayHolidayRequiredTottalCount ?? specialty.HolidayRequiredTottalCount ?? specialty.RequiredTottalCount ?? 0,
        DayStaffingType.FridayHoliday => specialty.HolidayRequiredTottalCount ?? specialty.RequiredTottalCount ?? 0,
        _ => specialty.RequiredTottalCount ?? 0
    };

    public static int ResolveCapacityForSpecialty(
        IEnumerable<Shift> shifts,
        ShiftLabel shiftLabel,
        int specialtyId,
        bool isHoliday) =>
        ResolveCapacityForSpecialty(shifts, shiftLabel, specialtyId, isHoliday ? DayStaffingType.FridayHoliday : DayStaffingType.Regular);

    public static int ResolveCapacityForSpecialty(
        IEnumerable<Shift> shifts,
        ShiftLabel shiftLabel,
        int specialtyId,
        DayStaffingType dayType)
    {
        int? capacity = null;
        foreach (var shift in shifts.Where(s => s.Label == shiftLabel))
        {
            var requirements = shift.RequiredSpecialties?
                .Where(rs => specialtyId == 0 ? (rs.SpecialtyId == null || rs.SpecialtyId == 0) : rs.SpecialtyId == specialtyId)
                .ToList();
            if (requirements == null || requirements.Count == 0)
            {
                continue;
            }

            var dayCapacity = requirements.Sum(r => GetEffectiveRequiredTotalCount(r, dayType));
            capacity = capacity.HasValue ? Math.Max(capacity.Value, dayCapacity) : dayCapacity;
        }

        return capacity ?? 0;
    }

    public static bool WouldExceedCapacity(int approvedOnCount, int capacity) =>
        capacity > 0 && approvedOnCount + 1 > capacity;

    public static string? BuildExceededCapacityMessage(
        int approvedOnCount,
        int capacity,
        ShiftLabel shiftLabel,
        DateTime requestDate,
        IEnumerable<string>? approvedUserDisplayNames = null)
    {
        if (!WouldExceedCapacity(approvedOnCount, capacity))
        {
            return null;
        }

        var shiftName = GetShiftLabelDisplayName(shiftLabel);
        var persianDate = DateConverter.ConvertToPersianDate(requestDate);
        var names = approvedUserDisplayNames?
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct()
            .ToList();
        var namesPart = names is { Count: > 0 }
            ? $" ({string.Join("، ", names)})"
            : string.Empty;

        return
            $"ظرفیت شیفت {shiftName} در تاریخ {persianDate} تکمیل شده است. " +
            $"در حال حاضر {approvedOnCount} درخواست حضور تأییدشده{namesPart} وجود دارد و ظرفیت این شیفت {capacity} نفر است. " +
            "امکان تأیید درخواست حضور بیش از ظرفیت وجود ندارد.";
    }

    public static string GetShiftLabelDisplayName(ShiftLabel shiftLabel) =>
        shiftLabel switch
        {
            ShiftLabel.Morning => "صبح",
            ShiftLabel.Evening => "عصر",
            ShiftLabel.Night => "شب",
            _ => shiftLabel.ToString()
        };
}
