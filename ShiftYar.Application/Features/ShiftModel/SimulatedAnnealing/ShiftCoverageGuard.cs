using ShiftYar.Application.Features.ShiftModel.Services;
using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;

/// <summary>
/// تضمین پوشش ظرفیت اجباری شیفت‌ها (صبح/عصر/شب).
/// عدالت و پخش روزهای کاری نرم هستند؛ جای خالی ظرفیت سخت است و اولویت دارد.
/// </summary>
public static class ShiftCoverageGuard
{
    public static void Enforce(ShiftSolution solution, ShiftConstraints constraints)
    {
        StripExcessCoverage(solution, constraints);
        FillMissingCoverage(solution, constraints, reserveUnmetOnSlots: true);
        StripExcessCoverage(solution, constraints);
    }

    /// <summary>
    /// پر کردن جای خالی بعد از ForceApply — اسلات ON ناموفق دیگر ظرفیت را قفل نمی‌کند.
    /// </summary>
    public static void FillRemainingAfterForceApply(ShiftSolution solution, ShiftConstraints constraints)
    {
        FillMissingCoverage(solution, constraints, reserveUnmetOnSlots: false);
    }

    /// <summary>

    /// <summary>
    /// پس از گاردهای عدالت: حذف مازاد غیر ON، پر کردن جای خالی، سپس ForceApply به‌عنوان آخرین حرف مطلق.
    /// هیچ strip بعد از ForceApply اجرا نمی‌شود تا درخواست ON حذف نشود.
    /// </summary>
    public static void EnforceCapacityCeiling(ShiftSolution solution, ShiftConstraints constraints)
    {
        for (var pass = 0; pass < 8; pass++)
        {
            StripExcessCoverage(solution, constraints);
            FillMissingCoverage(solution, constraints, reserveUnmetOnSlots: true);
            ApprovedRequestGuard.ForceApply(solution, constraints);

            if (!HasAnyOverCapacity(solution, constraints))
            {
                break;
            }
        }

        ApprovedRequestGuard.ForceApply(solution, constraints);
    }

    private static void FillMissingCoverage(
        ShiftSolution solution,
        ShiftConstraints constraints,
        bool reserveUnmetOnSlots,
        bool allowEmergencyRelaxation = false,
        bool allowAlternatingRelaxation = false)
    {
        var dates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i))
            .ToList();

        foreach (var label in new[] { ShiftLabel.Night, ShiftLabel.Evening, ShiftLabel.Morning })
        {
            foreach (var date in dates)
            {
                foreach (var shiftReq in constraints.ShiftRequirements.Where(s => s.ShiftLabel == label))
                {
                    foreach (var specialtyReq in shiftReq.SpecialtyRequirements)
                    {
                        FillSpecialty(solution, constraints, shiftReq, date, specialtyReq, reserveUnmetOnSlots, allowEmergencyRelaxation);
                    }
                }
            }
        }
    }

    /// <summary>
    /// حذف انتساب‌های بیش از ظرفیت روزانه هر شیفت/تخصص (مثلاً دو شب در یک روز وقتی فقط یک صندلی تعریف شده).
    /// </summary>
    public static void StripExcessCoverage(ShiftSolution solution, ShiftConstraints constraints)
    {
        var dates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i))
            .ToList();

        foreach (var date in dates)
        {
            foreach (var shiftReq in constraints.ShiftRequirements)
            {
                foreach (var specialtyReq in shiftReq.SpecialtyRequirements)
                {
                    StripSpecialtyExcess(solution, constraints, shiftReq, date, specialtyReq);
                }

                StripTotalShiftExcess(solution, constraints, shiftReq, date);
            }
        }
    }

    public static bool HasAnyOverCapacity(ShiftSolution solution, ShiftConstraints constraints) =>
        GetOverCapacityViolations(solution, constraints).Count > 0;

    public static List<string> GetOverCapacityViolations(ShiftSolution solution, ShiftConstraints constraints)
    {
        var violations = new List<string>();

        var dates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i))
            .ToList();

        foreach (var date in dates)
        {
            var isHoliday = constraints.IsHoliday(date);

            foreach (var shiftReq in constraints.ShiftRequirements)
            {
                var totalRegular = solution.GetShiftAssignments(shiftReq.ShiftId, date).Count(a => !a.IsOnCall);
                var totalOnCall = solution.GetShiftAssignments(shiftReq.ShiftId, date).Count(a => a.IsOnCall);
                var totalRegularAllowed = 0;
                var totalOnCallAllowed = 0;

                foreach (var specialtyReq in shiftReq.SpecialtyRequirements)
                {
                    var day = specialtyReq.ForDate(date, isHoliday);
                    var regular = GetSpecialtyAssignments(
                        solution, constraints, shiftReq, date, specialtyReq.SpecialtyId, isOnCall: false);
                    var onCall = GetSpecialtyAssignments(
                        solution, constraints, shiftReq, date, specialtyReq.SpecialtyId, isOnCall: true);

                    var approvedRegularCount = regular.Count(a =>
                    {
                        var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
                        return u != null && ApprovedRequestGuard.IsApprovedRequiredSlot(u, a.Date, a.ShiftLabel, a.ShiftId);
                    });
                    var effectiveRequiredTotal = Math.Max(day.RequiredTotalCount, approvedRegularCount);
                    totalRegularAllowed += effectiveRequiredTotal;
                    totalOnCallAllowed += day.OnCallTotalCount;

                    if (regular.Count > effectiveRequiredTotal)
                    {
                        violations.Add(
                            $"Over capacity on {date:yyyy-MM-dd} shift {shiftReq.ShiftLabel} specialty {specialtyReq.SpecialtyId}: " +
                            $"{regular.Count}/{effectiveRequiredTotal} regular.");
                    }

                    if (onCall.Count > day.OnCallTotalCount)
                    {
                        violations.Add(
                            $"Over capacity on {date:yyyy-MM-dd} shift {shiftReq.ShiftLabel} specialty {specialtyReq.SpecialtyId}: " +
                            $"{onCall.Count}/{day.OnCallTotalCount} on-call.");
                    }
                }

                if (totalRegular > totalRegularAllowed)
                {
                    var msg = $"Over capacity on {date:yyyy-MM-dd} shift {shiftReq.ShiftLabel}: {totalRegular}/{totalRegularAllowed} total regular.";
                    if (!violations.Contains(msg))
                    {
                        violations.Add(msg);
                    }
                }

                if (totalOnCall > totalOnCallAllowed)
                {
                    var msg = $"Over capacity on {date:yyyy-MM-dd} shift {shiftReq.ShiftLabel}: {totalOnCall}/{totalOnCallAllowed} total on-call.";
                    if (!violations.Contains(msg))
                    {
                        violations.Add(msg);
                    }
                }
            }
        }

        return violations;
    }

    public static List<string> GetUnderCapacityViolations(ShiftSolution solution, ShiftConstraints constraints)
    {
        var violations = new List<string>();

        var dates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i))
            .ToList();

        foreach (var date in dates)
        {
            var persianDate = DateConverter.ConvertToPersianDate(date);
            var isHoliday = constraints.IsHoliday(date);

            foreach (var shiftReq in constraints.ShiftRequirements)
            {
                var labelFa = shiftReq.ShiftLabel switch
                {
                    ShiftLabel.Morning => "صبح",
                    ShiftLabel.Evening => "عصر",
                    ShiftLabel.Night => "شب",
                    _ => shiftReq.ShiftLabel.ToString()
                };

                foreach (var specialtyReq in shiftReq.SpecialtyRequirements)
                {
                    var day = specialtyReq.ForDate(date, isHoliday);
                    if (day.RequiredTotalCount <= 0) continue;

                    var regular = GetSpecialtyAssignments(
                        solution, constraints, shiftReq, date, specialtyReq.SpecialtyId, isOnCall: false);

                    if (regular.Count < day.RequiredTotalCount)
                    {
                        var missing = day.RequiredTotalCount - regular.Count;
                        var specName = !string.IsNullOrWhiteSpace(specialtyReq.SpecialtyName)
                            ? specialtyReq.SpecialtyName
                            : $"تخصص {specialtyReq.SpecialtyId}";

                        violations.Add(
                            $"ظرفیت تکمیل نشده در تاریخ شمسی {persianDate} ({date:yyyy/MM/dd}) شیفت {labelFa} (شناسه {shiftReq.ShiftId}) {specName}: " +
                            $"{regular.Count} نفر از {day.RequiredTotalCount} نفر تخصیص داده شده است ({missing} نفر کسری).");
                    }
                }
            }
        }

        return violations;
    }

    /// <summary>
    /// فاز جبران نهایی: تضمین پر شدن ۱۰۰٪ جای خالی تمام شیفت‌های ماه.
    /// </summary>
    public static void ForceFillAllMissingCoverage(ShiftSolution solution, ShiftConstraints constraints)
    {
        for (var pass = 0; pass < 5; pass++)
        {
            FillMissingCoverage(solution, constraints, reserveUnmetOnSlots: false, allowEmergencyRelaxation: false);
            if (GetUnderCapacityViolations(solution, constraints).Count == 0)
            {
                return;
            }
        }

        // در صورت وجود کسری قطعی ناشی از کمبود فیزیکی نیرو (مانند مرخصی همزمان چند پرسنل)،
        // از شیفت لانگ استاندارد (صبح+عصر) فقط در صورتی که سقف روزانه حداقل ۲ باشد استفاده می‌شود.
        var maxDaily = constraints.HardRules.EnforceMaxShiftsPerDay
            ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;
        if (maxDaily >= 2)
        {
            EmergencyFillMissingCoverageWithDoubleShift(solution, constraints);
        }

        if (GetUnderCapacityViolations(solution, constraints).Count == 0)
        {
            return;
        }

        // فاز جبران اضطراری: در صورتی که به دلیل بن‌بست‌های ترکیبیاتی یا سقف روزهای متوالی
        // هنوز کسری وجود داشته باشد، با ۱ روز انعطاف در سقف متوالی و سهمیه‌های مازاد جای خالی پر می‌شود.
        for (var pass = 0; pass < 3; pass++)
        {
            FillMissingCoverage(solution, constraints, reserveUnmetOnSlots: false, allowEmergencyRelaxation: true);
            if (GetUnderCapacityViolations(solution, constraints).Count == 0)
            {
                return;
            }
        }

        if (maxDaily >= 2)
        {
            TryRelieveDoubleShiftCapableUsersFromNight(solution, constraints);
            EmergencyFillMissingCoverageWithDoubleShift(solution, constraints);
        }
    }

    /// <summary>
    /// تکمیل اضطراری کسری ظرفیت با شیفت لانگ (صبح و عصر متوالی).
    /// فقط در شرایط بحران کمبود فیزیکی نیرو (مانند مرخصی همزمان پرسنل) و در صورت مجاز بودن سقف روزانه (>= 2) اجرا می‌شود.
    /// </summary>
    private static void EmergencyFillMissingCoverageWithDoubleShift(
        ShiftSolution solution,
        ShiftConstraints constraints)
    {
        var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
            ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;

        if (maxPerDay < 2)
        {
            return;
        }

        var underViolations = GetUnderCapacityViolations(solution, constraints);
        if (underViolations.Count == 0)
        {
            return;
        }

        var dates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i))
            .ToList();

        foreach (var date in dates)
        {
            foreach (var shiftReq in constraints.ShiftRequirements)
            {
                // فقط شیفت‌های صبح یا عصر مجاز به ترکیب روزانه (لانگ) هستند؛ عصر+شب اکیداً ممنوع است.
                if (shiftReq.ShiftLabel != ShiftLabel.Morning && shiftReq.ShiftLabel != ShiftLabel.Evening)
                {
                    continue;
                }

                var complementaryLabel = shiftReq.ShiftLabel == ShiftLabel.Evening
                    ? ShiftLabel.Morning
                    : ShiftLabel.Evening;

                foreach (var specialtyReq in shiftReq.SpecialtyRequirements)
                {
                    var day = specialtyReq.ForDate(date, constraints.IsHoliday(date));
                    if (day.RequiredTotalCount <= 0) continue;

                    var regular = GetSpecialtyAssignments(
                        solution, constraints, shiftReq, date, specialtyReq.SpecialtyId, isOnCall: false);

                    var missing = day.RequiredTotalCount - regular.Count;
                    if (missing <= 0) continue;

                    var requiresManager = ShiftManagerRules.RequiresAnyManager(shiftReq);
                    var (reqTotal, reqL1) = ShiftManagerRules.GetRequirement(shiftReq);

                    // کاندیداها: پرسنلی که امروز در شیفت مکمل (صبح/عصر) حضور دارند و مجاز به لانگ هستند
                    var candidates = constraints.UserConstraints
                        .Where(u => u.IsActive && u.SpecialtyId == specialtyReq.SpecialtyId)
                        .Where(u => u.ShiftType != ShiftTypes.FixedShift)
                        .Where(u => ShiftEligibilityResolver.SupportsMorningEveningCombo(u, maxPerDay))
                        .Where(u => ShiftEligibilityResolver.HasInherentPermission(u, shiftReq.ShiftLabel))
                        .Where(u => !u.UnavailableDates.Any(d => d.Date == date.Date))
                        .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == shiftReq.ShiftLabel))
                        .Where(u => !solution.HasAssignment(u.UserId, shiftReq.ShiftId, date))
                        .Where(u =>
                        {
                            var existing = solution.GetUserAssignments(u.UserId, date).Select(a => a.ShiftLabel).ToList();
                            if (!existing.Contains(complementaryLabel))
                            {
                                return false;
                            }

                            // بررسی ترکیب مجاز روزانه بر اساس سقف معتبر دپارتمان
                            if (!DailyAssignmentRules.CanAddShift(existing, shiftReq.ShiftLabel, maxShiftsPerDay: maxPerDay, forbidDuplicateLabels: true))
                            {
                                return false;
                            }

                            // بررسی صلاحیت انتساب شیفت با در نظر گرفتن مجوزهای روزانه
                            if (!ShiftEligibilityResolver.IsAssignmentAllowed(
                                    u,
                                    existing,
                                    shiftReq.ShiftLabel,
                                    maxShiftsPerDay: maxPerDay,
                                    forbidDuplicateLabels: true,
                                    date: date))
                            {
                                return false;
                            }

                            // عدم تداخل با استراحت‌های شیفت مجاور (شب روز قبل یا صبح روز بعد)
                            if (AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(u.UserId), date, shiftReq.ShiftLabel, constraints))
                            {
                                return false;
                            }

                            return true;
                        })
                        .OrderBy(u =>
                        {
                            if (requiresManager)
                            {
                                var currentAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                                    .Where(a => !a.IsOnCall)
                                    .Select(a => constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId))
                                    .Where(x => x != null)
                                    .Cast<UserConstraint>()
                                    .ToList();
                                if (currentAssignees.Count(ShiftManagerRules.IsLevel1) < reqL1 && ShiftManagerRules.IsLevel1(u))
                                    return -20000;
                                if (currentAssignees.Count(ShiftManagerRules.IsManager) < reqTotal && ShiftManagerRules.IsManager(u))
                                    return -10000;
                            }
                            return 0;
                        })
                        .ThenBy(u => u.OvertimeConsent ? 0 : 1) // اولویت ۱: داشتن رضایت به اضافه کار
                        .ThenBy(u => solution.GetUserAssignments(u.UserId, date.AddDays(1)).Any(a => !a.IsOnCall) ? 1 : 0) // اولویت ۲: داشتن استراحت در روز بعد
                        .ThenBy(u => solution.GetUserAllAssignments(u.UserId).Count)
                        .ToList();

                    foreach (var user in candidates)
                    {
                        if (missing <= 0) break;

                        solution.AddAssignment(user.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: false);
                        missing--;
                    }
                }
            }
        }
    }


    /// <summary>
    /// در روزهایی که کمبود نیرو در شیفت صبح یا عصر وجود دارد و سقف روزانه ۲ شیفت مجاز است،
    /// اگر شیفت شب به کاربری اختصاص یافته باشد که توانایی کارکرد ۲ شیفت (صبح+عصر) دارد،
    /// اختصاص آن کاربر به شب باعث هدر رفتن ظرفیت شیفت لانگ در آن روز می‌شود.
    /// این متد کاربر توانمند در لانگ را از شب آزاد کرده و شیفت شب را به پرسنل تک‌شیفت واجد شرایط می‌دهد
    /// تا ظرفیت پوشش شیفت‌های روز با لانگ تکمیل شود.
    /// </summary>
/// <summary>
    /// در روزهایی که کمبود نیرو در شیفت صبح یا عصر وجود دارد و سقف روزانه ۲ شیفت مجاز است،
    /// اگر شیفت شب به کاربری اختصاص یافته باشد که توانایی کارکرد ۲ شیفت (صبح+عصر) دارد،
    /// اختصاص آن کاربر به شب باعث هدر رفتن ظرفیت شیفت لانگ در آن روز می‌شود.
    /// این متد کاربر توانمند در لانگ را از شب آزاد کرده و شیفت شب را به پرسنل تک‌شیفت واجد شرایط می‌دهد
    /// تا ظرفیت پوشش شیفت‌های روز با لانگ تکمیل شود.
    /// </summary>
    private static void TryRelieveDoubleShiftCapableUsersFromNight(
        ShiftSolution solution,
        ShiftConstraints constraints)
    {
        var underViolations = GetUnderCapacityViolations(solution, constraints);
        if (underViolations.Count == 0)
        {
            return;
        }

        var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
            ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;

        if (maxPerDay < 2)
        {
            return;
        }

        var dates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i))
            .ToList();

        var nightReq = constraints.ShiftRequirements.FirstOrDefault(r => r.ShiftLabel == ShiftLabel.Night);
        var morningReq = constraints.ShiftRequirements.FirstOrDefault(r => r.ShiftLabel == ShiftLabel.Morning);
        var eveningReq = constraints.ShiftRequirements.FirstOrDefault(r => r.ShiftLabel == ShiftLabel.Evening);

        if (nightReq == null || (morningReq == null && eveningReq == null))
        {
            return;
        }

        foreach (var date in dates)
        {
            var morningDeficit = 0;
            if (morningReq != null)
            {
                foreach (var specReq in morningReq.SpecialtyRequirements)
                {
                    var day = specReq.ForDate(date, constraints.IsHoliday(date));
                    var regular = GetSpecialtyAssignments(solution, constraints, morningReq, date, specReq.SpecialtyId, isOnCall: false);
                    if (regular.Count < day.RequiredTotalCount)
                        morningDeficit += (day.RequiredTotalCount - regular.Count);
                }
            }

            var eveningDeficit = 0;
            if (eveningReq != null)
            {
                foreach (var specReq in eveningReq.SpecialtyRequirements)
                {
                    var day = specReq.ForDate(date, constraints.IsHoliday(date));
                    var regular = GetSpecialtyAssignments(solution, constraints, eveningReq, date, specReq.SpecialtyId, isOnCall: false);
                    if (regular.Count < day.RequiredTotalCount)
                        eveningDeficit += (day.RequiredTotalCount - regular.Count);
                }
            }

            if (morningDeficit == 0 && eveningDeficit == 0)
            {
                continue;
            }

            var nightAssignments = solution.GetShiftAssignments(nightReq.ShiftId, date)
                .Where(a => !a.IsOnCall)
                .ToList();

            foreach (var nightAsg in nightAssignments)
            {
                var nightUser = constraints.UserConstraints.FirstOrDefault(u => u.UserId == nightAsg.UserId);
                if (nightUser == null) continue;

                if (!ShiftEligibilityResolver.SupportsMorningEveningCombo(nightUser, maxPerDay))
                {
                    continue;
                }

                // درخواست قطعی حضور در شب
                var hasLockedNightRequest = solution.IsLockedSkeleton(nightUser.UserId, nightReq.ShiftId, date)
                    || nightUser.RequiredShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Night);
                if (hasLockedNightRequest)
                {
                    continue;
                }

                if (!CanRemoveNightWithoutViolatingQuota(solution, constraints, nightUser, date))
                {
                    if (TrySwapNightToRelieveUser(
                            solution, constraints, nightReq, morningReq, eveningReq,
                            nightUser, date, date, maxPerDay, ref morningDeficit, ref eveningDeficit))
                    {
                        break;
                    }
                    continue;
                }

                // انتخاب donorCandidate: ترجیحاً کسی که توانایی لانگ ندارد، مجاز به شب است، و استراحت‌های قبل و بعد را نقض نمی‌کند
                var donorCandidates = constraints.UserConstraints
                    .Where(u => u.IsActive && u.SpecialtyId == nightUser.SpecialtyId && u.UserId != nightUser.UserId)
                    .Where(u => u.ShiftType != ShiftTypes.FixedShift)
                    .Where(u => ShiftEligibilityResolver.HasInherentPermission(u, ShiftLabel.Night))
                    .Where(u => !u.UnavailableDates.Any(d => d.Date == date.Date))
                    .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Night))
                    .Where(u => !u.RequiredShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel != ShiftLabel.Night))
                    .Where(u => !solution.IsLockedSkeleton(u.UserId, nightReq.ShiftId, date))
                    .Where(u => NightQuotaEligibility.CanAssignInCoverageFill(solution, constraints, u, date))
                    .Where(u =>
                    {
                        var prevNight = solution.GetUserAssignments(u.UserId, date.AddDays(-1)).Any(a => a.ShiftLabel == ShiftLabel.Night);
                        if (prevNight) return false;

                        var nextHasLockedMorning = u.RequiredShiftSlots.Any(s => s.Date.Date == date.AddDays(1).Date && s.ShiftLabel == ShiftLabel.Morning);
                        if (nextHasLockedMorning) return false;

                        return true;
                    })
                    .OrderBy(u => ShiftEligibilityResolver.SupportsMorningEveningCombo(u, maxPerDay) ? 1 : 0)
                    .ThenBy(u => solution.GetUserAssignments(u.UserId, date.AddDays(1)).Any(a => a.ShiftLabel == ShiftLabel.Morning) ? 1 : 0)
                    .ThenBy(u => solution.GetUserAssignments(u.UserId, date).Count > 0 ? 0 : 1)
                    .ThenBy(u => u.OvertimeConsent ? 0 : 1)
                    .ToList();

                var chosenDonor = donorCandidates.FirstOrDefault();
                if (chosenDonor == null) continue;

                var donorNextMorning = solution.GetUserAssignments(chosenDonor.UserId, date.AddDays(1))
                    .FirstOrDefault(a => a.ShiftLabel == ShiftLabel.Morning);
                if (donorNextMorning != null && !solution.IsLockedSkeleton(chosenDonor.UserId, donorNextMorning.ShiftId, date.AddDays(1)))
                {
                    solution.RemoveAssignment(chosenDonor.UserId, donorNextMorning.ShiftId, date.AddDays(1), force: true);
                }

                var donorTodayAsgs = solution.GetUserAssignments(chosenDonor.UserId, date).ToList();
                foreach (var dasg in donorTodayAsgs)
                {
                    solution.RemoveAssignment(chosenDonor.UserId, dasg.ShiftId, date, force: true);
                }
                solution.RemoveAssignment(nightUser.UserId, nightReq.ShiftId, date, force: true);

                solution.AddAssignment(chosenDonor.UserId, nightReq.ShiftId, date, ShiftLabel.Night, isOnCall: false);

                if (morningDeficit > 0 && morningReq != null && ShiftEligibilityResolver.HasInherentPermission(nightUser, ShiftLabel.Morning) &&
                    !nightUser.UnavailableDates.Any(d => d.Date == date.Date) &&
                    !nightUser.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Morning) &&
                    !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(nightUser.UserId), date, ShiftLabel.Morning, constraints))
                {
                    solution.AddAssignment(nightUser.UserId, morningReq.ShiftId, date, ShiftLabel.Morning, isOnCall: false);
                    morningDeficit--;
                }

                if (eveningDeficit > 0 && eveningReq != null && ShiftEligibilityResolver.HasInherentPermission(nightUser, ShiftLabel.Evening) &&
                    !nightUser.UnavailableDates.Any(d => d.Date == date.Date) &&
                    !nightUser.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Evening) &&
                    !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(nightUser.UserId), date, ShiftLabel.Evening, constraints))
                {
                    solution.AddAssignment(nightUser.UserId, eveningReq.ShiftId, date, ShiftLabel.Evening, isOnCall: false);
                    eveningDeficit--;
                }

                break;
            }

            // گام ۲: در صورتی که همچنان کسری در روز جاری وجود دارد، بررسی می‌کنیم آیا پرسنل توانمند در شیفت لانگ (صبح+عصر)
            // در شب روز گذشته (دیروز) شیفت شب گرفته‌اند و به دلیل استراحت اجباری شب→صبح از شیفت صبح امروز محروم شده‌اند؟
            if ((morningDeficit > 0 || eveningDeficit > 0) && date > constraints.StartDate)
            {
                var yesterday = date.AddDays(-1);
                var yesterdayNightAssignments = solution.GetShiftAssignments(nightReq.ShiftId, yesterday)
                    .Where(a => !a.IsOnCall)
                    .ToList();

                foreach (var yNightAsg in yesterdayNightAssignments)
                {
                    var yNightUser = constraints.UserConstraints.FirstOrDefault(u => u.UserId == yNightAsg.UserId);
                    if (yNightUser == null) continue;

                    if (!ShiftEligibilityResolver.SupportsMorningEveningCombo(yNightUser, maxPerDay))
                    {
                        continue;
                    }

                    if (yNightUser.UnavailableDates.Any(d => d.Date == date.Date))
                    {
                        continue;
                    }

                    var hasLockedNightRequest = solution.IsLockedSkeleton(yNightUser.UserId, nightReq.ShiftId, yesterday)
                        || yNightUser.RequiredShiftSlots.Any(s => s.Date.Date == yesterday.Date && s.ShiftLabel == ShiftLabel.Night);
                    if (hasLockedNightRequest)
                    {
                        continue;
                    }

                    if (!CanRemoveNightWithoutViolatingQuota(solution, constraints, yNightUser, yesterday))
                    {
                        if (TrySwapNightToRelieveUser(
                                solution, constraints, nightReq, morningReq, eveningReq,
                                yNightUser, yesterday, date, maxPerDay, ref morningDeficit, ref eveningDeficit))
                        {
                            break;
                        }
                        continue;
                    }

                    // انتخاب اهداکننده برای شب دیروز:
                    // اولویت ۱: پرسنلی که امروز مرخصی دارند (چون استراحت شب دیروز با مرخصی امروزش همپوشانی دارد و ظرفیت امروز را کم نمی‌کند)
                    // اولویت ۲: پرسنلی که تک‌شیفت هستند (توانایی لانگ ندارند)
                    // اولویت ۳: پرسنلی که به دلیل تناوب هفتگی در شیفت کسری‌دار امروز مجاز نیستند
                    var donorCandidates = constraints.UserConstraints
                        .Where(u => u.IsActive && u.SpecialtyId == yNightUser.SpecialtyId && u.UserId != yNightUser.UserId)
                        .Where(u => u.ShiftType != ShiftTypes.FixedShift)
                        .Where(u => ShiftEligibilityResolver.HasInherentPermission(u, ShiftLabel.Night))
                        .Where(u => !u.UnavailableDates.Any(d => d.Date == yesterday.Date))
                        .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == yesterday.Date && s.ShiftLabel == ShiftLabel.Night))
                        .Where(u => !u.RequiredShiftSlots.Any(s => s.Date.Date == yesterday.Date && s.ShiftLabel != ShiftLabel.Night))
                        .Where(u => !solution.IsLockedSkeleton(u.UserId, nightReq.ShiftId, yesterday))
                        .Where(u => NightQuotaEligibility.CanAssignInCoverageFill(solution, constraints, u, yesterday))
                        .Where(u =>
                        {
                            var prevPrevNight = solution.GetUserAssignments(u.UserId, yesterday.AddDays(-1)).Any(a => a.ShiftLabel == ShiftLabel.Night);
                            if (prevPrevNight) return false;

                            var todayHasLockedMorning = u.RequiredShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Morning);
                            if (todayHasLockedMorning) return false;

                            return true;
                        })
                        .OrderBy(u => u.UnavailableDates.Any(d => d.Date == date.Date) ? 0 : 1)
                        .ThenBy(u => ShiftEligibilityResolver.SupportsMorningEveningCombo(u, maxPerDay) ? 1 : 0)
                        .ThenBy(u => !ShiftEligibilityResolver.MayTakeLabelOnDate(u, ShiftLabel.Morning, date, constraints.StartDate) ? 0 : 1)
                        .ThenBy(u => solution.GetUserAssignments(u.UserId, date).Any(a => a.ShiftLabel == ShiftLabel.Morning) ? 1 : 0)
                        .ThenBy(u => solution.GetUserAssignments(u.UserId, yesterday).Count > 0 ? 0 : 1)
                        .ThenBy(u => u.OvertimeConsent ? 0 : 1)
                        .ToList();

                    var chosenDonor = donorCandidates.FirstOrDefault();
                    if (chosenDonor == null) continue;

                    var donorTodayMorning = solution.GetUserAssignments(chosenDonor.UserId, date)
                        .FirstOrDefault(a => a.ShiftLabel == ShiftLabel.Morning);
                    if (donorTodayMorning != null && !solution.IsLockedSkeleton(chosenDonor.UserId, donorTodayMorning.ShiftId, date))
                    {
                        solution.RemoveAssignment(chosenDonor.UserId, donorTodayMorning.ShiftId, date, force: true);
                        morningDeficit++;
                    }

                    var donorYesterdayAsgs = solution.GetUserAssignments(chosenDonor.UserId, yesterday).ToList();
                    foreach (var dasg in donorYesterdayAsgs)
                    {
                        solution.RemoveAssignment(chosenDonor.UserId, dasg.ShiftId, yesterday, force: true);
                    }

                    solution.RemoveAssignment(yNightUser.UserId, nightReq.ShiftId, yesterday, force: true);
                    solution.AddAssignment(chosenDonor.UserId, nightReq.ShiftId, yesterday, ShiftLabel.Night, isOnCall: false);

                    if (donorYesterdayAsgs.Any(a => a.ShiftLabel == ShiftLabel.Morning) && morningReq != null)
                    {
                        solution.AddAssignment(yNightUser.UserId, morningReq.ShiftId, yesterday, ShiftLabel.Morning, isOnCall: false);
                    }
                    else if (donorYesterdayAsgs.Any(a => a.ShiftLabel == ShiftLabel.Evening) && eveningReq != null)
                    {
                        solution.AddAssignment(yNightUser.UserId, eveningReq.ShiftId, yesterday, ShiftLabel.Evening, isOnCall: false);
                    }

                    if (morningDeficit > 0 && morningReq != null &&
                        ShiftEligibilityResolver.HasInherentPermission(yNightUser, ShiftLabel.Morning) &&
                        ShiftEligibilityResolver.MayTakeLabelOnDate(yNightUser, ShiftLabel.Morning, date, constraints.StartDate) &&
                        !yNightUser.UnavailableDates.Any(d => d.Date == date.Date) &&
                        !yNightUser.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Morning) &&
                        !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(yNightUser.UserId), date, ShiftLabel.Morning, constraints))
                    {
                        solution.AddAssignment(yNightUser.UserId, morningReq.ShiftId, date, ShiftLabel.Morning, isOnCall: false);
                        morningDeficit--;
                    }

                    if (eveningDeficit > 0 && eveningReq != null &&
                        ShiftEligibilityResolver.HasInherentPermission(yNightUser, ShiftLabel.Evening) &&
                        ShiftEligibilityResolver.MayTakeLabelOnDate(yNightUser, ShiftLabel.Evening, date, constraints.StartDate) &&
                        !yNightUser.UnavailableDates.Any(d => d.Date == date.Date) &&
                        !yNightUser.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Evening) &&
                        !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(yNightUser.UserId), date, ShiftLabel.Evening, constraints))
                    {
                        solution.AddAssignment(yNightUser.UserId, eveningReq.ShiftId, date, ShiftLabel.Evening, isOnCall: false);
                        eveningDeficit--;
                    }

                    break;
                }
            }
        }
    }

    private static bool TrySwapNightToRelieveUser(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightReq,
        ShiftRequirement? morningReq,
        ShiftRequirement? eveningReq,
        UserConstraint targetUser,
        DateTime nightDate,
        DateTime reliefDate,
        int maxPerDay,
        ref int morningDeficit,
        ref int eveningDeficit)
    {
        var donors = constraints.UserConstraints
            .Where(u => u.IsActive && u.UserId != targetUser.UserId && u.ShiftType != ShiftTypes.FixedShift)
            .Where(u => u.SpecialtyId == targetUser.SpecialtyId || nightReq.SpecialtyRequirements.Count == 1)
            .Where(u => ShiftEligibilityResolver.MayTakeLabelOnDate(u, ShiftLabel.Night, nightDate, constraints.StartDate))
            .Where(u => !u.UnavailableDates.Any(d => d.Date == nightDate.Date))
            .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == nightDate.Date && s.ShiftLabel == ShiftLabel.Night))
            .Where(u => !solution.HasAssignment(u.UserId, nightReq.ShiftId, nightDate))
            .Where(u => !solution.IsLockedSkeleton(u.UserId, nightReq.ShiftId, nightDate))
            .Where(u => !u.RequiredShiftSlots.Any(s => s.Date.Date == nightDate.Date && s.ShiftLabel != ShiftLabel.Night))
            .OrderBy(u => u.UnavailableDates.Any(d => d.Date == reliefDate.Date) ? 0 : 1)
            .ThenBy(u => ShiftEligibilityResolver.SupportsMorningEveningCombo(u, maxPerDay) ? 1 : 0)
            .ThenBy(u => !ShiftEligibilityResolver.MayTakeLabelOnDate(u, ShiftLabel.Morning, reliefDate, constraints.StartDate) ? 0 : 1)
            .ThenBy(u => solution.GetUserAssignments(u.UserId, reliefDate).Any(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning) ? 1 : 0)
            .ToList();

        foreach (var donor in donors)
        {
            // اگر donor در reliefDate شیفت صبح دارد و این جابه‌جایی باعث حذف صبح او شود، سودی ندارد
            var donorReliefMorning = solution.GetUserAssignments(donor.UserId, reliefDate)
                .FirstOrDefault(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning);
            if (nightDate.Date == reliefDate.AddDays(-1).Date && donorReliefMorning != null)
            {
                continue;
            }

            if (nightDate.Date == reliefDate.Date)
            {
                var donorNextMorning = solution.GetUserAssignments(donor.UserId, reliefDate.AddDays(1))
                    .FirstOrDefault(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning);
                if (donorNextMorning != null && (solution.IsLockedSkeleton(donor.UserId, donorNextMorning.ShiftId, reliefDate.AddDays(1)) ||
                    ApprovedRequestGuard.IsApprovedRequiredSlot(donor, reliefDate.AddDays(1), ShiftLabel.Morning, donorNextMorning.ShiftId)))
                {
                    continue;
                }
            }

            var donorNights = solution.GetUserAllAssignments(donor.UserId)
                .Where(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Night)
                .Where(a => a.Date.Date != nightDate.Date && a.Date.Date != reliefDate.Date && a.Date.Date != reliefDate.AddDays(-1).Date)
                .Where(a => !solution.IsLockedSkeleton(donor.UserId, a.ShiftId, a.Date))
                .Where(a => !ApprovedRequestGuard.IsApprovedRequiredSlot(donor, a.Date, ShiftLabel.Night, a.ShiftId))
                .ToList();

            foreach (var dNight in donorNights)
            {
                var swapDate = dNight.Date.Date;

                // حفظ سهمیه شب تعطیل/آخرهفته در صورت تفاوت نوع روز
                var fromHolNight = constraints.IsHolidayWeekendNight(nightDate);
                var toHolNight = constraints.IsHolidayWeekendNight(swapDate);
                if (fromHolNight != toHolNight)
                {
                    if (targetUser.ExactHolidayWeekendNightShiftCount.HasValue && fromHolNight &&
                        NightQuotaEligibility.CountHolidayWeekendNights(solution, constraints, targetUser.UserId) <= targetUser.ExactHolidayWeekendNightShiftCount.Value)
                    {
                        continue;
                    }
                    if (donor.ExactHolidayWeekendNightShiftCount.HasValue && toHolNight &&
                        NightQuotaEligibility.CountHolidayWeekendNights(solution, constraints, donor.UserId) <= donor.ExactHolidayWeekendNightShiftCount.Value)
                    {
                        continue;
                    }
                }

                if (!ShiftEligibilityResolver.MayTakeLabelOnDate(targetUser, ShiftLabel.Night, swapDate, constraints.StartDate) ||
                    targetUser.UnavailableDates.Any(d => d.Date == swapDate) ||
                    targetUser.UnavailableShiftSlots.Any(s => s.Date.Date == swapDate && s.ShiftLabel == ShiftLabel.Night) ||
                    solution.HasAssignment(targetUser.UserId, nightReq.ShiftId, swapDate))
                {
                    continue;
                }

                var targetSwapAsgs = solution.GetUserAssignments(targetUser.UserId, swapDate).Where(a => !a.IsOnCall).ToList();
                if (targetSwapAsgs.Count > 1)
                {
                    continue;
                }

                SaShiftAssignment targetSwapDayAsg = targetSwapAsgs.FirstOrDefault();
                var keepTargetSwapDayAsg = false;
                if (targetSwapDayAsg != null)
                {
                    var swapMaxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
                        ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
                        : 2;
                    var swapApprovedCount = targetUser.RequiredShiftSlots.Count(s => s.Date.Date == swapDate);
                    var effectiveSwapMax = Math.Max(swapMaxPerDay, swapApprovedCount);
                    var existingSwapLabels = new List<ShiftLabel> { targetSwapDayAsg.ShiftLabel };
                    var trialSwapLabels = new List<ShiftLabel> { targetSwapDayAsg.ShiftLabel, ShiftLabel.Night };
                    if (targetUser.CanBypassMaxShiftsPerDay(trialSwapLabels, swapDate) && effectiveSwapMax < 2)
                    {
                        effectiveSwapMax = 2;
                    }

                    if (targetSwapDayAsg.ShiftLabel == ShiftLabel.Morning &&
                        DailyAssignmentRules.CanAddShift(existingSwapLabels, ShiftLabel.Night, effectiveSwapMax, constraints.HardRules.ForbidDuplicateDailyAssignments) &&
                        ShiftEligibilityResolver.IsAssignmentAllowed(targetUser, existingSwapLabels, ShiftLabel.Night, effectiveSwapMax, constraints.HardRules.ForbidDuplicateDailyAssignments, swapDate, constraints.StartDate))
                    {
                        keepTargetSwapDayAsg = true;
                    }
                    else
                    {
                        if ((targetSwapDayAsg.ShiftLabel != ShiftLabel.Morning && targetSwapDayAsg.ShiftLabel != ShiftLabel.Evening) ||
                            ApprovedRequestGuard.IsApprovedRequiredSlot(targetUser, swapDate, targetSwapDayAsg.ShiftLabel, targetSwapDayAsg.ShiftId) ||
                            solution.IsLockedSkeleton(targetUser.UserId, targetSwapDayAsg.ShiftId, swapDate) ||
                            IsCoupledShiftOnDate(solution, targetUser, swapDate, targetSwapDayAsg.ShiftLabel) ||
                            targetUser.RequiredPresenceDates.Any(d => d.Date == swapDate))
                        {
                            continue;
                        }
                    }
                }

                // بررسی تداخل استراحت برای targetUser در swapDate
                var targetWithoutNight = solution.GetUserAllAssignments(targetUser.UserId)
                    .Where(a => !(a.ShiftId == nightReq.ShiftId && a.Date.Date == nightDate.Date))
                    .Where(a => keepTargetSwapDayAsg || targetSwapDayAsg == null || !(a.ShiftId == targetSwapDayAsg.ShiftId && a.Date.Date == swapDate))
                    .ToList();
                if (AdjacentShiftRestRules.WouldConflict(targetWithoutNight, swapDate, ShiftLabel.Night, constraints, userId: targetUser.UserId))
                {
                    continue;
                }

                if (MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(targetWithoutNight, targetUser, swapDate, constraints.HardRules.EnforceMaxConsecutiveShifts))
                {
                    continue;
                }

                var donorTodayAsgs = solution.GetUserAssignments(donor.UserId, nightDate).Where(a => !a.IsOnCall).ToList();
                if (donorTodayAsgs.Any(a => ApprovedRequestGuard.IsApprovedRequiredSlot(donor, nightDate, a.ShiftLabel, a.ShiftId) ||
                                            solution.IsLockedSkeleton(donor.UserId, a.ShiftId, nightDate) ||
                                            IsCoupledShiftOnDate(solution, donor, nightDate, a.ShiftLabel)))
                {
                    continue;
                }
                if (donorTodayAsgs.Count > 1)
                {
                    continue;
                }

                SaShiftAssignment handoffDayAsg = donorTodayAsgs.FirstOrDefault();
                var sameLabelSwapCompensation = handoffDayAsg != null &&
                                                  targetSwapDayAsg != null &&
                                                  !keepTargetSwapDayAsg &&
                                                  handoffDayAsg.ShiftLabel == targetSwapDayAsg.ShiftLabel;
                var sameHolidayKind = constraints.HolidayDates.Any(h => h.Date == nightDate.Date) ==
                                      constraints.HolidayDates.Any(h => h.Date == swapDate.Date);

                if (handoffDayAsg != null)
                {
                    if (handoffDayAsg.ShiftLabel != ShiftLabel.Morning && handoffDayAsg.ShiftLabel != ShiftLabel.Evening)
                    {
                        continue;
                    }
                    var donorQuotaPreserved = sameLabelSwapCompensation &&
                                              (sameHolidayKind || (!donor.ExactHolidayMorningShiftCount.HasValue && !donor.ExactHolidayEveningShiftCount.HasValue));
                    if (!donorQuotaPreserved && !CanRemoveDayShiftWithoutViolatingQuota(solution, constraints, donor, handoffDayAsg.ShiftLabel, nightDate))
                    {
                        continue;
                    }
                    if (targetUser.UnavailableDates.Any(d => d.Date == nightDate.Date) ||
                        targetUser.UnavailableShiftSlots.Any(s => s.Date.Date == nightDate.Date && s.ShiftLabel == handoffDayAsg.ShiftLabel) ||
                        solution.HasAssignment(targetUser.UserId, handoffDayAsg.ShiftId, nightDate) ||
                        !ShiftEligibilityResolver.MayTakeLabelOnDate(targetUser, handoffDayAsg.ShiftLabel, nightDate, constraints.StartDate))
                    {
                        continue;
                    }
                    var targetOnNightDateWithoutNight = targetWithoutNight
                        .Append(new SaShiftAssignment
                        {
                            UserId = targetUser.UserId,
                            ShiftId = dNight.ShiftId,
                            Date = swapDate,
                            ShiftLabel = ShiftLabel.Night,
                            IsOnCall = false
                        })
                        .ToList();
                    var existingLabelsOnNightDate = targetOnNightDateWithoutNight
                        .Where(a => a.Date.Date == nightDate.Date && !a.IsOnCall)
                        .Select(a => a.ShiftLabel)
                        .ToList();
                    if (!DailyAssignmentRules.CanAddShift(existingLabelsOnNightDate, handoffDayAsg.ShiftLabel, maxPerDay, constraints.HardRules.ForbidDuplicateDailyAssignments) ||
                        !ShiftEligibilityResolver.IsAssignmentAllowed(targetUser, existingLabelsOnNightDate, handoffDayAsg.ShiftLabel, maxPerDay, constraints.HardRules.ForbidDuplicateDailyAssignments, nightDate, constraints.StartDate) ||
                        AdjacentShiftRestRules.WouldConflict(targetOnNightDateWithoutNight, nightDate, handoffDayAsg.ShiftLabel, constraints, userId: targetUser.UserId) ||
                        MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(targetOnNightDateWithoutNight, targetUser, nightDate, constraints.HardRules.EnforceMaxConsecutiveShifts))
                    {
                        continue;
                    }
                    if (!OvertimeBalanceGuard.WouldPreserveSlotRequirements(solution, constraints, handoffDayAsg.ShiftId, nightDate, donor.UserId, targetUser.UserId))
                    {
                        continue;
                    }
                }

                if (targetSwapDayAsg != null && !keepTargetSwapDayAsg)
                {
                    var targetQuotaPreserved = sameLabelSwapCompensation &&
                                               (sameHolidayKind || (!targetUser.ExactHolidayMorningShiftCount.HasValue && !targetUser.ExactHolidayEveningShiftCount.HasValue));
                    if (!targetQuotaPreserved && !CanRemoveDayShiftWithoutViolatingQuota(solution, constraints, targetUser, targetSwapDayAsg.ShiftLabel, swapDate))
                    {
                        continue;
                    }
                    if (donor.UnavailableDates.Any(d => d.Date == swapDate) ||
                        donor.UnavailableShiftSlots.Any(s => s.Date.Date == swapDate && s.ShiftLabel == targetSwapDayAsg.ShiftLabel) ||
                        solution.HasAssignment(donor.UserId, targetSwapDayAsg.ShiftId, swapDate) ||
                        !ShiftEligibilityResolver.MayTakeLabelOnDate(donor, targetSwapDayAsg.ShiftLabel, swapDate, constraints.StartDate))
                    {
                        continue;
                    }
                    var donorOnSwapWithoutNight = solution.GetUserAssignments(donor.UserId, swapDate)
                        .Where(a => !a.IsOnCall && !(a.ShiftId == dNight.ShiftId && a.Date.Date == swapDate))
                        .ToList();
                    var existingDonorLabelsOnSwap = donorOnSwapWithoutNight.Select(a => a.ShiftLabel).ToList();
                    var donorSwapMax = constraints.HardRules.EnforceMaxShiftsPerDay
                        ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
                        : 2;
                    var donorSwapApproved = donor.RequiredShiftSlots.Count(s => s.Date.Date == swapDate);
                    var effectiveDonorSwapMax = Math.Max(donorSwapMax, donorSwapApproved);
                    var trialDonorSwapLabels = existingDonorLabelsOnSwap.Append(targetSwapDayAsg.ShiftLabel).Distinct().ToList();
                    if (donor.CanBypassMaxShiftsPerDay(trialDonorSwapLabels, swapDate) && effectiveDonorSwapMax < 2)
                    {
                        effectiveDonorSwapMax = 2;
                    }
                    if (!DailyAssignmentRules.CanAddShift(existingDonorLabelsOnSwap, targetSwapDayAsg.ShiftLabel, effectiveDonorSwapMax, constraints.HardRules.ForbidDuplicateDailyAssignments) ||
                        !ShiftEligibilityResolver.IsAssignmentAllowed(donor, existingDonorLabelsOnSwap, targetSwapDayAsg.ShiftLabel, effectiveDonorSwapMax, constraints.HardRules.ForbidDuplicateDailyAssignments, swapDate, constraints.StartDate))
                    {
                        continue;
                    }
                    if (!OvertimeBalanceGuard.WouldPreserveSlotRequirements(solution, constraints, targetSwapDayAsg.ShiftId, swapDate, targetUser.UserId, donor.UserId))
                    {
                        continue;
                    }
                }

                var donorWithoutSwap = solution.GetUserAllAssignments(donor.UserId)
                    .Where(a => !(a.ShiftId == dNight.ShiftId && a.Date.Date == swapDate))
                    .Where(a => handoffDayAsg == null || !(a.ShiftId == handoffDayAsg.ShiftId && a.Date.Date == nightDate.Date))
                    .ToList();
                if (targetSwapDayAsg != null && !keepTargetSwapDayAsg)
                {
                    if (AdjacentShiftRestRules.WouldConflict(donorWithoutSwap, swapDate, targetSwapDayAsg.ShiftLabel, constraints, userId: donor.UserId) ||
                        MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(donorWithoutSwap, donor, swapDate, constraints.HardRules.EnforceMaxConsecutiveShifts))
                    {
                        continue;
                    }
                    donorWithoutSwap.Add(new SaShiftAssignment
                    {
                        UserId = donor.UserId,
                        ShiftId = targetSwapDayAsg.ShiftId,
                        Date = swapDate,
                        ShiftLabel = targetSwapDayAsg.ShiftLabel,
                        IsOnCall = false
                    });
                }

                // اگر donor در reliefDate شیفت عصر دارد و به خاطر !AllowEveningAfterNightShift با شب nightDate تداخل می‌کند،
                // در صورت کمبود صبح روی reliefDate بررسی می‌کنیم آیا targetUser می‌تواند صبح+عصر (لانگ) reliefDate را تحویل بگیرد.
                SaShiftAssignment donorReliefEveningHandoff = null;
                if (nightDate.Date == reliefDate.AddDays(-1).Date &&
                    morningDeficit > 0 &&
                    morningReq != null &&
                    eveningReq != null &&
                    AdjacentShiftRestRules.WouldConflict(donorWithoutSwap, nightDate, ShiftLabel.Night, constraints, userId: donor.UserId))
                {
                    var candidateReliefEvening = solution.GetUserAssignments(donor.UserId, reliefDate)
                        .FirstOrDefault(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Evening);
                    if (candidateReliefEvening != null &&
                        !ApprovedRequestGuard.IsApprovedRequiredSlot(donor, reliefDate, ShiftLabel.Evening, candidateReliefEvening.ShiftId) &&
                        !solution.IsLockedSkeleton(donor.UserId, candidateReliefEvening.ShiftId, reliefDate) &&
                        !IsCoupledShiftOnDate(solution, donor, reliefDate, ShiftLabel.Evening) &&
                        !donor.RequiredPresenceDates.Any(d => d.Date == reliefDate.Date) &&
                        CanRemoveDayShiftWithoutViolatingQuota(solution, constraints, donor, ShiftLabel.Evening, reliefDate) &&
                        ShiftEligibilityResolver.HasInherentPermission(targetUser, ShiftLabel.Morning) &&
                        ShiftEligibilityResolver.HasInherentPermission(targetUser, ShiftLabel.Evening) &&
                        ShiftEligibilityResolver.SupportsMorningEveningCombo(targetUser, maxPerDay) &&
                        ShiftEligibilityResolver.MayTakeLabelOnDate(targetUser, ShiftLabel.Morning, reliefDate, constraints.StartDate) &&
                        ShiftEligibilityResolver.MayTakeLabelOnDate(targetUser, ShiftLabel.Evening, reliefDate, constraints.StartDate) &&
                        !targetUser.UnavailableDates.Any(d => d.Date == reliefDate.Date) &&
                        !targetUser.UnavailableShiftSlots.Any(s => s.Date.Date == reliefDate.Date && (s.ShiftLabel == ShiftLabel.Morning || s.ShiftLabel == ShiftLabel.Evening)) &&
                        !solution.GetUserAssignments(targetUser.UserId, reliefDate).Any(a => !a.IsOnCall))
                    {
                        var targetWithSwapNight = targetWithoutNight
                            .Append(new SaShiftAssignment
                            {
                                UserId = targetUser.UserId,
                                ShiftId = dNight.ShiftId,
                                Date = swapDate,
                                ShiftLabel = ShiftLabel.Night,
                                IsOnCall = false
                            })
                            .ToList();
                        if (handoffDayAsg != null)
                        {
                            targetWithSwapNight.Add(new SaShiftAssignment
                            {
                                UserId = targetUser.UserId,
                                ShiftId = handoffDayAsg.ShiftId,
                                Date = nightDate,
                                ShiftLabel = handoffDayAsg.ShiftLabel,
                                IsOnCall = false
                            });
                        }

                        var canTakeMor = !AdjacentShiftRestRules.WouldConflict(targetWithSwapNight, reliefDate, ShiftLabel.Morning, constraints, userId: targetUser.UserId);
                        if (canTakeMor)
                        {
                            targetWithSwapNight.Add(new SaShiftAssignment
                            {
                                UserId = targetUser.UserId,
                                ShiftId = morningReq.ShiftId,
                                Date = reliefDate,
                                ShiftLabel = ShiftLabel.Morning,
                                IsOnCall = false
                            });
                            var canTakeEve = !AdjacentShiftRestRules.WouldConflict(targetWithSwapNight, reliefDate, ShiftLabel.Evening, constraints, userId: targetUser.UserId) &&
                                             OvertimeBalanceGuard.WouldPreserveSlotRequirements(solution, constraints, candidateReliefEvening.ShiftId, reliefDate, donor.UserId, targetUser.UserId);
                            if (canTakeEve)
                            {
                                donorReliefEveningHandoff = candidateReliefEvening;
                                donorWithoutSwap = donorWithoutSwap
                                    .Where(a => !(a.ShiftId == candidateReliefEvening.ShiftId && a.Date.Date == reliefDate.Date))
                                    .ToList();
                            }
                        }
                    }
                }

                if (AdjacentShiftRestRules.WouldConflict(donorWithoutSwap, nightDate, ShiftLabel.Night, constraints, userId: donor.UserId))
                {
                    continue;
                }

                if (MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(donorWithoutSwap, donor, nightDate, constraints.HardRules.EnforceMaxConsecutiveShifts))
                {
                    continue;
                }

                // بررسی حفظ ترکیب مسئولین روی هر دو تاریخ
                if (ShiftManagerRules.RequiresAnyManager(nightReq))
                {
                    if (!OvertimeBalanceGuard.WouldPreserveManagerMix(solution, constraints, nightReq.ShiftId, nightDate, targetUser.UserId, donor.UserId) ||
                        !OvertimeBalanceGuard.WouldPreserveManagerMix(solution, constraints, dNight.ShiftId, swapDate, donor.UserId, targetUser.UserId))
                    {
                        continue;
                    }
                }

                solution.RemoveAssignment(targetUser.UserId, nightReq.ShiftId, nightDate, force: true);
                solution.RemoveAssignment(donor.UserId, dNight.ShiftId, swapDate, force: true);
                if (handoffDayAsg != null)
                {
                    solution.RemoveAssignment(donor.UserId, handoffDayAsg.ShiftId, nightDate, force: true);
                    solution.AddAssignment(targetUser.UserId, handoffDayAsg.ShiftId, nightDate, handoffDayAsg.ShiftLabel, isOnCall: false);
                }
                if (targetSwapDayAsg != null && !keepTargetSwapDayAsg)
                {
                    solution.RemoveAssignment(targetUser.UserId, targetSwapDayAsg.ShiftId, swapDate, force: true);
                    solution.AddAssignment(donor.UserId, targetSwapDayAsg.ShiftId, swapDate, targetSwapDayAsg.ShiftLabel, isOnCall: false);
                }
                if (donorReliefEveningHandoff != null)
                {
                    solution.RemoveAssignment(donor.UserId, donorReliefEveningHandoff.ShiftId, reliefDate, force: true);
                    solution.AddAssignment(targetUser.UserId, donorReliefEveningHandoff.ShiftId, reliefDate, ShiftLabel.Evening, isOnCall: false);
                }
                solution.AddAssignment(donor.UserId, nightReq.ShiftId, nightDate, ShiftLabel.Night, isOnCall: false);
                solution.AddAssignment(targetUser.UserId, dNight.ShiftId, swapDate, ShiftLabel.Night, isOnCall: false);

                if (morningDeficit > 0 && morningReq != null &&
                    ShiftEligibilityResolver.HasInherentPermission(targetUser, ShiftLabel.Morning) &&
                    ShiftEligibilityResolver.MayTakeLabelOnDate(targetUser, ShiftLabel.Morning, reliefDate, constraints.StartDate) &&
                    !targetUser.UnavailableDates.Any(d => d.Date == reliefDate.Date) &&
                    !targetUser.UnavailableShiftSlots.Any(s => s.Date.Date == reliefDate.Date && s.ShiftLabel == ShiftLabel.Morning) &&
                    !solution.HasAssignment(targetUser.UserId, morningReq.ShiftId, reliefDate) &&
                    !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(targetUser.UserId), reliefDate, ShiftLabel.Morning, constraints, userId: targetUser.UserId))
                {
                    solution.AddAssignment(targetUser.UserId, morningReq.ShiftId, reliefDate, ShiftLabel.Morning, isOnCall: false);
                    morningDeficit--;
                }

                if (eveningDeficit > 0 && eveningReq != null &&
                    ShiftEligibilityResolver.HasInherentPermission(targetUser, ShiftLabel.Evening) &&
                    ShiftEligibilityResolver.MayTakeLabelOnDate(targetUser, ShiftLabel.Evening, reliefDate, constraints.StartDate) &&
                    !targetUser.UnavailableDates.Any(d => d.Date == reliefDate.Date) &&
                    !targetUser.UnavailableShiftSlots.Any(s => s.Date.Date == reliefDate.Date && s.ShiftLabel == ShiftLabel.Evening) &&
                    !solution.HasAssignment(targetUser.UserId, eveningReq.ShiftId, reliefDate) &&
                    !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(targetUser.UserId), reliefDate, ShiftLabel.Evening, constraints, userId: targetUser.UserId))
                {
                    solution.AddAssignment(targetUser.UserId, eveningReq.ShiftId, reliefDate, ShiftLabel.Evening, isOnCall: false);
                    eveningDeficit--;
                }

                return true;
            }
        }

        return false;
    }

    private static bool CanRemoveDayShiftWithoutViolatingQuota(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftLabel label,
        DateTime date)
    {
        if (label == ShiftLabel.Morning)
        {
            if (user.ExactMorningShiftCount.HasValue &&
                DayShiftQuotaEligibility.CountLabel(solution, user.UserId, ShiftLabel.Morning) <= user.ExactMorningShiftCount.Value)
            {
                return false;
            }

            if (user.ExactHolidayMorningShiftCount.HasValue &&
                constraints.IsHoliday(date) &&
                DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, ShiftLabel.Morning) <= user.ExactHolidayMorningShiftCount.Value)
            {
                return false;
            }
        }
        else if (label == ShiftLabel.Evening)
        {
            if (user.ExactEveningShiftCount.HasValue &&
                DayShiftQuotaEligibility.CountLabel(solution, user.UserId, ShiftLabel.Evening) <= user.ExactEveningShiftCount.Value)
            {
                return false;
            }

            if (user.ExactHolidayEveningShiftCount.HasValue &&
                constraints.IsHoliday(date) &&
                DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, ShiftLabel.Evening) <= user.ExactHolidayEveningShiftCount.Value)
            {
                return false;
            }
        }

        if (user.ExactHolidayShiftCount.HasValue &&
            constraints.IsHoliday(date) &&
            HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, user.UserId) <= user.ExactHolidayShiftCount.Value)
        {
            return false;
        }

        return true;
    }

    private static bool CanRemoveNightWithoutViolatingQuota(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime nightDate)
    {
        if (user.ExactNightShiftCount.HasValue)
        {
            var currentNights = solution.GetUserAllAssignments(user.UserId)
                .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall);
            if (currentNights <= user.ExactNightShiftCount.Value)
            {
                return false;
            }
        }

        if (user.ExactHolidayWeekendNightShiftCount.HasValue && constraints.IsHolidayWeekendNight(nightDate))
        {
            var currentHolNights = solution.GetUserAllAssignments(user.UserId)
                .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall && constraints.IsHolidayWeekendNight(a.Date));
            if (currentHolNights <= user.ExactHolidayWeekendNightShiftCount.Value)
            {
                return false;
            }
        }

        if (user.ExactHolidayShiftCount.HasValue &&
            (constraints.IsHolidayWeekendNight(nightDate) || constraints.IsHoliday(nightDate)))
        {
            var currentHolTotal = HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, user.UserId);
            if (currentHolTotal <= user.ExactHolidayShiftCount.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static void StripSpecialtyExcess(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SpecialtyRequirement specialtyReq)
    {
        var day = specialtyReq.ForDate(date, constraints.IsHoliday(date));
        var regular = GetSpecialtyAssignments(
            solution, constraints, shiftReq, date, specialtyReq.SpecialtyId, isOnCall: false);
        var approvedRegularCount = regular.Count(a =>
        {
            var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
            return u != null && ApprovedRequestGuard.IsApprovedRequiredSlot(u, a.Date, a.ShiftLabel, a.ShiftId);
        });
        var effectiveRequiredTotal = Math.Max(day.RequiredTotalCount, approvedRegularCount);

        StripExcessOfType(
            solution, constraints, shiftReq, date, specialtyReq, effectiveRequiredTotal, isOnCall: false);
        StripExcessOfType(
            solution, constraints, shiftReq, date, specialtyReq, day.OnCallTotalCount, isOnCall: true);
    }

    private static void StripExcessOfType(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SpecialtyRequirement specialtyReq,
        int maxAllowed,
        bool isOnCall)
    {
        for (var pass = 0; pass < 10; pass++)
        {
            var assignments = GetSpecialtyAssignments(
                solution, constraints, shiftReq, date, specialtyReq.SpecialtyId, isOnCall);
            if (assignments.Count <= maxAllowed)
            {
                break;
            }

            var excess = assignments.Count - maxAllowed;
            var unprot = RankForRemoval(solution, constraints, shiftReq, date, assignments)
                .Where(a => !IsProtectedAssignment(constraints, solution, a))
                .ToList();

            // اولویت حذف با انتساب‌هایی است که ترکیب مسئول شیفت را نقض نکنند
            var removable = unprot
                .Where(a => !WouldBreakManagerMix(solution, constraints, shiftReq, date, a))
                .Take(excess)
                .ToList();

            if (removable.Count < excess)
            {
                var remainingNeeded = excess - removable.Count;
                var additional = unprot
                    .Where(a => !removable.Contains(a))
                    .Take(remainingNeeded)
                    .ToList();
                removable.AddRange(additional);
            }

            if (removable.Count < excess)
            {
                var remainingNeeded = excess - removable.Count;
                var fallback = assignments
                    .Where(a => !removable.Contains(a))
                    .Where(a =>
                    {
                        var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
                        if (u != null && ApprovedRequestGuard.IsApprovedRequiredSlot(u, a.Date, a.ShiftLabel, a.ShiftId))
                            return false;
                        if (u != null && IsCoupledShiftOnDate(solution, u, a.Date, a.ShiftLabel))
                            return false;
                        return true;
                    })
                    .Take(remainingNeeded)
                    .ToList();
                removable.AddRange(fallback);
            }

            if (removable.Count == 0)
            {
                break;
            }

            foreach (var assignment in removable)
            {
                solution.UnlockSkeletonAssignment(assignment.UserId, assignment.ShiftId, assignment.Date);
                solution.RemoveAssignment(assignment.UserId, assignment.ShiftId, assignment.Date, force: true);
            }
        }
    }

    private static void StripTotalShiftExcess(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date)
    {
        var isHoliday = constraints.IsHoliday(date);
        var totalRegularAllowed = shiftReq.SpecialtyRequirements
            .Sum(sr =>
            {
                var day = sr.ForDate(date, isHoliday);
                var regular = GetSpecialtyAssignments(solution, constraints, shiftReq, date, sr.SpecialtyId, isOnCall: false);
                var approved = regular.Count(a =>
                {
                    var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
                    return u != null && ApprovedRequestGuard.IsApprovedRequiredSlot(u, a.Date, a.ShiftLabel, a.ShiftId);
                });
                return Math.Max(day.RequiredTotalCount, approved);
            });

        for (var pass = 0; pass < 10; pass++)
        {
            var regularAssignments = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                .Where(a => !a.IsOnCall)
                .ToList();

            if (regularAssignments.Count <= totalRegularAllowed)
            {
                break;
            }

            var excess = regularAssignments.Count - totalRegularAllowed;
            var unprot = RankForRemoval(solution, constraints, shiftReq, date, regularAssignments)
                .Where(a => !IsProtectedAssignment(constraints, solution, a))
                .ToList();

            var removable = unprot
                .Where(a => !WouldBreakManagerMix(solution, constraints, shiftReq, date, a))
                .Take(excess)
                .ToList();

            if (removable.Count < excess)
            {
                var remainingNeeded = excess - removable.Count;
                var additional = unprot
                    .Where(a => !removable.Contains(a))
                    .Take(remainingNeeded)
                    .ToList();
                removable.AddRange(additional);
            }

            if (removable.Count < excess)
            {
                var remainingNeeded = excess - removable.Count;
                var fallback = regularAssignments
                    .Where(a => !removable.Contains(a))
                    .Where(a =>
                    {
                        var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
                        if (u != null && ApprovedRequestGuard.IsApprovedRequiredSlot(u, a.Date, a.ShiftLabel, a.ShiftId))
                            return false;
                        if (u != null && IsCoupledShiftOnDate(solution, u, a.Date, a.ShiftLabel))
                            return false;
                        return true;
                    })
                    .Take(remainingNeeded)
                    .ToList();
                removable.AddRange(fallback);
            }

            if (removable.Count == 0)
            {
                break;
            }

            foreach (var assignment in removable)
            {
                solution.UnlockSkeletonAssignment(assignment.UserId, assignment.ShiftId, assignment.Date);
                solution.RemoveAssignment(assignment.UserId, assignment.ShiftId, assignment.Date, force: true);
            }
        }
    }

    private static bool WouldBreakManagerMix(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SaShiftAssignment assignment)
    {
        if (!ShiftManagerRules.IsApplicable(constraints) || assignment.IsOnCall || !ShiftManagerRules.RequiresAnyManager(shiftReq, constraints))
        {
            return false;
        }

        var remainingAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
            .Where(a => !a.IsOnCall && a.UserId != assignment.UserId)
            .Select(a => constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))
            .Where(u => u != null)
            .Cast<UserConstraint>()
            .ToList();

        var (requiredTotal, minLevel1) = ShiftManagerRules.GetRequirement(shiftReq);
        return !ShiftManagerRules.IsSatisfied(remainingAssignees, requiredTotal, minLevel1);
    }

    private static List<SaShiftAssignment> GetSpecialtyAssignments(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        int specialtyId,
        bool isOnCall) =>
        solution.GetShiftAssignments(shiftReq.ShiftId, date)
            .Where(a => a.IsOnCall == isOnCall)
            .Where(a =>
            {
                var userSpecialty = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)?.SpecialtyId ?? 0;
                return userSpecialty == specialtyId ||
                       (shiftReq.SpecialtyRequirements.Count == 1 && userSpecialty <= 0);
            })
            .ToList();

    private static IEnumerable<SaShiftAssignment> RankForRemoval(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        IReadOnlyList<SaShiftAssignment> assignments)
    {
        return assignments
            .Select(a =>
            {
                var user = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId);
                var labelCount = user == null
                    ? 0
                    : solution.GetUserAllAssignments(user.UserId)
                        .Count(x => x.ShiftLabel == a.ShiftLabel && !x.IsOnCall);
                var nightSurplus = 0;
                if (user != null &&
                    a.ShiftLabel == ShiftLabel.Night)
                {
                    var maxAllowed = NightQuotaEligibility.GetMaxAllowedTotal(user);
                    if (maxAllowed != int.MaxValue)
                    {
                        nightSurplus = labelCount - maxAllowed;
                    }
                }

                var dayShiftSurplus = 0;
                if (user != null &&
                    (a.ShiftLabel == ShiftLabel.Morning || a.ShiftLabel == ShiftLabel.Evening))
                {
                    var maxAllowed = DayShiftQuotaEligibility.GetMaxAllowedTotal(user, a.ShiftLabel);
                    if (maxAllowed != int.MaxValue)
                    {
                        dayShiftSurplus = labelCount - maxAllowed;
                    }
                }

                var otSurplus = 0.0;
                var nonConsentOt = false;
                if (user != null && user.IncludedInProductivityPlan && user.ProductivityRequiredHours.HasValue)
                {
                    var worked = OvertimeBalanceGuard.CalculateHours(solution, user, constraints);
                    var ot = worked - (double)user.ProductivityRequiredHours.Value;
                    if (!user.OvertimeConsent && ot > 0)
                    {
                        nonConsentOt = true;
                    }
                    otSurplus = Math.Max(0.0, ot);
                }

                var breaksMix = WouldBreakManagerMix(solution, constraints, shiftReq, date, a);

                return (Assignment: a, BreaksMix: breaksMix, NonConsentOt: nonConsentOt, OtSurplus: otSurplus, NightSurplus: nightSurplus, DayShiftSurplus: dayShiftSurplus, LabelCount: labelCount, Protected: IsProtectedAssignment(constraints, solution, a));
            })
            .OrderBy(x => x.BreaksMix ? 1 : 0)
            .ThenBy(x => x.Protected ? 1 : 0)
            .ThenByDescending(x => x.NonConsentOt ? 1 : 0)
            .ThenByDescending(x => x.OtSurplus)
            .ThenByDescending(x => x.DayShiftSurplus)
            .ThenByDescending(x => x.NightSurplus)
            .ThenByDescending(x => x.LabelCount)
            .ThenByDescending(x => x.Assignment.Date)
            .Select(x => x.Assignment);
    }

    private static bool IsProtectedAssignment(
        ShiftConstraints constraints,
        ShiftSolution solution,
        SaShiftAssignment assignment)
    {

        var user = constraints.UserConstraints.FirstOrDefault(u => u.UserId == assignment.UserId);
        if (user == null)
        {
            return false;
        }

        if (ApprovedRequestGuard.IsApprovedRequiredSlot(
            user, assignment.Date, assignment.ShiftLabel, assignment.ShiftId))
        {
            return true;
        }

        if (IsCoupledShiftOnDate(solution, user, assignment.Date, assignment.ShiftLabel))
        {
            return true;
        }

        if (assignment.ShiftLabel == ShiftLabel.Night)
        {
            if (user.ExactNightShiftCount.HasValue)
            {
                var userNights = solution.GetUserAllAssignments(user.UserId)
                    .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall);
                if (userNights <= user.ExactNightShiftCount.Value)
                {
                    return true;
                }
            }

            if (user.ExactHolidayWeekendNightShiftCount.HasValue && constraints.IsHolidayWeekendNight(assignment.Date))
            {
                var userHolNights = solution.GetUserAllAssignments(user.UserId)
                    .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall && constraints.IsHolidayWeekendNight(a.Date));
                if (userHolNights <= user.ExactHolidayWeekendNightShiftCount.Value)
                {
                    return true;
                }
            }
        }
        else if (assignment.ShiftLabel == ShiftLabel.Morning && user.ExactMorningShiftCount.HasValue)
        {
            var userMornings = solution.GetUserAllAssignments(user.UserId)
                .Count(a => a.ShiftLabel == ShiftLabel.Morning && !a.IsOnCall);
            if (userMornings <= user.ExactMorningShiftCount.Value)
            {
                return true;
            }
        }
        else if (assignment.ShiftLabel == ShiftLabel.Evening && user.ExactEveningShiftCount.HasValue)
        {
            var userEvenings = solution.GetUserAllAssignments(user.UserId)
                .Count(a => a.ShiftLabel == ShiftLabel.Evening && !a.IsOnCall);
            if (userEvenings <= user.ExactEveningShiftCount.Value)
            {
                return true;
            }
        }

        return false;
    }

    public static bool IsCoupledShiftOnDate(ShiftSolution solution, UserConstraint user, DateTime date, ShiftLabel label)
    {
        var dayLabels = solution.GetUserAssignments(user.UserId, date).Select(x => x.ShiftLabel).ToList();
        if (UserWeeklyPatternRules.IsDateCoupledAssignment(user, dayLabels, label, date, 2))
        {
            return true;
        }
        if (!user.HasCoupledShiftRules) return false;
        if (label == ShiftLabel.Morning)
        {
            if ((user.MorningRequiresEvening || user.EveningRequiresMorning) && dayLabels.Contains(ShiftLabel.Evening)) return true;
            if ((user.MorningRequiresNight || user.NightRequiresMorning) && dayLabels.Contains(ShiftLabel.Night)) return true;
        }
        else if (label == ShiftLabel.Evening)
        {
            if ((user.MorningRequiresEvening || user.EveningRequiresMorning) && dayLabels.Contains(ShiftLabel.Morning)) return true;
        }
        else if (label == ShiftLabel.Night)
        {
            if ((user.MorningRequiresNight || user.NightRequiresMorning) && dayLabels.Contains(ShiftLabel.Morning)) return true;
        }
        return false;
    }

    /// <summary>
    /// اگر کاربری درخواست ON برای این روز/شیفت دارد ولی هنوز انتساب نگرفته، Coverage خودکار جای او را پر نکند.
    /// </summary>
    private static bool HasUnmetRequiredSlotForShift(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SpecialtyRequirement specialtyReq) =>
        constraints.UserConstraints
            .Where(u => u.IsActive && u.SpecialtyId == specialtyReq.SpecialtyId)
            .Any(u => u.RequiredShiftSlots.Any(s =>
                s.Date.Date == date.Date &&
                s.ShiftLabel == shiftReq.ShiftLabel &&
                (!s.ShiftId.HasValue || s.ShiftId.Value == shiftReq.ShiftId) &&
                !solution.GetShiftAssignments(shiftReq.ShiftId, date)
                    .Any(a => a.UserId == u.UserId && !a.IsOnCall)));

    private static void FillSpecialty(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SpecialtyRequirement specialtyReq,
        bool reserveUnmetOnSlots,
        bool allowEmergencyRelaxation = false,
        bool allowAlternatingRelaxation = false)
    {
        var day = specialtyReq.ForDate(date, constraints.IsHoliday(date));
        var needed = day.RequiredTotalCount;
        if (needed <= 0)
        {
            return;
        }

        if (reserveUnmetOnSlots
            && HasUnmetRequiredSlotForShift(solution, constraints, shiftReq, date, specialtyReq))
        {
            return;
        }

        var current = solution.GetShiftAssignments(shiftReq.ShiftId, date)
            .Count(a => !a.IsOnCall &&
                        constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)?.SpecialtyId
                        == specialtyReq.SpecialtyId);

        var missing = needed - current;
        if (missing <= 0)
        {
            return;
        }

        var candidates = constraints.UserConstraints
            .Where(u => u.IsActive && u.SpecialtyId == specialtyReq.SpecialtyId)
            .Where(u => u.ShiftType != ShiftTypes.FixedShift)
            .Where(u => ShiftEligibilityResolver.MayTakeLabelOnDate(u, shiftReq.ShiftLabel, date))
            .Where(u => IsEligibleForCoverageFill(solution, constraints, u, shiftReq.ShiftLabel, date, allowEmergencyRelaxation))
            .Where(u => !u.UnavailableDates.Any(d => d.Date == date.Date))
            .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == shiftReq.ShiftLabel))
            .Where(u => !solution.HasAssignment(u.UserId, shiftReq.ShiftId, date))
            .Where(u => CanAcceptShift(solution, constraints, u, date, shiftReq.ShiftLabel, allowEmergencyRelaxation))
            .OrderBy(u => CoveragePriority(solution, constraints, u, date, shiftReq.ShiftLabel))
            .ThenBy(u => solution.GetUserAllAssignments(u.UserId).Count)
            .ToList();

        var requiresManager = ShiftManagerRules.RequiresAnyManager(shiftReq);
        var (reqTot, reqL1) = requiresManager ? ShiftManagerRules.GetRequirement(shiftReq) : (0, 0);

        foreach (var user in candidates)
        {
            if (missing <= 0)
            {
                break;
            }

            // در صورتی که شیفت به مسئول نیاز دارد و اسلات‌های باقیمانده بحرانی هستند، ابتدا فقط افراد واجد صلاحیت مدیریتی اختصاص یابند
            if (requiresManager)
            {
                var currentAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                    .Where(a => !a.IsOnCall)
                    .Select(a => constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId))
                    .Where(x => x != null)
                    .Cast<UserConstraint>()
                    .ToList();
                var missL1 = Math.Max(0, reqL1 - currentAssignees.Count(ShiftManagerRules.IsLevel1));
                var missTot = Math.Max(0, reqTot - currentAssignees.Count(ShiftManagerRules.IsManager));

                if (missing <= missL1 && !ShiftManagerRules.IsLevel1(user))
                {
                    continue;
                }
                if (missing <= missTot && !ShiftManagerRules.IsManager(user))
                {
                    continue;
                }
            }

            // ممکن است صبح/عصر با قوانین روزانه تداخل داشته باشد — دوباره چک
            if (!CanAcceptShift(solution, constraints, user, date, shiftReq.ShiftLabel, allowEmergencyRelaxation))
            {
                continue;
            }

            solution.AddAssignment(user.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: false);
            missing--;
        }

        if (missing > 0)
        {
            TryFillBySameDayShiftSwap(solution, constraints, shiftReq, date, specialtyReq, ref missing, allowEmergencyRelaxation);
        }

        if (missing > 0)
        {
            TryFillByRelievingAdjacentWorkDay(solution, constraints, shiftReq, date, specialtyReq, ref missing, allowEmergencyRelaxation);
        }

        // فاز تکمیلی: در صورتی که علی‌رغم جستجو در روزهای مجاور، پرسنل مدیریتی در دسترس نبود،
        // جهت جلوگیری از خالی ماندن ظرفیت فیزیکی شیفت، از هر پرسنل واجد صلاحیت عمومی استفاده شود
        if (missing > 0)
        {
            foreach (var user in candidates)
            {
                if (missing <= 0) break;
                if (!solution.HasAssignment(user.UserId, shiftReq.ShiftId, date) && CanAcceptShift(solution, constraints, user, date, shiftReq.ShiftLabel, allowSoftRuleRelaxation: allowEmergencyRelaxation))
                {
                    solution.AddAssignment(user.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: false);
                    missing--;
                }
            }
        }

        if (missing > 0)
        {
            // فاز نهایی تسکین اضطراری: تلاش مجدد با جابجایی روزهای مجاور در حالت اضطراری (بدون قفل نقش مدیریتی جهت تضمین ۱۰۰٪ ظرفیت فیزیکی)
            TryFillByRelievingAdjacentWorkDay(solution, constraints, shiftReq, date, specialtyReq, ref missing, allowEmergencyRelaxation: true);
        }
    }

    /// <summary>
    /// جبران کسری از طریق جابجایی درون‌روزی:
    /// اگر شیفت فعلی (مثلاً عصر) کسری دارد، بررسی می‌کند آیا فردی در شیفت دیگر همان روز (مثلاً صبح)
    /// می‌تواند به این شیفت منتقل شود و جای او در شیفت قبلی با پرسنل آزاد دیگری پر شود.
    /// </summary>
    private static void TryFillBySameDayShiftSwap(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SpecialtyRequirement specialtyReq,
        ref int missing,
        bool allowEmergencyRelaxation = false)
    {
        if (missing <= 0) return;

        // فقط بین شیفت‌های روزانه (صبح و عصر) جابجایی انجام می‌شود؛ شیفت شب استراحت‌های ۱۲ ساعته متفاوتی دارد
        if (shiftReq.ShiftLabel != ShiftLabel.Morning && shiftReq.ShiftLabel != ShiftLabel.Evening)
        {
            return;
        }

        var otherLabel = shiftReq.ShiftLabel == ShiftLabel.Evening ? ShiftLabel.Morning : ShiftLabel.Evening;
        var otherShiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == otherLabel);
        if (otherShiftReq == null) return;

        var otherAssignments = solution.GetShiftAssignments(otherShiftReq.ShiftId, date)
            .Where(a => !a.IsOnCall)
            .Where(a => constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)?.SpecialtyId == specialtyReq.SpecialtyId)
            .ToList();

        foreach (var asg in otherAssignments)
        {
            if (missing <= 0) break;

            var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == asg.UserId);
            if (u == null) continue;

            // پرسنل دارای درخواست تأییدشده یا حضور اجباری نباید جابجا شوند
            if (ApprovedRequestGuard.IsApprovedRequiredSlot(u, asg.Date, asg.ShiftLabel, asg.ShiftId)
                || u.RequiredPresenceDates.Any(d => d.Date == asg.Date.Date))
            {
                continue;
            }

            // بررسی صلاحیت کاربر u برای رفتن به shiftReq.ShiftLabel
            if (!ShiftEligibilityResolver.MayTakeLabelOnDate(u, shiftReq.ShiftLabel, date)
                || !IsEligibleForCoverageFill(solution, constraints, u, shiftReq.ShiftLabel, date, allowEmergencyRelaxation)
                || u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == shiftReq.ShiftLabel))
            {
                continue;
            }

            // بررسی دهنده (Donor) v برای پر کردن جای خالی u در otherLabel
            var donors = constraints.UserConstraints
                .Where(v => v.UserId != u.UserId && v.IsActive && v.SpecialtyId == specialtyReq.SpecialtyId)
                .Where(v => ShiftEligibilityResolver.MayTakeLabelOnDate(v, otherLabel, date))
                .Where(v => IsEligibleForCoverageFill(solution, constraints, v, otherLabel, date, allowEmergencyRelaxation))
                .Where(v => !v.UnavailableDates.Any(d => d.Date == date.Date))
                .Where(v => !v.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == otherLabel))
                .Where(v => !solution.HasAssignment(v.UserId, otherShiftReq.ShiftId, date))
                .OrderBy(v => solution.GetUserAllAssignments(v.UserId).Count)
                .ToList();

            foreach (var v in donors)
            {
                // شبیه‌سازی جابجایی
                var backup = solution.Clone();
                var isSkel = solution.IsLockedSkeleton(u.UserId, asg.ShiftId, asg.Date);
                if (isSkel)
                {
                    solution.UnlockSkeletonAssignment(u.UserId, asg.ShiftId, asg.Date);
                }
                solution.RemoveAssignment(u.UserId, asg.ShiftId, asg.Date, force: true);

                // بررسی آیا v می‌تواند otherLabel را در date بپذیرد
                if (!CanAcceptShift(solution, constraints, v, date, otherLabel))
                {
                    RestoreFromBackup(solution, backup);
                    continue;
                }

                // بررسی آیا u می‌تواند shiftReq.ShiftLabel را در date بپذیرد (با توجه به اینکه شیفت قبلی‌اش برداشته شده)
                if (!CanAcceptShift(solution, constraints, u, date, shiftReq.ShiftLabel))
                {
                    RestoreFromBackup(solution, backup);
                    continue;
                }

                // اعمال v روی otherLabel
                solution.AddAssignment(v.UserId, otherShiftReq.ShiftId, date, otherLabel, isOnCall: false, isSkeleton: isSkel);
                if (isSkel)
                {
                    SkeletonAssignmentGuard.LockSlotManagerAssignments(solution, constraints, otherShiftReq, asg.Date);
                }

                // اعمال u روی shiftReq
                solution.AddAssignment(u.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: false);

                // بررسی صحت ترکیب مسئول در هر دو شیفت در صورت الزام
                if (ShiftManagerRules.RequiresAnyManager(otherShiftReq))
                {
                    var (reqTotOther, reqL1Other) = ShiftManagerRules.GetRequirement(otherShiftReq);
                    var assignees = solution.GetShiftAssignments(otherShiftReq.ShiftId, date)
                        .Where(a => !a.IsOnCall)
                        .Select(a => constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId))
                        .Where(x => x != null)
                        .ToList();
                    if (assignees.Count(ShiftManagerRules.IsLevel1) < reqL1Other || assignees.Count(ShiftManagerRules.IsManager) < reqTotOther)
                    {
                        RestoreFromBackup(solution, backup);
                        continue;
                    }
                }

                missing--;
                break; // جایگزینی موفق برای این اسلات، به سراغ بعدی
            }
        }
    }

    private static void TryFillByRelievingAdjacentWorkDay(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date,
        SpecialtyRequirement specialtyReq,
        ref int missing,
        bool allowEmergencyRelaxation = false)
    {
        if (missing <= 0) return;

        var requiresManager = ShiftManagerRules.RequiresAnyManager(shiftReq);
        var (reqTotal, reqL1) = requiresManager ? ShiftManagerRules.GetRequirement(shiftReq) : (0, 0);
        var missingCount = missing;

        var potentialUsers = constraints.UserConstraints
            .Where(u => u.IsActive && u.SpecialtyId == specialtyReq.SpecialtyId)
            .Where(u => ShiftEligibilityResolver.MayTakeLabelOnDate(u, shiftReq.ShiftLabel, date))
            .Where(u => IsEligibleForCoverageFill(solution, constraints, u, shiftReq.ShiftLabel, date, allowEmergencyRelaxation))
            .Where(u => !u.UnavailableDates.Any(d => d.Date == date.Date))
            .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == shiftReq.ShiftLabel))
            .Where(u => !solution.HasAssignment(u.UserId, shiftReq.ShiftId, date))
            .Where(u =>
            {
                var existing = solution.GetUserAssignments(u.UserId, date).Select(a => a.ShiftLabel).ToList();
                var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
                    ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
                    : 2;
                var approvedCount = u.RequiredShiftSlots.Count(s => s.Date.Date == date.Date);
                var effectiveMax = Math.Max(maxPerDay, approvedCount);
                if (!DailyAssignmentRules.CanAddShift(existing, shiftReq.ShiftLabel, effectiveMax, constraints.HardRules.ForbidDuplicateDailyAssignments))
                    return false;
                if (!ShiftEligibilityResolver.IsAssignmentAllowed(u, existing, shiftReq.ShiftLabel, effectiveMax, constraints.HardRules.ForbidDuplicateDailyAssignments, date, constraints.StartDate))
                    return false;
                return true;
            })
            .OrderBy(u =>
            {
                if (requiresManager)
                {
                    var currentAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                        .Where(a => !a.IsOnCall)
                        .Select(a => constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId))
                        .Where(x => x != null)
                        .Cast<UserConstraint>()
                        .ToList();
                    var missL1 = Math.Max(0, reqL1 - currentAssignees.Count(ShiftManagerRules.IsLevel1));
                    var missTot = Math.Max(0, reqTotal - currentAssignees.Count(ShiftManagerRules.IsManager));

                    if (missingCount <= missL1 && ShiftManagerRules.IsLevel1(u)) return -30000;
                    if (missingCount <= missTot && ShiftManagerRules.IsManager(u)) return -15000;
                }
                return CoveragePriority(solution, constraints, u, date, shiftReq.ShiftLabel);
            })
            .ThenBy(u => solution.GetUserAllAssignments(u.UserId).Count)
            .ToList();

        foreach (var u in potentialUsers)
        {
            if (missing <= 0) break;

            var maxOffset = allowEmergencyRelaxation
                ? Math.Max(6, u.MaxConsecutiveShifts + 3)
                : Math.Max(3, u.MaxConsecutiveShifts);
            var candidateDates = new List<DateTime>();
            var userWorkDates = MaxConsecutiveWorkdayRules.GetWorkDates(solution, u.UserId);

            // اولویت ۱: روزهایی از توالی متوالی قبل از تاریخ هدف که کاربر واقعاً در آن‌ها شیفت دارد
            for (var offset = 1; offset <= maxOffset; offset++)
            {
                var p = date.AddDays(-offset);
                if (userWorkDates.Contains(p)) candidateDates.Add(p);
            }

            // اولویت ۲: روزهایی از توالی متوالی بعد از تاریخ هدف که کاربر واقعاً در آن‌ها شیفت دارد
            for (var offset = 1; offset <= maxOffset; offset++)
            {
                var n = date.AddDays(offset);
                if (userWorkDates.Contains(n)) candidateDates.Add(n);
            }

            // اولویت ۳: سایر روزهای مجاور تا سقف بازه
            for (var offset = 1; offset <= maxOffset; offset++)
            {
                var p = date.AddDays(-offset);
                if (!candidateDates.Contains(p)) candidateDates.Add(p);
                var n = date.AddDays(offset);
                if (!candidateDates.Contains(n)) candidateDates.Add(n);
            }

            foreach (var adjDate in candidateDates)
            {
                if (missing <= 0) break;

                var uAsgs = solution.GetUserAssignments(u.UserId, adjDate).Where(a => !a.IsOnCall).ToList();
                foreach (var asg in uAsgs)
                {
                    if (missing <= 0) break;

                    if (ApprovedRequestGuard.IsApprovedRequiredSlot(u, asg.Date, asg.ShiftLabel, asg.ShiftId)
                        || u.RequiredPresenceDates.Any(d => d.Date == asg.Date.Date))
                    {
                        continue;
                    }

                    var targetShiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftId == asg.ShiftId);
                    if (targetShiftReq == null) continue;

                    var donors = constraints.UserConstraints
                        .Where(v => v.UserId != u.UserId && v.IsActive && v.SpecialtyId == specialtyReq.SpecialtyId)
                        .Where(v => ShiftEligibilityResolver.MayTakeLabelOnDate(v, asg.ShiftLabel, asg.Date))
                        .Where(v => IsEligibleForCoverageFill(solution, constraints, v, asg.ShiftLabel, asg.Date, allowEmergencyRelaxation))
                        .Where(v => !v.UnavailableDates.Any(d => d.Date == asg.Date.Date))
                        .Where(v => !v.UnavailableShiftSlots.Any(s => s.Date.Date == asg.Date.Date && s.ShiftLabel == asg.ShiftLabel))
                        .Where(v => !solution.HasAssignment(v.UserId, asg.ShiftId, asg.Date))
                        .Where(v => CanAcceptShift(solution, constraints, v, asg.Date, asg.ShiftLabel, allowSoftRuleRelaxation: allowEmergencyRelaxation))
                        .OrderBy(v => solution.GetUserAllAssignments(v.UserId).Count)
                        .ToList();

                    foreach (var v in donors)
                    {
                        if (ShiftManagerRules.RequiresAnyManager(targetShiftReq))
                        {
                            var (targetReqTotal, targetReqL1) = ShiftManagerRules.GetRequirement(targetShiftReq);
                            var currentAssignees = solution.GetShiftAssignments(asg.ShiftId, asg.Date)
                                .Where(a => !a.IsOnCall && a.UserId != u.UserId)
                                .Select(a => constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId))
                                .Where(x => x != null)
                                .ToList();
                            currentAssignees.Add(v);
                            if (currentAssignees.Count(ShiftManagerRules.IsLevel1) < targetReqL1
                                || currentAssignees.Count(ShiftManagerRules.IsManager) < targetReqTotal)
                            {
                                continue;
                            }
                        }

                        var backup = solution.Clone();
                        var isSkel = solution.IsLockedSkeleton(u.UserId, asg.ShiftId, asg.Date);
                        if (isSkel)
                        {
                            solution.UnlockSkeletonAssignment(u.UserId, asg.ShiftId, asg.Date);
                        }
                        solution.RemoveAssignment(u.UserId, asg.ShiftId, asg.Date, force: true);
                        solution.AddAssignment(v.UserId, asg.ShiftId, asg.Date, asg.ShiftLabel, isOnCall: false, isSkeleton: isSkel);
                        if (isSkel)
                        {
                            SkeletonAssignmentGuard.LockSlotManagerAssignments(solution, constraints, targetShiftReq, asg.Date);
                        }

                        if (CanAcceptShift(solution, constraints, u, date, shiftReq.ShiftLabel, allowSoftRuleRelaxation: allowEmergencyRelaxation))
                        {
                            // بررسی الزامات مسئول شیفت بر روی تاریخ هدف در صورت نیاز
                            if (requiresManager)
                            {
                                var currentAssigneesOnTarget = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                                    .Where(a => !a.IsOnCall)
                                    .Select(a => constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId))
                                    .Where(x => x != null)
                                    .Cast<UserConstraint>()
                                    .ToList();
                                var missL1 = Math.Max(0, reqL1 - currentAssigneesOnTarget.Count(ShiftManagerRules.IsLevel1));
                                var missTot = Math.Max(0, reqTotal - currentAssigneesOnTarget.Count(ShiftManagerRules.IsManager));

                                if (!allowEmergencyRelaxation)
                                {
                                    if (missing <= missL1 && !ShiftManagerRules.IsLevel1(u))
                                    {
                                        RestoreFromBackup(solution, backup);
                                        continue;
                                    }
                                    if (missing <= missTot && !ShiftManagerRules.IsManager(u))
                                    {
                                        RestoreFromBackup(solution, backup);
                                        continue;
                                    }
                                }
                            }

                            solution.AddAssignment(u.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: false);
                            missing--;
                            break; // با موفقیت پر شد، حلقه donors پایان یابد
                        }

                        RestoreFromBackup(solution, backup);
                    }
                }
            }
        }
    }

    private static void RestoreFromBackup(ShiftSolution solution, ShiftSolution backup)
    {
        solution.Assignments.Clear();
        foreach (var a in backup.Assignments.Values)
        {
            solution.AddAssignment(a.UserId, a.ShiftId, a.Date, a.ShiftLabel, a.IsOnCall, a.IsSkeleton);
        }
        solution.LockedSkeletonAssignments.Clear();
        foreach (var l in backup.LockedSkeletonAssignments)
        {
            solution.LockedSkeletonAssignments.Add(l);
        }
        solution.SyncSkeletonFlagsFromLockSet();
    }

    private static int CoveragePriority(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime date,
        ShiftLabel label)
    {
        var score = 0;

        if (user.IsWeeklyAlternatingActive && user.FirstWeekShiftLabel.HasValue &&
            (label == ShiftLabel.Morning || label == ShiftLabel.Evening))
        {
            var refStart = constraints.StartDate != default ? constraints.StartDate : WeeklyAlternatingShiftService.GetPersianMonthStart(date);
            var allowed = WeeklyAlternatingShiftService.GetAllowedDayShiftForDate(date, refStart, user.FirstWeekShiftLabel.Value);
            if (label == allowed)
            {
                score -= 5_000;
            }
            else
            {
                score += 5_000;
            }
        }

        var shiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == label);
        if (shiftReq != null && ShiftManagerRules.RequiresAnyManager(shiftReq))
        {
            var assignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                .Where(a => !a.IsOnCall)
                .Select(a => constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))
                .Where(u => u != null)
                .Cast<UserConstraint>()
                .ToList();
            var (requiredTotal, minLevel1) = ShiftManagerRules.GetRequirement(shiftReq);
            if (!ShiftManagerRules.IsSatisfied(assignees, requiredTotal, minLevel1))
            {
                if (ShiftManagerRules.IsLevel1(user))
                {
                    score -= 20_000;
                }
                else if (ShiftManagerRules.IsManager(user))
                {
                    score -= 8_000;
                }
            }
            else if (constraints.ShiftRequirements.Any(ShiftManagerRules.RequiresAnyManager))
            {
                if (ShiftManagerRules.IsLevel1(user))
                {
                    score += 15_000;
                }
                else if (ShiftManagerRules.IsManager(user))
                {
                    score += 8_000;
                }
            }
        }
        else if (constraints.ShiftRequirements.Any(ShiftManagerRules.RequiresAnyManager))
        {
            // شیفت جاری (مثلاً صبح) نیازمند مسئول نیست ولی دپارتمان شیفت‌های نیازمند مسئول (عصر/شب) دارد
            // مسئولین نباید روی این شیفت هدر روند تا برای عصر/شب آزاد بمانند
            if (ShiftManagerRules.IsLevel1(user))
            {
                score += 15_000;
            }
            else if (ShiftManagerRules.IsManager(user))
            {
                score += 8_000;
            }
        }

        // کسری سهمیه شب اولویت مطلق برای شب
        if (label == ShiftLabel.Night)
        {
            var nights = solution.GetUserAllAssignments(user.UserId)
                .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall);
            if (user.ExactNightShiftCount.HasValue && nights < user.ExactNightShiftCount.Value)
            {
                score -= 5000 + (user.ExactNightShiftCount.Value - nights) * 100;
            }

            if (user.ExactHolidayWeekendNightShiftCount.HasValue && constraints.IsHolidayWeekendNight(date))
            {
                var holiday = solution.GetUserAllAssignments(user.UserId)
                    .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall &&
                                constraints.IsHolidayWeekendNight(a.Date));
                if (holiday < user.ExactHolidayWeekendNightShiftCount.Value)
                {
                    score -= 8000;
                }
            }
        }
        else
        {
            // کسری سهمیه صبح/عصر
            var totalLabel = solution.GetUserAllAssignments(user.UserId)
                .Count(a => a.ShiftLabel == label && !a.IsOnCall);
            var exact = label == ShiftLabel.Morning ? user.ExactMorningShiftCount : user.ExactEveningShiftCount;
            if (exact.HasValue && totalLabel < exact.Value)
            {
                score -= 5000 + (exact.Value - totalLabel) * 100;
            }

            if (constraints.IsHoliday(date))
            {
                var holidayExact = label == ShiftLabel.Morning
                    ? user.ExactHolidayMorningShiftCount
                    : user.ExactHolidayEveningShiftCount;
                if (holidayExact.HasValue)
                {
                    var holidayCount = DayShiftQuotaEligibility.CountHolidayLabel(
                        solution, constraints, user.UserId, label);
                    if (holidayCount < holidayExact.Value)
                    {
                        score -= 8000;
                    }
                }
            }

            // تعادل peer برای صبح/عصر — فقط به‌عنوان اولویت نرم داخل پوشش اجباری
            score += totalLabel * 10;

            // اولویت کسری موظفی و اضافه کاری: کسی که هنوز به موظفی نرسیده زودتر شیفت پوشش بگیرد
            // پرسنلی که OvertimeConsent ندارند و موظفی‌شان پر شده یا پرسنلی که از سقف ۸۰ ساعت گذشته‌اند، اولویت بسیار پایینی دارند
            if (user.IncludedInProductivityPlan && user.ProductivityRequiredHours is > 0)
            {
                var worked = OvertimeBalanceGuard.CalculateHours(solution, user, constraints);
                var req = (double)user.ProductivityRequiredHours.Value;
                var ot = worked - req;

                if (!user.OvertimeConsent && ot >= 0)
                {
                    score += 25_000 + (int)(ot * 100);
                }
                else if (ot >= user.MaxMonthlyOvertimeHours)
                {
                    score += 50_000 + (int)((ot - user.MaxMonthlyOvertimeHours) * 200);
                }
                else
                {
                    if (constraints.EnableOvertimeDistributionBySeniority && constraints.OvertimePreferenceType == 1 && ot >= 0)
                    {
                        score += 25_000 + (int)(ot * 100) + user.ExperienceYears * 2000;
                    }
                    else
                    {
                        var seniorityFactor = 1.0;
                        if (constraints.EnableOvertimeDistributionBySeniority && constraints.OvertimePreferenceType != 2)
                        {
                            var weight = ShiftSeniorityDistributionGuard.ResolveOvertimeWeight(
                                user.ExperienceYears,
                                constraints.OvertimePreferenceType,
                                constraints.OvertimeSeniorityDistributionSlope);
                            seniorityFactor = Math.Max(0.2, weight);
                        }
                        score += (int)((ot * 30) / seniorityFactor);
                    }
                }
            }

            if (constraints.IsHoliday(date))
            {
                score += HolidayMorningEveningFairnessGuard.CountHolidayLabel(
                    solution, constraints, user.UserId, label) * 40;
            }

            var workDates = solution.GetUserAllAssignments(user.UserId)
                .Where(a => !a.IsOnCall)
                .Select(a => a.Date.Date)
                .ToHashSet();
            if (!workDates.Contains(date.Date))
            {
                var run = 1;
                var c = date.Date.AddDays(-1);
                while (workDates.Contains(c))
                {
                    run++;
                    c = c.AddDays(-1);
                }

                c = date.Date.AddDays(1);
                while (workDates.Contains(c))
                {
                    run++;
                    c = c.AddDays(1);
                }

                score += run * 3;
            }
        }

        if (user.ShiftType == ShiftTypes.FixedShift)
        {
            score += 1000;
        }

        return score;
    }

    internal static bool CanAcceptShift(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime date,
        ShiftLabel label,
        bool allowSoftRuleRelaxation = false)
    {
        if (user.UnavailableDates.Any(d => d.Date == date.Date)
            || user.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == label))
        {
            return false;
        }

        // بررسی مجوز نوع شیفت با آگاهی از تاریخ:
        // کاربر فقط در صورتی می‌تواند این نوع شیفت را بگیرد که یا مجوز کلی داشته باشد
        // یا درخواست تأییدشده دقیقاً برای همین تاریخ و نوع شیفت داشته باشد.
        var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
            ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;
        var approvedCount = user.RequiredShiftSlots.Count(s => s.Date.Date == date.Date);
        var effectiveMax = Math.Max(maxPerDay, approvedCount);
        var existing = solution.GetUserAssignments(user.UserId, date).Select(a => a.ShiftLabel).ToList();
        var requiredCoupled = user.GetRequiredCoupledShift(label);
        if (requiredCoupled.HasValue && !existing.Contains(requiredCoupled.Value))
        {
            var partnerShift = constraints.ShiftRequirements.FirstOrDefault(r => r.ShiftLabel == requiredCoupled.Value);
            var isHoliday = constraints.IsHoliday(date);
            var hasPartnerCap = partnerShift != null &&
                (partnerShift.SpecialtyRequirements == null ||
                 partnerShift.SpecialtyRequirements.Count == 0 ||
                 partnerShift.SpecialtyRequirements.Any(sr =>
                     (sr.SpecialtyId == user.SpecialtyId || partnerShift.SpecialtyRequirements.Count == 1) &&
                     sr.ForDate(date, isHoliday).RequiredTotalCount > 0));
            if (!hasPartnerCap ||
                user.UnavailableDates.Any(d => d.Date == date.Date) ||
                user.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == requiredCoupled.Value))
            {
                return false;
            }
        }

        var trialLabels = existing.Append(label).Distinct().ToList();
        if (user.CanBypassMaxShiftsPerDay(trialLabels, date) && effectiveMax < 2)
        {
            effectiveMax = 2;
        }

        if (!ShiftEligibilityResolver.IsAssignmentAllowed(
                user,
                existing,
                label,
                effectiveMax,
                constraints.HardRules.ForbidDuplicateDailyAssignments,
                date))
        {
            return false;
        }

        // عمداً سقف هفته اینجا اعمال نمی‌شود — پوشش ظرفیت اجباری است؛ سقف روزهای کاری متوالی اعمال می‌شود.
        if (!DailyAssignmentRules.CanAddShift(
                existing,
                label,
                effectiveMax,
                constraints.HardRules.ForbidDuplicateDailyAssignments))
        {
            return false;
        }

        if (AdjacentShiftRestRules.WouldConflict(
                solution.GetUserAllAssignments(user.UserId), date, label, constraints))
        {
            return false;
        }

        if (MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(solution, constraints, user, date))
        {
            return false;
        }

        if (label == ShiftLabel.Night && user.MinDaysBetweenNightShifts > 0 && !allowSoftRuleRelaxation)
        {
            foreach (var n in solution.GetUserAllAssignments(user.UserId)
                         .Where(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall))
            {
                if (Math.Abs((date.Date - n.Date.Date).Days) <= user.MinDaysBetweenNightShifts)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static bool IsEligibleForCoverageFill(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftLabel label,
        DateTime date,
        bool allowQuotaRelaxation = false)
    {
        if (HolidayQuotaRules.IsHolidayShiftForbidden(user, constraints, date, label))
        {
            return false;
        }

        if (allowQuotaRelaxation)
        {
            return true;
        }

        return label switch
        {
            ShiftLabel.Night => NightQuotaEligibility.CanAssignInCoverageFill(
                solution, constraints, user, date)
                && ComboShiftQuotaEligibility.CanAssignInCoverageFill(
                    solution, constraints, user, ShiftLabel.Night, date),
            ShiftLabel.Morning or ShiftLabel.Evening => DayShiftQuotaEligibility.CanAssignInCoverageFill(
                solution, constraints, user, label, date)
                && ComboShiftQuotaEligibility.CanAssignInCoverageFill(
                    solution, constraints, user, label, date),
            _ => ComboShiftQuotaEligibility.CanAssignInCoverageFill(
                solution, constraints, user, label, date)
        };
    }
}
