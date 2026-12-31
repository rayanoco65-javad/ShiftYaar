using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Domain.Enums.ShiftRequestModel
{
    public enum RequestType
    {
        /// <summary>تمام روز — فقط برای عدم‌حضور/مرخصی معتبر است؛ حضور کل‌روز مجاز نیست.</summary>
        FullDay = 0,
        /// <summary>شیفت مشخص در یک روز (تکی یا ترکیب مجاز صبح+عصر / صبح+شب)</summary>
        SpecificShift = 1,
        /// <summary>الگوی شیفت خاص در روزهای مشخصی از هفته (شرطی یا اجباری)</summary>
        WeeklyDayPattern = 2,
        /// <summary>محدودسازی سهمیه/شیفت شب به روزهای مشخصی از هفته</summary>
        NightAllowedWeekdays = 3,
        /// <summary>الگوی شیفت بر اساس روزهای زوج و فرد هفته (جمعه و شیفت شب مستثنی هستند)</summary>
        OddEvenWeekdayPattern = 4
    }

    public enum RequestAction
    {
        RequestToBeOnShift = 0,  //درخواست شیفت بودن
        RequestToBeOffShift = 1  //درخواست شیفت نبودن
    }

    public enum RequestStatus
    {
        Pending = 0,   //درحال بررسی
        Approved = 1,  //تأیید شده
        Rejected = 2  //رد شده
    }

    /// <summary>
    /// بیت‌مسک روزهای هفته (مطابق تقویم ایران از شنبه تا جمعه)
    /// </summary>
    [Flags]
    public enum WeekdayMask
    {
        None = 0,
        Saturday = 1,
        Sunday = 2,
        Monday = 4,
        Tuesday = 8,
        Wednesday = 16,
        Thursday = 32,
        Friday = 64
    }

    /// <summary>
    /// الگوی شیفت یا ترکیب مجاز روزانه برای قوانین هفتگی و زوج/فرد
    /// </summary>
    public enum ShiftRequestPattern
    {
        Morning = 0,         // M - صبح
        Evening = 1,         // E - عصر
        Night = 2,           // N - شب
        MorningEvening = 3,  // ME - لانگ صبح و عصر
        MorningNight = 4     // MN - لانگ صبح و شب
    }

    public static class ShiftRequestEnumHelpers
    {
        public static bool IsRecurringRuleType(RequestType? type) =>
            type is RequestType.WeeklyDayPattern
                or RequestType.NightAllowedWeekdays
                or RequestType.OddEvenWeekdayPattern;

        public static WeekdayMask ToWeekdayMask(DayOfWeek dayOfWeek) => dayOfWeek switch
        {
            DayOfWeek.Saturday => WeekdayMask.Saturday,
            DayOfWeek.Sunday => WeekdayMask.Sunday,
            DayOfWeek.Monday => WeekdayMask.Monday,
            DayOfWeek.Tuesday => WeekdayMask.Tuesday,
            DayOfWeek.Wednesday => WeekdayMask.Wednesday,
            DayOfWeek.Thursday => WeekdayMask.Thursday,
            DayOfWeek.Friday => WeekdayMask.Friday,
            _ => WeekdayMask.None
        };

        /// <summary>روزهای زوج هفته در ایران: شنبه، دوشنبه، چهارشنبه</summary>
        public static bool IsEvenPersianWeekday(DayOfWeek dayOfWeek) =>
            dayOfWeek is DayOfWeek.Saturday or DayOfWeek.Monday or DayOfWeek.Wednesday;

        /// <summary>روزهای فرد هفته در ایران: یکشنبه، سه‌شنبه، پنجشنبه</summary>
        public static bool IsOddPersianWeekday(DayOfWeek dayOfWeek) =>
            dayOfWeek is DayOfWeek.Sunday or DayOfWeek.Tuesday or DayOfWeek.Thursday;

        public static IReadOnlyList<ShiftLabel> GetPatternLabels(ShiftRequestPattern pattern) => pattern switch
        {
            ShiftRequestPattern.Morning => new[] { ShiftLabel.Morning },
            ShiftRequestPattern.Evening => new[] { ShiftLabel.Evening },
            ShiftRequestPattern.Night => new[] { ShiftLabel.Night },
            ShiftRequestPattern.MorningEvening => new[] { ShiftLabel.Morning, ShiftLabel.Evening },
            ShiftRequestPattern.MorningNight => new[] { ShiftLabel.Morning, ShiftLabel.Night },
            _ => Array.Empty<ShiftLabel>()
        };

        /// <summary>
        /// تبدیل مجموعه برچسب‌های شیفت یک روز به تک‌شیفت یا الگوی ترکیب مجاز روزانه.
        /// ترکیب‌های مجاز: صبح+عصر یا صبح+شب.
        /// </summary>
        public static bool TryResolvePatternFromLabels(
            IEnumerable<ShiftLabel>? labels,
            out ShiftLabel? singleLabel,
            out ShiftRequestPattern? targetPattern,
            out string? errorMessage)
        {
            singleLabel = null;
            targetPattern = null;
            errorMessage = null;

            var distinct = labels?
                .Where(l => Enum.IsDefined(typeof(ShiftLabel), l))
                .Distinct()
                .OrderBy(l => (int)l)
                .ToList() ?? new List<ShiftLabel>();

            if (distinct.Count == 0)
            {
                errorMessage = "برای درخواست در شیفت مشخص، انتخاب حداقل یک شیفت (صبح، عصر یا شب) الزامی است.";
                return false;
            }

            if (distinct.Count == 1)
            {
                singleLabel = distinct[0];
                return true;
            }

            if (distinct.Count == 2)
            {
                if (distinct.Contains(ShiftLabel.Morning) && distinct.Contains(ShiftLabel.Evening))
                {
                    targetPattern = ShiftRequestPattern.MorningEvening;
                    return true;
                }

                if (distinct.Contains(ShiftLabel.Morning) && distinct.Contains(ShiftLabel.Night))
                {
                    targetPattern = ShiftRequestPattern.MorningNight;
                    return true;
                }

                errorMessage =
                    "ترکیب شیفت عصر و شب در یک روز مجاز نیست. ترکیب‌های مجاز در یک روز: صبح+عصر یا صبح+شب.";
                return false;
            }

            errorMessage =
                "امکان انتخاب همزمان بیش از دو شیفت در یک روز وجود ندارد. ترکیب‌های مجاز در یک روز: صبح+عصر یا صبح+شب (برای مرخصی تمام‌روز از نوع «تمام روز» استفاده کنید).";
            return false;
        }

        /// <summary>
        /// استخراج لیست مؤثر برچسب‌های شیفت برای درخواست «شیفت مشخص» (اعم از تکی یا ترکیبی).
        /// </summary>
        public static IReadOnlyList<ShiftLabel> GetEffectiveShiftLabels(
            RequestType? requestType,
            ShiftLabel? shiftLabel,
            ShiftRequestPattern? targetPattern)
        {
            if (requestType.HasValue && requestType != RequestType.SpecificShift)
            {
                return Array.Empty<ShiftLabel>();
            }

            if (targetPattern.HasValue)
            {
                return GetPatternLabels(targetPattern.Value);
            }

            if (shiftLabel.HasValue && Enum.IsDefined(typeof(ShiftLabel), shiftLabel.Value))
            {
                return new[] { shiftLabel.Value };
            }

            return Array.Empty<ShiftLabel>();
        }

        public static bool HasEffectiveShiftLabel(
            RequestType? requestType,
            ShiftLabel? shiftLabel,
            ShiftRequestPattern? targetPattern,
            ShiftLabel expectedLabel)
        {
            var effective = GetEffectiveShiftLabels(requestType, shiftLabel, targetPattern);
            for (int i = 0; i < effective.Count; i++)
            {
                if (effective[i] == expectedLabel)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
