using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Common.Utilities;

/// <summary>
/// قوانین درخواست‌های هفتگی/دوره‌ای پرسنل:
/// ۱) الگوی شیفت خاص در روزهای مشخص هفته (شرطی یا اجباری)
/// ۲) محدودسازی سهمیه/شیفت شب به روزهای مشخص هفته
/// ۳) الگوی شیفت در روزهای زوج/فرد هفته (جمعه و شب مستثنی هستند)
/// </summary>
public static class UserWeeklyPatternRules
{
    public static IReadOnlyList<ShiftLabel> GetPatternLabels(ShiftRequestPattern pattern) => pattern switch
    {
        ShiftRequestPattern.Morning => new[] { ShiftLabel.Morning },
        ShiftRequestPattern.Evening => new[] { ShiftLabel.Evening },
        ShiftRequestPattern.Night => new[] { ShiftLabel.Night },
        ShiftRequestPattern.MorningEvening => new[] { ShiftLabel.Morning, ShiftLabel.Evening },
        ShiftRequestPattern.MorningNight => new[] { ShiftLabel.Morning, ShiftLabel.Night },
        _ => Array.Empty<ShiftLabel>()
    };

    public static bool PatternIncludesDayShift(ShiftRequestPattern pattern) =>
        pattern != ShiftRequestPattern.Night;

    public static bool PatternIncludesCoupledPair(ShiftRequestPattern pattern) =>
        pattern is ShiftRequestPattern.MorningEvening or ShiftRequestPattern.MorningNight;

    public static bool IsNightAllowedOnWeekday(UserConstraint user, DateTime date)
    {
        if (user.NightAllowedWeekdaysRules == null || user.NightAllowedWeekdaysRules.Count == 0)
        {
            return true;
        }

        var d = date.Date;
        var mask = ShiftRequestEnumHelpers.ToWeekdayMask(d.DayOfWeek);
        foreach (var rule in user.NightAllowedWeekdaysRules)
        {
            if (d >= rule.StartDate.Date && d <= rule.EndDate.Date && (rule.AllowedWeekdaysMask & mask) == 0)
            {
                return false;
            }
        }

        return true;
    }

    public static WeeklyDayPatternRule? GetMatchingWeeklyDayPattern(UserConstraint user, DateTime date)
    {
        if (user.WeeklyDayPatternRules == null || user.WeeklyDayPatternRules.Count == 0)
        {
            return null;
        }

        var d = date.Date;
        var mask = ShiftRequestEnumHelpers.ToWeekdayMask(d.DayOfWeek);
        return user.WeeklyDayPatternRules.FirstOrDefault(r =>
            d >= r.StartDate.Date &&
            d <= r.EndDate.Date &&
            (r.WeekdaysMask & mask) != 0);
    }

    public static OddEvenWeekdayPatternRule? GetMatchingOddEvenRule(UserConstraint user, DateTime date)
    {
        if (user.OddEvenWeekdayPatternRules == null || user.OddEvenWeekdayPatternRules.Count == 0)
        {
            return null;
        }

        var d = date.Date;
        if (d.DayOfWeek == DayOfWeek.Friday)
        {
            return null;
        }

        return user.OddEvenWeekdayPatternRules.FirstOrDefault(r =>
            d >= r.StartDate.Date && d <= r.EndDate.Date);
    }

    public static ShiftRequestPattern? GetOddEvenPatternForDate(UserConstraint user, DateTime date)
    {
        var rule = GetMatchingOddEvenRule(user, date);
        if (rule == null)
        {
            return null;
        }

        if (ShiftRequestEnumHelpers.IsEvenPersianWeekday(date.DayOfWeek))
        {
            return rule.EvenDayPattern;
        }

        if (ShiftRequestEnumHelpers.IsOddPersianWeekday(date.DayOfWeek))
        {
            return rule.OddDayPattern;
        }

        return null;
    }

    /// <summary>
    /// آیا کاربر بر اساس قوانین هفتگی/زوج-فرد مجاز به گرفتن این برچسب در این تاریخ است؟
    /// توجه: درخواست ON تکیِ تأییدشده قبلاً در فراخوان‌کننده بررسی و اولویت داده شده است.
    /// </summary>
    public static bool MayTakeLabelOnDate(UserConstraint user, ShiftLabel label, DateTime date)
    {
        var d = date.Date;

        // ۲) محدودیت روزهای مجاز شب
        if (label == ShiftLabel.Night && !IsNightAllowedOnWeekday(user, d))
        {
            return false;
        }

        // ۱) الگوی شیفت در روزهای خاص هفته
        var weeklyRule = GetMatchingWeeklyDayPattern(user, d);
        if (weeklyRule != null)
        {
            var allowed = GetPatternLabels(weeklyRule.TargetPattern);
            if (!allowed.Contains(label))
            {
                return false;
            }

            // اگر الگو ترکیبی (ME یا MN) باشد و یکی از پاهای ترکیب در این تاریخ OFF باشد،
            // پای دیگر هم به‌صورت روتین مجاز نیست (مگر اینکه ON صریح داشته باشد که قبلاً عبور کرده).
            if (PatternIncludesCoupledPair(weeklyRule.TargetPattern))
            {
                foreach (var partner in allowed)
                {
                    if (partner == label)
                    {
                        continue;
                    }

                    if (user.UnavailableDates.Any(ud => ud.Date == d) ||
                        user.UnavailableShiftSlots.Any(s => s.Date.Date == d && s.ShiftLabel == partner))
                    {
                        return false;
                    }
                }
            }
        }

        // ۳) الگوی زوج و فرد هفته (شیفت شب و جمعه مستثنی هستند)
        var oddEvenPattern = GetOddEvenPatternForDate(user, d);
        if (oddEvenPattern.HasValue && label != ShiftLabel.Night)
        {
            var allowedDayLabels = GetPatternLabels(oddEvenPattern.Value)
                .Where(l => l != ShiftLabel.Night)
                .ToList();

            if (!allowedDayLabels.Contains(label))
            {
                return false;
            }

            // اگر الگوی زوج/فرد به‌صورت ترکیبی ME باشد و پای دیگر OFF باشد
            if (oddEvenPattern.Value == ShiftRequestPattern.MorningEvening)
            {
                var partner = label == ShiftLabel.Morning ? ShiftLabel.Evening : ShiftLabel.Morning;
                if (user.UnavailableDates.Any(ud => ud.Date == d) ||
                    user.UnavailableShiftSlots.Any(s => s.Date.Date == d && s.ShiftLabel == partner))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// تعیین شیفت‌های هم‌روز مقید بر اساس قوانین هفتگی/زوج-فرد برای یک تاریخ مشخص.
    /// </summary>
    public static HashSet<ShiftLabel> GetRequiredCoupledLabelsOnDate(
        UserConstraint user,
        IEnumerable<ShiftLabel> currentLabelsOnDate,
        DateTime date,
        int maxShiftsPerDay)
    {
        var required = new HashSet<ShiftLabel>();
        var current = currentLabelsOnDate.Distinct().ToList();
        if (current.Count == 0)
        {
            return required;
        }

        var d = date.Date;

        // الف) قانون ۱: الگوی ترکیبی ME یا MN در روزهای خاص هفته
        var weeklyRule = GetMatchingWeeklyDayPattern(user, d);
        if (weeklyRule != null && PatternIncludesCoupledPair(weeklyRule.TargetPattern))
        {
            var patternLabels = GetPatternLabels(weeklyRule.TargetPattern);
            if (current.Any(l => patternLabels.Contains(l)))
            {
                foreach (var target in patternLabels)
                {
                    if (!current.Contains(target))
                    {
                        required.Add(target);
                    }
                }
            }
        }

        // ب) قانون ۳: الگوی زوج/فرد هفته + درخواست ON تکی متعارض (مثلاً زوج=E و ON برای M در چهارشنبه -> ME مگر OFF عصر)
        var oddEvenPattern = GetOddEvenPatternForDate(user, d);
        if (oddEvenPattern.HasValue)
        {
            if (oddEvenPattern.Value == ShiftRequestPattern.MorningEvening)
            {
                if (current.Contains(ShiftLabel.Morning) && !current.Contains(ShiftLabel.Evening))
                {
                    required.Add(ShiftLabel.Evening);
                }
                else if (current.Contains(ShiftLabel.Evening) && !current.Contains(ShiftLabel.Morning))
                {
                    required.Add(ShiftLabel.Morning);
                }
            }
            else if (oddEvenPattern.Value == ShiftRequestPattern.Evening &&
                     current.Contains(ShiftLabel.Morning) &&
                     !current.Contains(ShiftLabel.Evening) &&
                     !current.Contains(ShiftLabel.Night) &&
                     maxShiftsPerDay >= 2 &&
                     ShiftEligibilityResolver.SupportsMorningEveningCombo(user, maxShiftsPerDay) &&
                     !user.UnavailableDates.Any(ud => ud.Date == d) &&
                     !user.UnavailableShiftSlots.Any(s => s.Date.Date == d && s.ShiftLabel == ShiftLabel.Evening))
            {
                required.Add(ShiftLabel.Evening);
            }
            else if (oddEvenPattern.Value == ShiftRequestPattern.Morning &&
                     current.Contains(ShiftLabel.Evening) &&
                     !current.Contains(ShiftLabel.Morning) &&
                     !current.Contains(ShiftLabel.Night) &&
                     maxShiftsPerDay >= 2 &&
                     ShiftEligibilityResolver.SupportsMorningEveningCombo(user, maxShiftsPerDay) &&
                     !user.UnavailableDates.Any(ud => ud.Date == d) &&
                     !user.UnavailableShiftSlots.Any(s => s.Date.Date == d && s.ShiftLabel == ShiftLabel.Morning))
            {
                required.Add(ShiftLabel.Morning);
            }
        }

        return required;
    }

    public static bool AllowsCoupledSameDayPairOnDate(
        UserConstraint user,
        ShiftLabel label1,
        ShiftLabel label2,
        DateTime date)
    {
        var d = date.Date;
        var hasMorning = label1 == ShiftLabel.Morning || label2 == ShiftLabel.Morning;
        var hasEvening = label1 == ShiftLabel.Evening || label2 == ShiftLabel.Evening;
        var hasNight = label1 == ShiftLabel.Night || label2 == ShiftLabel.Night;

        var weeklyRule = GetMatchingWeeklyDayPattern(user, d);
        if (weeklyRule != null)
        {
            if (weeklyRule.TargetPattern == ShiftRequestPattern.MorningEvening && hasMorning && hasEvening)
            {
                return true;
            }

            if (weeklyRule.TargetPattern == ShiftRequestPattern.MorningNight && hasMorning && hasNight)
            {
                return true;
            }
        }

        var oddEvenPattern = GetOddEvenPatternForDate(user, d);
        if (oddEvenPattern == ShiftRequestPattern.MorningEvening && hasMorning && hasEvening)
        {
            return true;
        }

        if (oddEvenPattern == ShiftRequestPattern.MorningNight && hasMorning && hasNight)
        {
            return true;
        }

        return false;
    }

    public static bool HasDateCoupledRule(UserConstraint user, DateTime date)
    {
        var weekly = GetMatchingWeeklyDayPattern(user, date);
        if (weekly != null && PatternIncludesCoupledPair(weekly.TargetPattern))
        {
            return true;
        }

        var oddEven = GetOddEvenPatternForDate(user, date);
        return oddEven is ShiftRequestPattern.MorningEvening or ShiftRequestPattern.MorningNight;
    }

    public static bool HasAnyDatePatternRules(UserConstraint user) =>
        (user.WeeklyDayPatternRules?.Count > 0) ||
        (user.NightAllowedWeekdaysRules?.Count > 0) ||
        (user.OddEvenWeekdayPatternRules?.Count > 0);

    public static bool IsDateCoupledAssignment(
        UserConstraint user,
        IReadOnlyCollection<ShiftLabel> dayLabels,
        ShiftLabel targetLabel,
        DateTime date,
        int maxShiftsPerDay)
    {
        if (dayLabels.Count < 2)
        {
            return false;
        }

        var d = date.Date;
        if (user.UnavailableDates.Any(ud => ud.Date == d))
        {
            return false;
        }

        var weeklyRule = GetMatchingWeeklyDayPattern(user, d);
        if (weeklyRule != null && PatternIncludesCoupledPair(weeklyRule.TargetPattern))
        {
            var pair = GetPatternLabels(weeklyRule.TargetPattern);
            if (pair.Contains(targetLabel) && pair.All(l => dayLabels.Contains(l) &&
                !user.UnavailableShiftSlots.Any(s => s.Date.Date == d && s.ShiftLabel == l)))
            {
                return true;
            }
        }

        var oddEven = GetOddEvenPatternForDate(user, d);
        if (oddEven.HasValue && maxShiftsPerDay >= 2)
        {
            if (oddEven.Value == ShiftRequestPattern.MorningEvening &&
                (targetLabel == ShiftLabel.Morning || targetLabel == ShiftLabel.Evening) &&
                dayLabels.Contains(ShiftLabel.Morning) &&
                dayLabels.Contains(ShiftLabel.Evening))
            {
                return true;
            }

            if ((oddEven.Value == ShiftRequestPattern.Evening || oddEven.Value == ShiftRequestPattern.Morning) &&
                (targetLabel == ShiftLabel.Morning || targetLabel == ShiftLabel.Evening) &&
                dayLabels.Contains(ShiftLabel.Morning) &&
                dayLabels.Contains(ShiftLabel.Evening) &&
                ShiftEligibilityResolver.SupportsMorningEveningCombo(user, maxShiftsPerDay) &&
                !user.UnavailableShiftSlots.Any(s => s.Date.Date == d &&
                    (s.ShiftLabel == ShiftLabel.Morning || s.ShiftLabel == ShiftLabel.Evening)))
            {
                return true;
            }
        }

        return false;
    }
}
