using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Common.Utilities;

/// <summary>
/// ممنوعیت توالی بدون فاصله: عصر→شب (همان روز) و شب→صبح (روز بعد).
/// شب ۱۲ ساعته تا صبح روز بعد ادامه دارد؛ صبح همان روز = بیش از ۱۲ ساعت کار متوالی.
/// <see cref="HardRuleSet.AllowEveningAfterNightShift"/> فقط عصر روز بعد را کنترل می‌کند.
/// <see cref="HardRuleSet.AllowNightShiftAfterNightShift"/> فقط شب روز بعد (شب متوالی) را کنترل می‌کند.
/// صبح+شب همان روز مجاز است چون شیفت عصر بین آن‌ها فاصله زمانی ایجاد می‌کند.
/// </summary>
public static class AdjacentShiftRestRules
{
    public static int LabelOrder(ShiftLabel label) => label switch
    {
        ShiftLabel.Morning => 0,
        ShiftLabel.Evening => 1,
        ShiftLabel.Night => 2,
        _ => 99
    };

    /// <summary>
    /// محدودیت‌های وابسته به تنظیمات دپارتمان (نه سختِ فیزیکی):
    /// عصر یا شب در روز بعد از شب. درخواست تأییدشده می‌تواند این‌ها را دور بزند.
    /// </summary>
    public static bool IsSettingsControlledAfterNightPair(
        ShiftLabel earlierLabel,
        DateTime earlierDate,
        ShiftLabel laterLabel,
        DateTime laterDate)
    {
        if (earlierLabel != ShiftLabel.Night)
        {
            return false;
        }

        if (laterDate.Date != earlierDate.Date.AddDays(1))
        {
            return false;
        }

        return laterLabel is ShiftLabel.Evening or ShiftLabel.Night;
    }

    /// <summary>
    /// آیا دو انتساب متوالی از نظر زمانی (بدون نوبت میانی) ممنوع‌اند؟
    /// </summary>
    public static bool IsForbiddenBackToBack(
        ShiftLabel earlierLabel,
        DateTime earlierDate,
        ShiftLabel laterLabel,
        DateTime laterDate,
        bool allowEveningAfterNightShift = false,
        bool allowNightShiftAfterNightShift = false)
    {
        var d0 = earlierDate.Date;
        var d1 = laterDate.Date;

        // عصر روز D بلافاصله شب همان روز
        if (earlierLabel == ShiftLabel.Evening &&
            laterLabel == ShiftLabel.Night &&
            d0 == d1)
        {
            return true;
        }

        // شب روز D → شیفت‌های روز D+1
        if (earlierLabel == ShiftLabel.Night && d1 == d0.AddDays(1))
        {
            // صبح روز بعد همیشه ممنوع (استراحت شب→صبح)
            if (laterLabel == ShiftLabel.Morning)
            {
                return true;
            }

            if (laterLabel == ShiftLabel.Evening && !allowEveningAfterNightShift)
            {
                return true;
            }

            if (laterLabel == ShiftLabel.Night && !allowNightShiftAfterNightShift)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsForbiddenBackToBack(
        ShiftLabel earlierLabel,
        DateTime earlierDate,
        ShiftLabel laterLabel,
        DateTime laterDate,
        HardRuleSet rules) =>
        IsForbiddenBackToBack(
            earlierLabel,
            earlierDate,
            laterLabel,
            laterDate,
            rules.AllowEveningAfterNightShift,
            rules.AllowNightShiftAfterNightShift);

    public static bool HasForbiddenAdjacentPair(
        IEnumerable<SaShiftAssignment> assignments,
        bool allowEveningAfterNightShift = false,
        bool allowNightShiftAfterNightShift = false)
    {
        var ordered = OrderAssignments(assignments);
        for (var i = 1; i < ordered.Count; i++)
        {
            if (IsForbiddenBackToBack(
                    ordered[i - 1].ShiftLabel, ordered[i - 1].Date,
                    ordered[i].ShiftLabel, ordered[i].Date,
                    allowEveningAfterNightShift,
                    allowNightShiftAfterNightShift))
            {
                return true;
            }
        }

        return false;
    }

    public static bool HasForbiddenAdjacentPair(
        IEnumerable<SaShiftAssignment> assignments,
        HardRuleSet rules,
        UserConstraint? user = null) =>
        HasForbiddenAdjacentPair(
            assignments,
            user != null ? user.ResolveAllowEveningAfterNightShift(rules.AllowEveningAfterNightShift) : rules.AllowEveningAfterNightShift,
            user != null ? user.ResolveAllowNightShiftAfterNightShift(rules.AllowNightShiftAfterNightShift) : rules.AllowNightShiftAfterNightShift);

    /// <summary>
    /// اگر انتساب جدید (date, label) به لیست فعلی اضافه شود، توالی ممنوع ایجاد می‌شود؟
    /// </summary>
    public static bool WouldConflict(
        IEnumerable<SaShiftAssignment> existingAssignments,
        DateTime date,
        ShiftLabel label,
        int? ignoreShiftId = null,
        bool allowEveningAfterNightShift = false,
        bool allowNightShiftAfterNightShift = false)
    {
        var proposed = existingAssignments
            .Where(a => !(ignoreShiftId.HasValue &&
                          a.ShiftId == ignoreShiftId.Value &&
                          a.Date.Date == date.Date))
            .Select(a => (Date: a.Date.Date, ShiftLabel: a.ShiftLabel, ShiftId: a.ShiftId, IsNew: false))
            .Append((Date: date.Date, ShiftLabel: label, ShiftId: ignoreShiftId ?? -1, IsNew: true))
            .OrderBy(x => x.Date)
            .ThenBy(x => LabelOrder(x.ShiftLabel))
            .ToList();

        for (var i = 1; i < proposed.Count; i++)
        {
            // Only check pairs that involve the newly proposed assignment!
            // Pre-existing pairs (such as approved requests that legitimately bypass settings-controlled rules)
            // were already present and must not block other assignments on unrelated dates.
            if (!proposed[i - 1].IsNew && !proposed[i].IsNew)
            {
                continue;
            }

            if (IsForbiddenBackToBack(
                    proposed[i - 1].ShiftLabel, proposed[i - 1].Date,
                    proposed[i].ShiftLabel, proposed[i].Date,
                    allowEveningAfterNightShift,
                    allowNightShiftAfterNightShift))
            {
                return true;
            }
        }

        return false;
    }

    public static bool WouldConflict(
        IEnumerable<SaShiftAssignment> existingAssignments,
        DateTime date,
        ShiftLabel label,
        ShiftConstraints constraints,
        int? ignoreShiftId = null,
        bool ignoreSettingsControlledAfterNight = false,
        int? userId = null)
    {
        var targetUserId = userId ?? existingAssignments.FirstOrDefault()?.UserId;
        var userConstraint = targetUserId.HasValue && constraints != null
            ? constraints.UserConstraints.FirstOrDefault(u => u.UserId == targetUserId.Value)
            : null;

        var allowEvening = ignoreSettingsControlledAfterNight ||
            (userConstraint != null
                ? userConstraint.ResolveAllowEveningAfterNightShift(constraints.HardRules.AllowEveningAfterNightShift)
                : constraints.HardRules.AllowEveningAfterNightShift);

        var allowNight = ignoreSettingsControlledAfterNight ||
            (userConstraint != null
                ? userConstraint.ResolveAllowNightShiftAfterNightShift(constraints.HardRules.AllowNightShiftAfterNightShift)
                : constraints.HardRules.AllowNightShiftAfterNightShift);

        if (constraints != null &&
            userConstraint != null &&
            userConstraint.HadNightShiftOnPreviousDay &&
            date.Date == constraints.StartDate.Date &&
            IsForbiddenBackToBack(
                ShiftLabel.Night,
                constraints.StartDate.Date.AddDays(-1),
                label,
                date.Date,
                allowEvening,
                allowNight))
        {
            return true;
        }

        return WouldConflict(
            existingAssignments,
            date,
            label,
            ignoreShiftId,
            allowEvening,
            allowNight);
    }

    public static List<(SaShiftAssignment Earlier, SaShiftAssignment Later)> FindForbiddenPairs(
        IEnumerable<SaShiftAssignment> assignments,
        bool allowEveningAfterNightShift = false,
        bool allowNightShiftAfterNightShift = false)
    {
        var ordered = OrderAssignments(assignments);
        var pairs = new List<(SaShiftAssignment, SaShiftAssignment)>();
        for (var i = 1; i < ordered.Count; i++)
        {
            if (IsForbiddenBackToBack(
                    ordered[i - 1].ShiftLabel, ordered[i - 1].Date,
                    ordered[i].ShiftLabel, ordered[i].Date,
                    allowEveningAfterNightShift,
                    allowNightShiftAfterNightShift))
            {
                pairs.Add((ordered[i - 1], ordered[i]));
            }
        }

        return pairs;
    }

    public static List<(SaShiftAssignment Earlier, SaShiftAssignment Later)> FindForbiddenPairs(
        IEnumerable<SaShiftAssignment> assignments,
        HardRuleSet rules,
        UserConstraint? user = null,
        DateTime? rangeStartDate = null)
    {
        var effectiveAssignments = assignments;
        if (user != null && user.HadNightShiftOnPreviousDay && rangeStartDate.HasValue)
        {
            var prevNight = new SaShiftAssignment
            {
                UserId = user.UserId,
                ShiftId = 0,
                Date = rangeStartDate.Value.Date.AddDays(-1),
                ShiftLabel = ShiftLabel.Night
            };
            effectiveAssignments = assignments.Prepend(prevNight);
        }

        return FindForbiddenPairs(
            effectiveAssignments,
            user != null ? user.ResolveAllowEveningAfterNightShift(rules.AllowEveningAfterNightShift) : rules.AllowEveningAfterNightShift,
            user != null ? user.ResolveAllowNightShiftAfterNightShift(rules.AllowNightShiftAfterNightShift) : rules.AllowNightShiftAfterNightShift);
    }

    private static List<SaShiftAssignment> OrderAssignments(IEnumerable<SaShiftAssignment> assignments)
    {
        return assignments
            .OrderBy(a => a.Date.Date)
            .ThenBy(a => LabelOrder(a.ShiftLabel))
            .ThenBy(a => a.ShiftId)
            .ToList();
    }
}
