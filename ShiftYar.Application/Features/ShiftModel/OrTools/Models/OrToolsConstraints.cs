using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using static ShiftYar.Domain.Enums.DepartmentModel.DepartmentEnums;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Features.ShiftModel.OrTools.Models
{
    /// <summary>
    /// محدودیت‌های شیفت‌بندی برای OR-Tools CP-SAT
    /// </summary>
    public class OrToolsConstraints // مدل محدودیت‌ها برای OR-Tools
    {
        public int DepartmentId { get; set; } // شناسه دپارتمان هدف
        public DepartmentStaffingMode StaffingMode { get; set; } = DepartmentStaffingMode.LevelBased;
        public DateTime StartDate { get; set; } // تاریخ شروع بازه
        public DateTime EndDate { get; set; } // تاریخ پایان بازه
        public List<OrToolsUserConstraint> UserConstraints { get; set; } = new List<OrToolsUserConstraint>(); // محدودیت‌های کاربران
        public List<OrToolsShiftRequirement> ShiftRequirements { get; set; } = new List<OrToolsShiftRequirement>(); // نیازمندی‌های شیفت‌ها
        public OrToolsGlobalConstraints GlobalConstraints { get; set; } = new OrToolsGlobalConstraints(); // قیود سراسری
        public OrToolsHardRules HardRules { get; set; } = OrToolsHardRules.CreateDefault(); // قوانین قطعی
        public OrToolsSoftWeights SoftWeights { get; set; } = OrToolsSoftWeights.CreateDefault(); // وزن قیود نرم
        public HashSet<DateTime> HolidayDates { get; set; } = new HashSet<DateTime>();

        // متغیرهای کمکی برای OR-Tools
        public Dictionary<string, int> UserIndexMap { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> ShiftIndexMap { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> DateIndexMap { get; set; } = new Dictionary<string, int>();
        public Dictionary<string, int> SpecialtyIndexMap { get; set; } = new Dictionary<string, int>();

        public int NumUsers => UserConstraints.Count; // تعداد کاربران
        public int NumShifts => ShiftRequirements.Count; // تعداد شیفت‌ها
        public int NumDays => (EndDate - StartDate).Days + 1; // تعداد روزهای بازه
        public int NumSpecialties => UserConstraints.Select(u => u.SpecialtyId).Distinct().Count(); // تعداد تخصص‌ها

        public bool IsHoliday(DateTime date) => HolidayDates.Contains(date.Date);
        public bool IsHolidayDayIndex(int dateIndex) => IsHoliday(StartDate.Date.AddDays(dateIndex));

        /// <summary>
        /// آیا شب‌های قبل از تعطیل غیرجمعه هم جزو شب‌های تعطیل/آخرهفته محسوب شوند؟ (پیش‌فرض: true)
        /// </summary>
        public bool IncludeNightBeforeNonFridayHoliday { get; set; } = true;
        public bool EnableOvertimeDistributionBySeniority { get; set; }
        public int OvertimePreferenceType { get; set; } = 2;
        public double OvertimeSeniorityDistributionSlope { get; set; } = 1.0;

        /// <summary>
        /// شب آخر هفته/تعطیل: خود روز تعطیل، یا (مطابق تنظیم دپارتمان) شب روز قبل از تعطیل.
        /// </summary>
        public bool IsHolidayWeekendNight(DateTime date) =>
            Application.Common.Utilities.HolidayWeekendNightRules.IsHolidayWeekendNight(date, IsHoliday, IncludeNightBeforeNonFridayHoliday);

        public bool IsHolidayWeekendNightDayIndex(int dateIndex) =>
            IsHolidayWeekendNight(StartDate.Date.AddDays(dateIndex));
    }

    /// <summary>
    /// محدودیت‌های کاربر برای OR-Tools
    /// </summary>
    public class OrToolsUserConstraint // محدودیت‌های هر کاربر
    {
        public int UserId { get; set; } // شناسه کاربر
        public int UserIndex { get; set; } // ایندکس در آرایه OR-Tools
        public string UserName { get; set; } = string.Empty; // نام کاربر
        public bool IsActive { get; set; } = true;
        public UserGender Gender { get; set; } // جنسیت
        public int GenderIndex { get; set; } // 0: Male, 1: Female
        public int SpecialtyId { get; set; } // شناسه تخصص
        public int SpecialtyIndex { get; set; } // ایندکس تخصص
        public string SpecialtyName { get; set; } = string.Empty; // نام تخصص

        // محدودیت‌های سخت
        public List<int> UnavailableDateIndices { get; set; } = new List<int>(); // اندیس روزهای عدم حضور
        public List<(int DateIndex, ShiftLabel Label)> UnavailableShiftSlots { get; set; } = new();
        public List<(int DateIndex, ShiftLabel Label)> RequiredShiftSlots { get; set; } = new();
        public List<WeeklyDayPatternRule> WeeklyDayPatternRules { get; set; } = new();
        public List<NightAllowedWeekdaysRule> NightAllowedWeekdaysRules { get; set; } = new();
        public List<OddEvenWeekdayPatternRule> OddEvenWeekdayPatternRules { get; set; } = new();
        public List<ShiftLabel> PreferredShifts { get; set; } = new List<ShiftLabel>(); // شیفت‌های ترجیحی
        public List<ShiftLabel> UnwantedShifts { get; set; } = new List<ShiftLabel>(); // شیفت‌های ناخواسته
        public int MaxConsecutiveShifts { get; set; } = 3; // سقف شیفت متوالی
        public int MinRestDaysBetweenShifts { get; set; } = 1; // حداقل روز استراحت
        public int MaxShiftsPerWeek { get; set; } = 5; // سقف شیفت هفتگی
        public int MaxNightShiftsPerMonth { get; set; } = 8; // سقف شیفت شب ماهانه
        public int? ExactNightShiftCount { get; set; }
        public int? ExactHolidayWeekendNightShiftCount { get; set; }
        public int? ExactMorningShiftCount { get; set; }
        public int? ExactHolidayMorningShiftCount { get; set; }
        public int? ExactEveningShiftCount { get; set; }
        public int? ExactHolidayEveningShiftCount { get; set; }
        public int? ExactHolidayShiftCount { get; set; }
        public bool? AllowEveningAfterNightShift { get; set; }
        public bool? AllowNightShiftAfterNightShift { get; set; }
        public bool HadNightShiftOnPreviousDay { get; set; }
        public int MinDaysBetweenNightShifts { get; set; } = 1;
        public bool CanBeShiftManager { get; set; } // توانایی مدیر شیفت بودن
        /// <summary>null = مسئول نیست؛ 1 = سطح ۱؛ 2 = سطح ۲</summary>
        public byte? ShiftManagerLevel { get; set; }
        public ShiftTypes ShiftType { get; set; } // نوع شیفت
        public ShiftSubTypes ShiftSubType { get; set; } // زیرنوع شیفت
        public TwoShiftRotationPattern? TwoShiftRotationPattern { get; set; } // الگوی چرخش دوشیفته
        public UserShiftPermission? AllowedShiftPermissions { get; set; }
        public bool IsWeeklyAlternatingActive { get; set; }
        public ShiftLabel? FirstWeekShiftLabel { get; set; }
        public bool MorningRequiresEvening { get; set; }
        public bool MorningRequiresNight { get; set; }
        public bool EveningRequiresMorning { get; set; }
        public bool NightRequiresMorning { get; set; }
        public double? ProductivityRequiredHours { get; set; } // سقف ساعات موظفی بهره‌وری
        public bool IncludedInProductivityPlan { get; set; } = true;
        public HashSet<int> ResponsibilityIds { get; set; } = new HashSet<int>();
        public int ExperienceYears { get; set; }
        public bool OvertimeConsent { get; set; }
        public double MaxMonthlyOvertimeHours { get; set; } = 80;
        public double MaxConsecutiveWorkHours { get; set; } = 12;

        // متغیرهای OR-Tools
        public Dictionary<string, int> AssignmentVariables { get; set; } = new Dictionary<string, int>(); // نقشه متغیرهای انتساب
        public Dictionary<string, int> OnCallVariables { get; set; } = new Dictionary<string, int>(); // نقشه متغیرهای آماده‌باش
    }

    /// <summary>
    /// نیازمندی‌های شیفت برای OR-Tools
    /// </summary>
    public class OrToolsShiftRequirement // نیازمندی‌های هر شیفت
    {
        public int ShiftId { get; set; } // شناسه شیفت
        public int ShiftIndex { get; set; } // ایندکس شیفت
        public ShiftLabel ShiftLabel { get; set; } // نوع شیفت (صبح/عصر/شب)
        public int DepartmentId { get; set; } // دپارتمان مالک شیفت
        public TimeSpan StartTime { get; set; } // ساعت شروع
        public TimeSpan EndTime { get; set; } // ساعت پایان
        public int DurationMinutes { get; set; } // مدت شیفت به دقیقه
        public int ManagerRequiredCount { get; set; }
        public int ManagerMinLevel1Count { get; set; }
        public int? HolidayManagerRequiredCount { get; set; }
        public int? HolidayManagerMinLevel1Count { get; set; }
        public int? NonFridayHolidayManagerRequiredCount { get; set; }
        public int? NonFridayHolidayManagerMinLevel1Count { get; set; }

        public (int RequiredTotal, int MinLevel1) GetManagerRequirementForDate(DateTime date, bool isHoliday)
        {
            var dayType = ResolveDayStaffingType(date, isHoliday);
            int required = dayType switch
            {
                DayStaffingType.NonFridayHoliday => NonFridayHolidayManagerRequiredCount ?? HolidayManagerRequiredCount ?? ManagerRequiredCount,
                DayStaffingType.FridayHoliday => HolidayManagerRequiredCount ?? ManagerRequiredCount,
                _ => ManagerRequiredCount
            };
            int minL1 = dayType switch
            {
                DayStaffingType.NonFridayHoliday => NonFridayHolidayManagerMinLevel1Count ?? HolidayManagerMinLevel1Count ?? ManagerMinLevel1Count,
                DayStaffingType.FridayHoliday => HolidayManagerMinLevel1Count ?? ManagerMinLevel1Count,
                _ => ManagerMinLevel1Count
            };
            required = Math.Max(0, required);
            minL1 = Math.Clamp(Math.Max(0, minL1), 0, required);
            return (required, minL1);
        }
        public List<OrToolsSpecialtyRequirement> SpecialtyRequirements { get; set; } = new List<OrToolsSpecialtyRequirement>(); // نیازمندی‌های تخصصی
        public List<ResponsibilityRequirement> ResponsibilityRequirements { get; set; } = new List<ResponsibilityRequirement>();

        // متغیرهای OR-Tools
        public Dictionary<string, int> AssignmentVariables { get; set; } = new Dictionary<string, int>(); // متغیرهای انتساب شیفت
        public Dictionary<string, int> OnCallVariables { get; set; } = new Dictionary<string, int>(); // متغیرهای آماده‌باش شیفت
    }

    /// <summary>
    /// نیازمندی تخصص در شیفت برای OR-Tools
    /// </summary>
    public class OrToolsSpecialtyRequirement // نیازمندی یک تخصص در شیفت
    {
        public int SpecialtyId { get; set; } // شناسه تخصص
        public int SpecialtyIndex { get; set; } // ایندکس تخصص
        public string SpecialtyName { get; set; } = string.Empty; // نام تخصص
        public int RequiredMaleCount { get; set; } // تعداد موردنیاز مرد (غیرتعطیل)
        public int RequiredFemaleCount { get; set; } // تعداد موردنیاز زن (غیرتعطیل)
        public int RequiredTotalCount { get; set; } // تعداد کل موردنیاز (غیرتعطیل)
        public int OnCallMaleCount { get; set; } // تعداد آماده‌باش مرد
        public int OnCallFemaleCount { get; set; } // تعداد آماده‌باش زن
        public int OnCallTotalCount { get; set; } // تعداد آماده‌باش کل

        public int? HolidayRequiredMaleCount { get; set; }
        public int? HolidayRequiredFemaleCount { get; set; }
        public int? HolidayRequiredTotalCount { get; set; }
        public int? HolidayOnCallMaleCount { get; set; }
        public int? HolidayOnCallFemaleCount { get; set; }
        public int? HolidayOnCallTotalCount { get; set; }

        public int? NonFridayHolidayRequiredMaleCount { get; set; }
        public int? NonFridayHolidayRequiredFemaleCount { get; set; }
        public int? NonFridayHolidayRequiredTotalCount { get; set; }
        public int? NonFridayHolidayOnCallMaleCount { get; set; }
        public int? NonFridayHolidayOnCallFemaleCount { get; set; }
        public int? NonFridayHolidayOnCallTotalCount { get; set; }

        public Dictionary<DateTime, (int RequiredMaleCount, int RequiredFemaleCount, int RequiredTotalCount,
                int OnCallMaleCount, int OnCallFemaleCount, int OnCallTotalCount)> DateOverrides { get; set; } = new();

        public (int RequiredMaleCount, int RequiredFemaleCount, int RequiredTotalCount,
                int OnCallMaleCount, int OnCallFemaleCount, int OnCallTotalCount) ForDate(DateTime date, bool isHoliday)
        {
            if (DateOverrides.TryGetValue(date.Date, out var ov))
            {
                return ov;
            }
            return ForDay(ResolveDayStaffingType(date, isHoliday));
        }

        public (int RequiredMaleCount, int RequiredFemaleCount, int RequiredTotalCount,
                int OnCallMaleCount, int OnCallFemaleCount, int OnCallTotalCount) ForDay(bool isHoliday) =>
            ForDay(isHoliday ? DayStaffingType.FridayHoliday : DayStaffingType.Regular);

        public (int RequiredMaleCount, int RequiredFemaleCount, int RequiredTotalCount,
                int OnCallMaleCount, int OnCallFemaleCount, int OnCallTotalCount) ForDay(DayStaffingType dayType) => dayType switch
        {
            DayStaffingType.NonFridayHoliday => (
                NonFridayHolidayRequiredMaleCount ?? HolidayRequiredMaleCount ?? RequiredMaleCount,
                NonFridayHolidayRequiredFemaleCount ?? HolidayRequiredFemaleCount ?? RequiredFemaleCount,
                NonFridayHolidayRequiredTotalCount ?? HolidayRequiredTotalCount ?? RequiredTotalCount,
                NonFridayHolidayOnCallMaleCount ?? HolidayOnCallMaleCount ?? OnCallMaleCount,
                NonFridayHolidayOnCallFemaleCount ?? HolidayOnCallFemaleCount ?? OnCallFemaleCount,
                NonFridayHolidayOnCallTotalCount ?? HolidayOnCallTotalCount ?? OnCallTotalCount),
            DayStaffingType.FridayHoliday => (
                HolidayRequiredMaleCount ?? RequiredMaleCount,
                HolidayRequiredFemaleCount ?? RequiredFemaleCount,
                HolidayRequiredTotalCount ?? RequiredTotalCount,
                HolidayOnCallMaleCount ?? OnCallMaleCount,
                HolidayOnCallFemaleCount ?? OnCallFemaleCount,
                HolidayOnCallTotalCount ?? OnCallTotalCount),
            _ => (RequiredMaleCount, RequiredFemaleCount, RequiredTotalCount,
                OnCallMaleCount, OnCallFemaleCount, OnCallTotalCount)
        };
    }

    /// <summary>
    /// محدودیت‌های سراسری برای OR-Tools
    /// </summary>
    public class OrToolsGlobalConstraints // قیود سراسری مسأله
    {
        public bool AllowConsecutiveNightShifts { get; set; } = false; // اجازه شب‌های متوالی
        public int MaxConsecutiveNightShifts { get; set; } = 2; // سقف شب‌های متوالی
        public bool RequireGenderBalance { get; set; } = true; // الزام تعادل جنسیتی
        public double MinGenderBalanceRatio { get; set; } = 0.3; // حداقل نسبت هر جنسیت
        public bool PreferSpecialtyMatch { get; set; } = true; // ترجیح تطابق تخصص
        public int MaxShiftsPerDay { get; set; } = 2; // حداکثر شیفت روزانه (صبح+عصر مجاز)
        public bool AllowWeekendShifts { get; set; } = true; // مجاز بودن آخر هفته
        public bool RequireShiftManager { get; set; } = true; // نیاز به مدیر شیفت
    }

    /// <summary>
    /// قوانین سخت برای OR-Tools
    /// </summary>
    public class OrToolsHardRules // قوانین قطعی
    {
        public bool ForbidDuplicateDailyAssignments { get; set; } = true; // ممنوعیت تکرار همان نوع شیفت در روز
        public bool EnforceMaxShiftsPerDay { get; set; } = true; // اعمال سقف روزانه (پیش‌فرض ۲)
        public bool EnforceMinRestDays { get; set; } = true; // اعمال استراحت
        public bool EnforceMaxConsecutiveShifts { get; set; } = true; // اعمال سقف متوالی
        public bool EnforceWeeklyMaxShifts { get; set; } = false; // اعمال سقف هفتگی
        public bool EnforceNightShiftMonthlyCap { get; set; } = false; // اعمال سقف شب ماهانه
        public bool EnforceSpecialtyCapacity { get; set; } = true; // ظرفیت تخصص
        public bool EnforceProductivityHours { get; set; } = true; // اعمال سقف ساعات بهره‌وری
        /// <summary>true = عصر روز بعد از شب مجاز؛ false = روز بعد کاملاً off</summary>
        public bool AllowEveningAfterNightShift { get; set; } = false;
        public bool AllowNightShiftAfterNightShift { get; set; } = false;

        public static OrToolsHardRules CreateDefault()
        {
            return new OrToolsHardRules();
        }
    }

    /// <summary>
    /// وزن قوانین نرم برای OR-Tools
    /// </summary>
    public class OrToolsSoftWeights // وزن قیود نرم
    {
        public double GenderBalanceWeight { get; set; } = 1.0; // وزن تعادل جنسیتی
        public double SpecialtyPreferenceWeight { get; set; } = 1.0; // وزن ترجیح تخصص
        public double UserUnwantedShiftWeight { get; set; } = 1.0; // وزن شیفت ناخواسته
        public double UserPreferredShiftWeight { get; set; } = 1.0; // وزن شیفت ترجیحی
        public double WeeklyMaxWeight { get; set; } = 1.0; // وزن سقف هفتگی
        public double MonthlyNightCapWeight { get; set; } = 1.0; // وزن سقف شب ماهانه

        public static OrToolsSoftWeights CreateDefault()
        {
            return new OrToolsSoftWeights();
        }
    }

    /// <summary>
    /// کلید متغیر برای OR-Tools
    /// </summary>
    public static class OrToolsVariableKeys
    {
        public static string GetAssignmentKey(int userIndex, int shiftIndex, int dateIndex)
        {
            return $"assign_{userIndex}_{shiftIndex}_{dateIndex}";
        }

        public static string GetOnCallKey(int userIndex, int shiftIndex, int dateIndex)
        {
            return $"oncall_{userIndex}_{shiftIndex}_{dateIndex}";
        }

        public static string GetGenderBalanceKey(int shiftIndex, int dateIndex, int genderIndex)
        {
            return $"gender_{shiftIndex}_{dateIndex}_{genderIndex}";
        }

        public static string GetSpecialtyBalanceKey(int shiftIndex, int dateIndex, int specialtyIndex)
        {
            return $"specialty_{shiftIndex}_{dateIndex}_{specialtyIndex}";
        }

        public static string GetConsecutiveShiftsKey(int userIndex, int dateIndex, int consecutiveCount)
        {
            return $"consec_{userIndex}_{dateIndex}_{consecutiveCount}";
        }

        public static string GetWeeklyShiftsKey(int userIndex, int weekIndex)
        {
            return $"weekly_{userIndex}_{weekIndex}";
        }

        public static string GetMonthlyNightShiftsKey(int userIndex, int monthIndex)
        {
            return $"monthly_night_{userIndex}_{monthIndex}";
        }
    }
}
