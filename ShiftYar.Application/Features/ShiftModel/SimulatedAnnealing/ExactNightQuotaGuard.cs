using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;

/// <summary>
/// تضمین حداقل تعداد شیفت شب (و شب‌های تعطیل/آخرهفته) و توزیع یکنواخت آن‌ها در طول بازه.
/// اگر ظرفیت روز پر باشد، شب را از کاربری که هنوز بالای حداقل خودش است می‌گیرد.
/// وقتی مجموع سهمیه‌ها = ظرفیت ماه، با زنجیرهٔ دو مرحله‌ای و پاک‌کردن تداخل عصر/صبح فردا جابه‌جا می‌کند.
/// </summary>
public static class ExactNightQuotaGuard
{
    public static Action<string>? LogAction { get; set; }
    private static void Log(string msg) => LogAction?.Invoke(msg);

    public static void Enforce(ShiftSolution solution, ShiftConstraints constraints)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        if (nightShift == null)
        {
            return;
        }

        // اول کسری‌های شدیدتر (شب تعطیل، سپس کل)، بعد سهمیه‌های کوچک‌تر تا روی صندلی‌های کمیاب گیر نکنند
        for (var pass = 0; pass < 6; pass++)
        {
            var deficits = OrderUsersByDeficit(solution, constraints).ToList();
            if (deficits.Count == 0) break;
            foreach (var user in deficits)
            {
                EnforceForUser(solution, constraints, user, nightShift);
            }
        }

        OptimizeSpread(solution, constraints);

        // پخش ممکن است جای خالی برای کسری باقی‌مانده باز کند — یک دور نهایی جبران
        for (var pass = 0; pass < 4; pass++)
        {
            var deficitUsers = OrderUsersByDeficit(solution, constraints).ToList();
            if (deficitUsers.Count == 0)
            {
                break;
            }

            foreach (var user in deficitUsers)
            {
                EnforceForUser(solution, constraints, user, nightShift);
                if (HasNightQuotaDeficit(solution, user))
                {
                    if (!TrySatisfyDeficitViaOpenSlotBridge(solution, constraints, user, nightShift))
                    {
                        TryClaimViaSurplusRotation(solution, constraints, user, nightShift);
                    }
                }
            }
        }

        // وقتی مجموع سهمیه = ظرفیت ماه است، رزرو شب تعطیل نباید مانع تکمیل حداقل کل شود
        ForceFillRemainingTotalIgnoringHolidayReservation(solution, constraints, nightShift);
    }

    public static void OptimizeSpread(ShiftSolution solution, ShiftConstraints constraints)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftYar.Domain.Enums.ShiftModel.ShiftEnums.ShiftLabel.Night);
        if (nightShift == null) return;

        var clearedDaySlots = new List<(int ShiftId, DateTime Date, int SpecialtyId)>();
        for (var pass = 0; pass < 8; pass++)
        {
            var candidateUsers = constraints.UserConstraints
                .Where(u => u.IsActive && u.ShiftType != ShiftTypes.FixedShift)
                .Where(u => GetNights(solution, u.UserId).Count >= 2)
                .OrderByDescending(u => CalculateSpreadPenalty(
                    GetNights(solution, u.UserId).Select(a => a.Date).ToList(),
                    constraints.StartDate,
                    constraints.EndDate))
                .ToList();

            var improvedAny = false;
            foreach (var user in candidateUsers)
            {
                var beforePen = CalculateSpreadPenalty(
                    GetNights(solution, user.UserId).Select(a => a.Date).ToList(),
                    constraints.StartDate,
                    constraints.EndDate);

                ImproveNightSpread(solution, constraints, user, nightShift, clearedDaySlots);

                var afterPen = CalculateSpreadPenalty(
                    GetNights(solution, user.UserId).Select(a => a.Date).ToList(),
                    constraints.StartDate,
                    constraints.EndDate);

                if (afterPen < beforePen - 0.5)
                {
                    improvedAny = true;
                }
            }

            if (!improvedAny)
            {
                break;
            }
        }

        if (clearedDaySlots.Count > 0)
        {
            RefillClearedDaySlots(solution, constraints, clearedDaySlots);
        }
    }

    private static void RefillClearedDaySlots(
        ShiftSolution solution,
        ShiftConstraints constraints,
        List<(int ShiftId, DateTime Date, int SpecialtyId)> clearedDaySlots)
        => RefillClearedDaySlotsTracking(solution, constraints, clearedDaySlots, null);

    private static void RefillClearedDaySlotsTracking(
        ShiftSolution solution,
        ShiftConstraints constraints,
        List<(int ShiftId, DateTime Date, int SpecialtyId)> clearedDaySlots,
        List<SaShiftAssignment>? addedAssignments)
    {
        foreach (var slot in clearedDaySlots.Distinct())
        {
            var shiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftId == slot.ShiftId);
            if (shiftReq == null)
            {
                continue;
            }

            var specReq = shiftReq.SpecialtyRequirements.FirstOrDefault(s => s.SpecialtyId == slot.SpecialtyId);
            if (specReq == null)
            {
                continue;
            }

            var isHoliday = constraints.IsHoliday(slot.Date);
            var reqCount = specReq.ForDate(slot.Date, isHoliday).RequiredTotalCount;
            var totalReqCount = shiftReq.SpecialtyRequirements.Sum(s => s.ForDate(slot.Date, isHoliday).RequiredTotalCount);

            while (true)
            {
                var currentAll = solution.GetShiftAssignments(slot.ShiftId, slot.Date).Count(a => !a.IsOnCall);
                var currentSpec = solution.GetShiftAssignments(slot.ShiftId, slot.Date)
                    .Count(a => !a.IsOnCall && GetSpecialty(constraints, a.UserId) == slot.SpecialtyId);

                if (currentSpec >= reqCount || currentAll >= totalReqCount)
                {
                    break;
                }

                var candidate = constraints.UserConstraints
                    .Where(u => u.IsActive && u.ShiftType != ShiftTypes.FixedShift && u.SpecialtyId == slot.SpecialtyId)
                    .Where(u => !solution.HasAssignment(u.UserId, slot.ShiftId, slot.Date))
                    .Where(u => ShiftCoverageGuard.CanAcceptShift(solution, constraints, u, slot.Date, shiftReq.ShiftLabel))
                    .OrderBy(u => solution.GetUserAllAssignments(u.UserId).Count(a => !a.IsOnCall))
                    .FirstOrDefault();

                if (candidate == null)
                {
                    break;
                }

                solution.AddAssignment(candidate.UserId, slot.ShiftId, slot.Date, shiftReq.ShiftLabel, isOnCall: false);
                addedAssignments?.Add(new SaShiftAssignment
                {
                    UserId = candidate.UserId,
                    ShiftId = slot.ShiftId,
                    Date = slot.Date,
                    ShiftLabel = shiftReq.ShiftLabel,
                    IsOnCall = false
                });
            }
        }
    }

    /// <summary>
    /// آخرین تلاش برای تکمیل حداقل سهمیه شب — با اولویت سخت بالاتر از سقف روزهای کاری متوالی.
    /// </summary>
    public static void EnforceMandatoryMinimums(ShiftSolution solution, ShiftConstraints constraints)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        if (nightShift == null)
        {
            return;
        }

        for (var pass = 0; pass < 10; pass++)
        {
            var deficits = OrderUsersByDeficit(solution, constraints).ToList();
            if (deficits.Count == 0)
            {
                break;
            }

            foreach (var user in deficits)
            {
                EnforceForUser(solution, constraints, user, nightShift);
                if (HasNightQuotaDeficit(solution, user))
                {
                    if (!TrySatisfyDeficitViaOpenSlotBridge(solution, constraints, user, nightShift))
                    {
                        TryClaimViaSurplusRotation(solution, constraints, user, nightShift);
                    }
                }
            }

            ForceFillRemainingTotalIgnoringHolidayReservation(solution, constraints, nightShift);
        }
    }

    private static bool HasNightQuotaDeficit(ShiftSolution solution, UserConstraint user) =>
        user.ExactNightShiftCount.HasValue
        && CountNights(solution, user.UserId) < user.ExactNightShiftCount.Value;

    /// <summary>
    /// آخرین مرحله: تکمیل اجباری حداقل سهمیه با جابجایی زنجیره‌ای (حتی وقتی ظرفیت ماه پر است).
    /// </summary>
    public static void ForceSatisfyAllDeficits(ShiftSolution solution, ShiftConstraints constraints)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        if (nightShift == null)
        {
            return;
        }

        FillAllVacantNightSlots(solution, constraints, nightShift);

        var stalePasses = 0;
        for (var pass = 0; pass < 10 && stalePasses < 2; pass++)
        {
            var deficits = OrderUsersByDeficit(solution, constraints).ToList();
            if (deficits.Count == 0) break;
            if (deficits.Count == 0)
            {
                return;
            }

            var allowCriticalDonor = pass % 2 == 1;
            var progress = false;
            foreach (var user in deficits)
            {
                var needed = user.ExactNightShiftCount!.Value - CountNights(solution, user.UserId);
                for (var i = 0; i < needed; i++)
                {
                    if (TryMandatoryAddOneNight(solution, constraints, user, nightShift, allowCriticalDonor))
                    {
                        progress = true;
                    }
                    else if (TrySatisfyDeficitViaOpenSlotBridge(solution, constraints, user, nightShift))
                    {
                        progress = true;
                    }
                    else if (TryClaimViaSurplusRotation(solution, constraints, user, nightShift))
                    {
                        progress = true;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            if (!progress)
            {
                stalePasses++;
            }
            else
            {
                stalePasses = 0;
            }
        }
    }

    /// <summary>
    /// جابجایی سراسری بین کسری/مازاد وقتی ظرفیت ماه پر است — شامل اهداکنندهٔ مسئول بحرانی.
    /// </summary>
    public static void GlobalRebalanceNightQuotas(ShiftSolution solution, ShiftConstraints constraints)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        if (nightShift == null)
        {
            return;
        }

        FillAllVacantNightSlots(solution, constraints, nightShift);

        for (var pass = 0; pass < 4; pass++)
        {
            var deficits = OrderUsersByDeficit(solution, constraints).ToList();
            if (deficits.Count == 0)
            {
                return;
            }

            var progress = false;
            foreach (var receiver in deficits)
            {
                if (TryMandatoryAddOneNight(solution, constraints, receiver, nightShift, allowCriticalDonor: true))
                {
                    progress = true;
                    continue;
                }

                if (TrySatisfyDeficitViaOpenSlotBridge(solution, constraints, receiver, nightShift))
                {
                    progress = true;
                    continue;
                }

                if (TryClaimViaSurplusRotation(solution, constraints, receiver, nightShift))
                {
                    progress = true;
                }
            }

            if (!progress)
            {
                return;
            }
        }
    }

    private static bool TryMandatoryAddOneNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        bool allowCriticalDonor = false)
    {
        var existingDates = GetNights(solution, user.UserId).Select(a => a.Date.Date).ToList();
        var minGap = ResolveNightSpacingGap(constraints, user);
        var openCapacityDates = AllCandidateDates(constraints, holidayOnly: false)
            .Where(d => HasSpecialtyCapacity(solution, constraints, nightShift, d, user.SpecialtyId))
            .OrderByDescending(d => existingDates.Any() ? existingDates.Min(e => Math.Abs((e - d).Days)) : 0)
            .ToList();

        var candidates = openCapacityDates
            .Concat(PickSpreadDates(
                AllCandidateDates(constraints, holidayOnly: false).ToList(),
                existingDates,
                needed: Math.Max(8, (user.ExactNightShiftCount ?? 8) * 2),
                minGap))
            .Concat(AllCandidateDates(constraints, holidayOnly: false))
            .Distinct()
            .ToList();

        if (ShiftManagerRules.IsLevel1(user))
        {
            candidates = candidates
                .OrderBy(d => solution.GetShiftAssignments(nightShift.ShiftId, d)
                    .Count(a => !a.IsOnCall && ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))))
                .ThenByDescending(d => existingDates.Any() ? existingDates.Min(e => Math.Abs((e - d).Days)) : 0)
                .ToList();
        }
        else if (ShiftManagerRules.IsManager(user))
        {
            candidates = candidates
                .OrderBy(d =>
                {
                    var assignees = solution.GetShiftAssignments(nightShift.ShiftId, d).Where(a => !a.IsOnCall).ToList();
                    var mgrCount = assignees.Count(a => ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)));
                    return mgrCount == 1 ? 0 : mgrCount == 0 ? 1 : 2;
                })
                .ThenByDescending(d => existingDates.Any() ? existingDates.Min(e => Math.Abs((e - d).Days)) : 0)
                .ToList();
        }
        else
        {
            candidates = candidates
                .OrderBy(d =>
                {
                    var assignees = solution.GetShiftAssignments(nightShift.ShiftId, d).Where(a => !a.IsOnCall).ToList();
                    var mgrCount = assignees.Count(a => ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)));
                    return mgrCount >= 2 ? 0 : 1;
                })
                .ThenByDescending(d => existingDates.Any() ? existingDates.Min(e => Math.Abs((e - d).Days)) : 0)
                .ToList();
        }

        foreach (var date in candidates)
        {
            if (TryClaimNightDirectOrFromDonor(solution, constraints, user, nightShift, date, allowCriticalDonor))
            {
                return true;
            }
        }

        return false;
    }

    private static List<SaShiftAssignment> Snapshot3DayWindow(ShiftSolution solution, int userId, DateTime centerDate) =>
        solution.GetUserAllAssignments(userId)
            .Where(a => Math.Abs((a.Date.Date - centerDate.Date).Days) <= 1 && !a.IsOnCall)
            .ToList();

    private static void Rollback3DayWindow(ShiftSolution solution, int userId, DateTime centerDate, List<SaShiftAssignment> snapshot)
    {
        foreach (var cur in solution.GetUserAllAssignments(userId).Where(a => Math.Abs((a.Date.Date - centerDate.Date).Days) <= 1 && !a.IsOnCall).ToList())
        {
            solution.UnlockSkeletonAssignment(userId, cur.ShiftId, cur.Date);
            solution.RemoveAssignment(userId, cur.ShiftId, cur.Date, force: true);
        }
        foreach (var orig in snapshot)
        {
            solution.AddAssignment(userId, orig.ShiftId, orig.Date, orig.ShiftLabel, orig.IsOnCall, isSkeleton: orig.IsSkeleton);
        }
    }

    private static bool TryClaimNightDirectOrFromDonor(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime date,
        bool allowCriticalDonor)
    {
        var minGap = ResolveNightSpacingGap(constraints, user);
        if (ViolatesNightSpacing(solution, constraints, user, date, minGap))
        {
            return false;
        }

        if (!IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, date, holidayOnly: false)
            || !CanAcceptNightAfterClearing(solution, constraints, user, nightShift, date))
        {
            return false;
        }

        var receiverBefore = CountNights(solution, user.UserId);

        // ۱) اسلات خالی
        if (HasSpecialtyCapacity(solution, constraints, nightShift, date, user.SpecialtyId))
        {
            var userSnapshot = Snapshot3DayWindow(solution, user.UserId, date);

            ClearConflictingForNight(solution, constraints, user, date);
            AddNightSafely(solution, constraints, user, nightShift, date);

            var restOk = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(user.UserId), constraints.HardRules);
            var runOk = !constraints.HardRules.EnforceMaxConsecutiveShifts
                || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, user.UserId) <= user.MaxConsecutiveShifts;
            var mixOk = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date);
            var countOk = CountNights(solution, user.UserId) > receiverBefore;
            var noOverCap = !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints);

            if (restOk && runOk && mixOk && countOk && noOverCap)
            {
                return true;
            }

            // بازگرداندن دقیق پنجره ۳ روزه (Delta undo)
            solution.RemoveAssignment(user.UserId, nightShift.ShiftId, date, force: true);
            Rollback3DayWindow(solution, user.UserId, date, userSnapshot);
            return false;
        }

        // ۲) اهداکننده دارای مازاد
        var donorAssignment = FindMandatoryDonor(solution, constraints, nightShift, date, user.UserId, visitedUsers: null, allowCriticalDonor);
        if (donorAssignment != null)
        {
            var donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == donorAssignment.UserId);
            if (donor != null)
            {
                var donorMin = donor.ExactNightShiftCount;
                var donorWasSkeleton = donorAssignment.IsSkeleton;

                var userSnapshot = Snapshot3DayWindow(solution, user.UserId, date);

                solution.UnlockSkeletonAssignment(donorAssignment.UserId, donorAssignment.ShiftId, donorAssignment.Date);
                solution.RemoveAssignment(donorAssignment.UserId, donorAssignment.ShiftId, donorAssignment.Date, force: true);

                ClearConflictingForNight(solution, constraints, user, date);
                AddNightSafely(solution, constraints, user, nightShift, date);

                var donorOk = !donorMin.HasValue || CountNights(solution, donor.UserId) >= donorMin.Value;
                var restOk = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(user.UserId), constraints.HardRules);
                var runOk = !constraints.HardRules.EnforceMaxConsecutiveShifts
                    || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, user.UserId) <= user.MaxConsecutiveShifts;
                var mixOk = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date);
                var countOk = CountNights(solution, user.UserId) > receiverBefore;
                var noOverCap = !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints);

                if (donorOk && restOk && runOk && mixOk && countOk && noOverCap)
                {
                    return true;
                }

                // بازگرداندن دقیق پنجره ۳ روزه (Delta undo)
                solution.RemoveAssignment(user.UserId, nightShift.ShiftId, date, force: true);
                Rollback3DayWindow(solution, user.UserId, date, userSnapshot);
                solution.AddAssignment(donor.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false, isSkeleton: donorWasSkeleton);
            }
        }

        return false;
    }

    /// <summary>
    /// صندلی‌های خالی شیفت شب (تاریخ‌هایی با کمتر از ظرفیت مصوب) را پر می‌کند.
    /// اولویت با کاربران دارای کسری سهمیه است؛ در نبود آن‌ها، هر کاربری که قیود سخت را نقض نکند
    /// اضافه می‌شود تا مازاد موقت ایجاد کرده و مجموع شب‌های ماه کامل شود.
    /// </summary>
    public static bool FillAllVacantNightSlots(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift)
    {
        var totalDeficit = constraints.UserConstraints
            .Where(u => u.HasExactNightQuota)
            .Sum(u => Math.Max(0, u.ExactNightShiftCount!.Value - CountNights(solution, u.UserId)));

        if (totalDeficit <= 0)
        {
            return false;
        }

        var anyAdded = false;
        var dates = AllCandidateDates(constraints, holidayOnly: false).ToList();

        foreach (var vacantDate in dates)
        {
            if (totalDeficit <= 0) break;

            var specialtyReq = nightShift.SpecialtyRequirements.FirstOrDefault();
            var day = specialtyReq?.ForDate(vacantDate, constraints.IsHoliday(vacantDate));
            var reqCount = day?.RequiredTotalCount ?? 4;

            var currentAssignees = solution.GetShiftAssignments(nightShift.ShiftId, vacantDate)
                .Count(a => !a.IsOnCall);

            var openSlots = reqCount - currentAssignees;
            if (openSlots <= 0)
            {
                continue;
            }

            for (var s = 0; s < openSlots && totalDeficit > 0; s++)
            {
                var candidateUsers = constraints.UserConstraints
                    .Where(u => u.IsActive && ShiftEligibilityResolver.MayEverTakeLabel(u, ShiftLabel.Night) && HasNightQuotaDeficit(solution, u))
                    .OrderByDescending(u => ShiftManagerRules.IsLevel1(u) ? 2 : ShiftManagerRules.IsManager(u) ? 1 : 0)
                    .ThenBy(u => CountNights(solution, u.UserId))
                    .ToList();

                var slotFilled = false;
                foreach (var user in candidateUsers)
                {
                    if (solution.HasAssignment(user.UserId, nightShift.ShiftId, vacantDate))
                    {
                        continue;
                    }

                    if (!HasSpecialtyCapacity(solution, constraints, nightShift, vacantDate, user.SpecialtyId))
                    {
                        continue;
                    }

                    if (user.UnavailableDates.Any(d => d.Date == vacantDate.Date)
                        || user.UnavailableShiftSlots.Any(slot => slot.Date.Date == vacantDate.Date && slot.ShiftLabel == ShiftLabel.Night))
                    {
                        continue;
                    }

                    var minGap = ResolveNightSpacingGap(constraints, user);
                    if (ViolatesNightSpacing(solution, constraints, user, vacantDate, minGap))
                    {
                        continue;
                    }

                    if (!IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, vacantDate, holidayOnly: false)
                        || !CanAcceptNightAfterClearing(solution, constraints, user, nightShift, vacantDate))
                    {
                        continue;
                    }

                    var userSnapshot = Snapshot3DayWindow(solution, user.UserId, vacantDate);
                    var mixBefore = IsSlotManagerMixSatisfied(solution, constraints, nightShift, vacantDate);

                    ClearConflictingForNight(solution, constraints, user, vacantDate);
                    AddNightSafely(solution, constraints, user, nightShift, vacantDate);

                    var restOk = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(user.UserId), constraints.HardRules);
                    var runOk = !constraints.HardRules.EnforceMaxConsecutiveShifts
                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, user.UserId) <= user.MaxConsecutiveShifts;
                    var mixOk = IsSlotManagerMixSatisfied(solution, constraints, nightShift, vacantDate) || !mixBefore;
                    var noOverCap = !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints);

                    if (restOk && runOk && mixOk && noOverCap)
                    {
                        slotFilled = true;
                        anyAdded = true;
                        totalDeficit--;
                        break;
                    }

                    // بازگرداندن تغییرات (Delta undo)
                    solution.RemoveAssignment(user.UserId, nightShift.ShiftId, vacantDate, force: true);
                    Rollback3DayWindow(solution, user.UserId, vacantDate, userSnapshot);
                }

                if (!slotFilled)
                {
                    break;
                }
            }
        }

        return anyAdded;
    }

    /// <summary>
    /// شب مازاد یک کاربر دیگر را — با جابجایی ۱ یا ۲ مرحله‌ای مستقیم — به گیرنده منتقل می‌کند.
    /// بدون ایجاد کلون‌های سنگین در حافظه (از Delta Undo استفاده می‌شود).
    /// </summary>
    private static bool TryClaimViaSurplusRotation(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint receiver,
        ShiftRequirement nightShift)
    {
        var receiverBefore = CountNights(solution, receiver.UserId);
        var receiverMinGap = ResolveNightSpacingGap(constraints, receiver);

        foreach (var (donor, night) in EnumerateSurplusNights(solution, constraints, excludeUserId: receiver.UserId))
        {
            var date = night.Date.Date;

            // ۱) تلاش برای انتقال مستقیم شب مازاد به گیرنده (1-hop)
            if (!ViolatesNightSpacing(solution, constraints, receiver, date, receiverMinGap)
                && HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, receiver.SpecialtyId, donor.UserId)
                && IsPersonallyFeasibleNightDate(solution, constraints, receiver, nightShift, date, holidayOnly: false)
                && CanAcceptNightAfterClearing(solution, constraints, receiver, nightShift, date))
            {
                var donorWasSkeleton = night.IsSkeleton;
                var recSnapshot = Snapshot3DayWindow(solution, receiver.UserId, date);

                solution.UnlockSkeletonAssignment(donor.UserId, night.ShiftId, night.Date);
                solution.RemoveAssignment(donor.UserId, night.ShiftId, night.Date, force: true);

                ClearConflictingForNight(solution, constraints, receiver, date);
                AddNightSafely(solution, constraints, receiver, nightShift, date);

                if (CountNights(solution, receiver.UserId) > receiverBefore)
                {
                    var donorMin = donor.ExactNightShiftCount;
                    var donorOk = !donorMin.HasValue || CountNights(solution, donor.UserId) >= donorMin.Value;

                    var restRec = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(receiver.UserId), constraints.HardRules);
                    var runRec = !constraints.HardRules.EnforceMaxConsecutiveShifts
                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, receiver.UserId) <= receiver.MaxConsecutiveShifts;
                    var spRec = !ViolatesNightSpacing(solution, constraints, receiver, date, receiverMinGap);

                    if (donorOk && restRec && runRec && spRec && IsSlotManagerMixSatisfied(solution, constraints, nightShift, date)
                        && !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints))
                    {
                        return true;
                    }
                }

                // Delta undo
                solution.RemoveAssignment(receiver.UserId, nightShift.ShiftId, date, force: true);
                Rollback3DayWindow(solution, receiver.UserId, date, recSnapshot);
                solution.AddAssignment(donor.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false, isSkeleton: donorWasSkeleton);
            }

            // ۲) اگر گیرنده مستقیماً نتوانست شب مازاد را بگیرد، از چرخش ۲ مرحله‌ای استفاده کن (2-hop):
            // donor (date) -> intermediate (date), intermediate (date2) -> receiver (date2)
            foreach (var intermediate in constraints.UserConstraints.Where(u => u.IsActive && u.UserId != donor.UserId && u.UserId != receiver.UserId))
            {
                var intMinGap = ResolveNightSpacingGap(constraints, intermediate);
                if (ViolatesNightSpacing(solution, constraints, intermediate, date, intMinGap))
                {
                    continue;
                }

                if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, intermediate.SpecialtyId, donor.UserId))
                {
                    continue;
                }

                if (!IsPersonallyFeasibleNightDate(solution, constraints, intermediate, nightShift, date, holidayOnly: false)
                    || !CanAcceptNightAfterClearing(solution, constraints, intermediate, nightShift, date))
                {
                    continue;
                }

                var intermediateNights = GetNights(solution, intermediate.UserId).Select(a => a.Date.Date).ToList();
                foreach (var date2 in intermediateNights)
                {
                    if (date2 == date) continue;

                    var hasIntAsg = solution.TryGetAssignment(intermediate.UserId, nightShift.ShiftId, date2, out var intAsg);
                    if (hasIntAsg && IsProtected(constraints, intermediate.UserId, intAsg))
                    {
                        continue;
                    }

                    if (ViolatesNightSpacing(solution, constraints, receiver, date2, receiverMinGap))
                    {
                        continue;
                    }

                    if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date2, receiver.SpecialtyId, intermediate.UserId))
                    {
                        continue;
                    }

                    if (!IsPersonallyFeasibleNightDate(solution, constraints, receiver, nightShift, date2, holidayOnly: false)
                        || !CanAcceptNightAfterClearing(solution, constraints, receiver, nightShift, date2))
                    {
                        continue;
                    }

                    var donorWasSkeleton = night.IsSkeleton;
                    var intWasSkeleton = intAsg != null && intAsg.IsSkeleton;

                    var intSnapshotDate = Snapshot3DayWindow(solution, intermediate.UserId, date);
                    var intSnapshotDate2 = Snapshot3DayWindow(solution, intermediate.UserId, date2);
                    var recSnapshot = Snapshot3DayWindow(solution, receiver.UserId, date2);

                    solution.UnlockSkeletonAssignment(donor.UserId, night.ShiftId, night.Date);
                    solution.RemoveAssignment(donor.UserId, night.ShiftId, night.Date, force: true);

                    ClearConflictingForNight(solution, constraints, intermediate, date);
                    AddNightSafely(solution, constraints, intermediate, nightShift, date);

                    solution.UnlockSkeletonAssignment(intermediate.UserId, night.ShiftId, date2);
                    solution.RemoveAssignment(intermediate.UserId, night.ShiftId, date2, force: true);

                    ClearConflictingForNight(solution, constraints, receiver, date2);
                    AddNightSafely(solution, constraints, receiver, nightShift, date2);

                    var countOk = CountNights(solution, receiver.UserId) > receiverBefore
                        && CountNights(solution, intermediate.UserId) >= (intermediate.ExactNightShiftCount ?? 0)
                        && CountNights(solution, donor.UserId) >= (donor.ExactNightShiftCount ?? 0);

                    var mix1 = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date);
                    var mix2 = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date2);

                    var spInt = !ViolatesNightSpacing(solution, constraints, intermediate, date, intMinGap);
                    var spRec = !ViolatesNightSpacing(solution, constraints, receiver, date2, receiverMinGap);

                    var restInt = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(intermediate.UserId), constraints.HardRules);
                    var restRec = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(receiver.UserId), constraints.HardRules);

                    var runInt = !constraints.HardRules.EnforceMaxConsecutiveShifts
                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, intermediate.UserId) <= intermediate.MaxConsecutiveShifts;
                    var runRec = !constraints.HardRules.EnforceMaxConsecutiveShifts
                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, receiver.UserId) <= receiver.MaxConsecutiveShifts;

                    if (countOk && mix1 && mix2 && spInt && spRec && restInt && restRec && runInt && runRec
                        && !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints))
                    {
                        return true;
                    }

                    // Delta undo
                    solution.RemoveAssignment(receiver.UserId, nightShift.ShiftId, date2, force: true);
                    solution.RemoveAssignment(intermediate.UserId, nightShift.ShiftId, date, force: true);
                    Rollback3DayWindow(solution, receiver.UserId, date2, recSnapshot);
                    Rollback3DayWindow(solution, intermediate.UserId, date, intSnapshotDate);
                    Rollback3DayWindow(solution, intermediate.UserId, date2, intSnapshotDate2);
                    solution.AddAssignment(donor.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false, isSkeleton: donorWasSkeleton);
                }
            }
        }

        // ۳) اگر چرخش ۱ و ۲ مرحله‌ای مستقیم جواب نداد، از چرخش ۳ مرحله‌ای مستقیم (3-hop) استفاده کن
        if (TryClaim3HopRotation(solution, constraints, receiver, nightShift))
        {
            return true;
        }

        // ۴) زنجیره چرخشی چندمرحله‌ای (Augmenting Path) به عنوان آخرین راهکار
        if (TryClaimViaAugmentingPath(solution, constraints, receiver, nightShift))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// چرخش ۳ مرحله‌ای مستقیم:
    /// donor (date1) -> userX (date1), userX (date2) -> userY (date2), userY (date3) -> receiver (date3)
    /// فوق‌العاده سریع با هرس زودهنگام ترکیب مسئولین و محدودیت‌های سخت.
    /// </summary>
    private static bool TryClaim3HopRotation(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint receiver,
        ShiftRequirement nightShift)
    {
        var receiverBefore = CountNights(solution, receiver.UserId);
        var receiverMinGap = ResolveNightSpacingGap(constraints, receiver);

        var receiverFeasibleDates = GetFeasibleNightDates(constraints, receiver)
            .Where(d => !ViolatesNightSpacing(solution, constraints, receiver, d, receiverMinGap))
            .Where(d => !solution.HasAssignment(receiver.UserId, nightShift.ShiftId, d))
            .Where(d => IsPersonallyFeasibleNightDate(solution, constraints, receiver, nightShift, d, holidayOnly: false))
            .Where(d => CanAcceptNightAfterClearing(solution, constraints, receiver, nightShift, d))
            .ToHashSet();

        if (receiverFeasibleDates.Count == 0)
        {
            return false;
        }

        foreach (var (donor, night) in EnumerateSurplusNights(solution, constraints, excludeUserId: receiver.UserId))
        {
            var date1 = night.Date.Date;

            foreach (var userX in constraints.UserConstraints.Where(u => u.IsActive && u.UserId != donor.UserId && u.UserId != receiver.UserId))
            {
                var xMinGap = ResolveNightSpacingGap(constraints, userX);
                if (ViolatesNightSpacing(solution, constraints, userX, date1, xMinGap))
                {
                    continue;
                }

                if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date1, userX.SpecialtyId, donor.UserId))
                {
                    continue;
                }

                if (!IsPersonallyFeasibleNightDate(solution, constraints, userX, nightShift, date1, holidayOnly: false)
                    || !CanAcceptNightAfterClearing(solution, constraints, userX, nightShift, date1))
                {
                    continue;
                }

                var (reqTotal1, minL1_1) = ShiftManagerRules.GetRequirement(nightShift);
                var asgs1 = solution.GetShiftAssignments(nightShift.ShiftId, date1).Where(a => !a.IsOnCall).ToList();
                var mgrs1 = asgs1.Count(a => a.UserId != donor.UserId && ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)))
                            + (ShiftManagerRules.IsManager(userX) ? 1 : 0);
                var l1_1 = asgs1.Count(a => a.UserId != donor.UserId && ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)))
                           + (ShiftManagerRules.IsLevel1(userX) ? 1 : 0);
                if (mgrs1 < reqTotal1 || l1_1 < minL1_1)
                {
                    continue;
                }

                var xNights = GetNights(solution, userX.UserId).Select(a => a.Date.Date).ToList();
                foreach (var date2 in xNights)
                {
                    if (date2 == date1) continue;

                    var hasXAsg = solution.TryGetAssignment(userX.UserId, nightShift.ShiftId, date2, out var xAsg);
                    if (hasXAsg && IsProtected(constraints, userX.UserId, xAsg))
                    {
                        continue;
                    }

                    var xNightsWithoutDate2 = xNights.Where(d => d != date2).ToList();
                    if (xNightsWithoutDate2.Any(d => Math.Abs((d - date1).Days) <= xMinGap))
                    {
                        continue;
                    }

                    foreach (var userY in constraints.UserConstraints.Where(u => u.IsActive && u.UserId != donor.UserId && u.UserId != receiver.UserId && u.UserId != userX.UserId))
                    {
                        var yMinGap = ResolveNightSpacingGap(constraints, userY);
                        if (ViolatesNightSpacing(solution, constraints, userY, date2, yMinGap))
                        {
                            continue;
                        }

                        if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date2, userY.SpecialtyId, userX.UserId))
                        {
                            continue;
                        }

                        if (!IsPersonallyFeasibleNightDate(solution, constraints, userY, nightShift, date2, holidayOnly: false)
                            || !CanAcceptNightAfterClearing(solution, constraints, userY, nightShift, date2))
                        {
                            continue;
                        }

                        var asgs2 = solution.GetShiftAssignments(nightShift.ShiftId, date2).Where(a => !a.IsOnCall).ToList();
                        var mgrs2 = asgs2.Count(a => a.UserId != userX.UserId && ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)))
                                    + (ShiftManagerRules.IsManager(userY) ? 1 : 0);
                        var l1_2 = asgs2.Count(a => a.UserId != userX.UserId && ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)))
                                   + (ShiftManagerRules.IsLevel1(userY) ? 1 : 0);
                        if (mgrs2 < reqTotal1 || l1_2 < minL1_1)
                        {
                            continue;
                        }

                        var yNights = GetNights(solution, userY.UserId).Select(a => a.Date.Date).ToList();
                        foreach (var date3 in yNights)
                        {
                            if (!receiverFeasibleDates.Contains(date3)) continue;
                            if (date3 == date2 || date3 == date1) continue;

                            var hasYAsg = solution.TryGetAssignment(userY.UserId, nightShift.ShiftId, date3, out var yAsg);
                            if (hasYAsg && IsProtected(constraints, userY.UserId, yAsg))
                            {
                                continue;
                            }

                            var yNightsWithoutDate3 = yNights.Where(d => d != date3).ToList();
                            if (yNightsWithoutDate3.Any(d => Math.Abs((d - date2).Days) <= yMinGap))
                            {
                                continue;
                            }

                            if (ViolatesNightSpacing(solution, constraints, receiver, date3, receiverMinGap))
                            {
                                continue;
                            }

                            if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date3, receiver.SpecialtyId, userY.UserId))
                            {
                                continue;
                            }

                            if (!IsPersonallyFeasibleNightDate(solution, constraints, receiver, nightShift, date3, holidayOnly: false)
                                || !CanAcceptNightAfterClearing(solution, constraints, receiver, nightShift, date3))
                            {
                                continue;
                            }

                            var asgs3 = solution.GetShiftAssignments(nightShift.ShiftId, date3).Where(a => !a.IsOnCall).ToList();
                            var mgrs3 = asgs3.Count(a => a.UserId != userY.UserId && ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)))
                                        + (ShiftManagerRules.IsManager(receiver) ? 1 : 0);
                            var l1_3 = asgs3.Count(a => a.UserId != userY.UserId && ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)))
                                       + (ShiftManagerRules.IsLevel1(receiver) ? 1 : 0);
                            if (mgrs3 < reqTotal1 || l1_3 < minL1_1)
                            {
                                continue;
                            }

                            // Pre-checks passed! Execute 3-way delta swap
                            var donorWasSkeleton = night.IsSkeleton;
                            var xWasSkeleton = xAsg != null && xAsg.IsSkeleton;
                            var yWasSkeleton = yAsg != null && yAsg.IsSkeleton;

                            var xSnap1 = Snapshot3DayWindow(solution, userX.UserId, date1);
                            var xSnap2 = Snapshot3DayWindow(solution, userX.UserId, date2);
                            var ySnap2 = Snapshot3DayWindow(solution, userY.UserId, date2);
                            var ySnap3 = Snapshot3DayWindow(solution, userY.UserId, date3);
                            var recSnap = Snapshot3DayWindow(solution, receiver.UserId, date3);

                            // 1) Donor drops date1, userX takes date1
                            solution.UnlockSkeletonAssignment(donor.UserId, night.ShiftId, date1);
                            solution.RemoveAssignment(donor.UserId, night.ShiftId, date1, force: true);
                            ClearConflictingForNight(solution, constraints, userX, date1);
                            AddNightSafely(solution, constraints, userX, nightShift, date1);

                            // 2) userX drops date2, userY takes date2
                            solution.UnlockSkeletonAssignment(userX.UserId, night.ShiftId, date2);
                            solution.RemoveAssignment(userX.UserId, night.ShiftId, date2, force: true);
                            ClearConflictingForNight(solution, constraints, userY, date2);
                            AddNightSafely(solution, constraints, userY, nightShift, date2);

                            // 3) userY drops date3, receiver takes date3
                            solution.UnlockSkeletonAssignment(userY.UserId, night.ShiftId, date3);
                            solution.RemoveAssignment(userY.UserId, night.ShiftId, date3, force: true);
                            ClearConflictingForNight(solution, constraints, receiver, date3);
                            AddNightSafely(solution, constraints, receiver, nightShift, date3);

                            var countOk = CountNights(solution, receiver.UserId) > receiverBefore
                                && CountNights(solution, userX.UserId) >= (userX.ExactNightShiftCount ?? 0)
                                && CountNights(solution, userY.UserId) >= (userY.ExactNightShiftCount ?? 0)
                                && CountNights(solution, donor.UserId) >= (donor.ExactNightShiftCount ?? 0);

                            var mix1 = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date1);
                            var mix2 = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date2);
                            var mix3 = IsSlotManagerMixSatisfied(solution, constraints, nightShift, date3);

                            var restX = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(userX.UserId), constraints.HardRules);
                            var restY = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(userY.UserId), constraints.HardRules);
                            var restRec = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(receiver.UserId), constraints.HardRules);

                            var runX = !constraints.HardRules.EnforceMaxConsecutiveShifts || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, userX.UserId) <= userX.MaxConsecutiveShifts;
                            var runY = !constraints.HardRules.EnforceMaxConsecutiveShifts || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, userY.UserId) <= userY.MaxConsecutiveShifts;
                            var runRec = !constraints.HardRules.EnforceMaxConsecutiveShifts || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, receiver.UserId) <= receiver.MaxConsecutiveShifts;

                            if (countOk && mix1 && mix2 && mix3 && restX && restY && restRec && runX && runY && runRec
                                && !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints))
                            {
                                return true;
                            }

                            // Delta undo
                            solution.RemoveAssignment(receiver.UserId, nightShift.ShiftId, date3, force: true);
                            solution.RemoveAssignment(userY.UserId, nightShift.ShiftId, date2, force: true);
                            solution.RemoveAssignment(userX.UserId, nightShift.ShiftId, date1, force: true);

                            Rollback3DayWindow(solution, receiver.UserId, date3, recSnap);
                            Rollback3DayWindow(solution, userY.UserId, date3, ySnap3);
                            Rollback3DayWindow(solution, userY.UserId, date2, ySnap2);
                            Rollback3DayWindow(solution, userX.UserId, date2, xSnap2);
                            Rollback3DayWindow(solution, userX.UserId, date1, xSnap1);

                            solution.AddAssignment(userY.UserId, nightShift.ShiftId, date3, ShiftLabel.Night, false, isSkeleton: yWasSkeleton);
                            solution.AddAssignment(userX.UserId, nightShift.ShiftId, date2, ShiftLabel.Night, false, isSkeleton: xWasSkeleton);
                            solution.AddAssignment(donor.UserId, nightShift.ShiftId, date1, ShiftLabel.Night, false, isSkeleton: donorWasSkeleton);
                        }
                    }
                }
            }
        }

        return false;
    }

    /// <summary>
    /// ۳) زنجیره چرخشی چندمرحله‌ای (Multi-hop Augmenting Path با BFS)
    /// برای انتقال شیفت مازاد به گیرنده بدون تغییر در مجموع شیفت‌های شب و بدون نقض ترکیب مسئولین.
    /// </summary>
    private static bool TryClaimViaAugmentingPath(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint receiver,
        ShiftRequirement nightShift)
    {
        var receiverBefore = CountNights(solution, receiver.UserId);
        var receiverMinGap = ResolveNightSpacingGap(constraints, receiver);

        var receiverFeasibleDates = GetFeasibleNightDates(constraints, receiver)
            .Where(d => !ViolatesNightSpacing(solution, constraints, receiver, d, receiverMinGap))
            .Where(d => !solution.HasAssignment(receiver.UserId, nightShift.ShiftId, d))
            .ToHashSet();

        if (receiverFeasibleDates.Count == 0)
        {
            return false;
        }

        foreach (var (donor, night) in EnumerateSurplusNights(solution, constraints, excludeUserId: receiver.UserId))
        {
            var initialDate = night.Date.Date;

            var globalVisited = new HashSet<(DateTime Day, int GiverId)> { (initialDate, donor.UserId) };
            var queue = new Queue<(DateTime Day, int GiverId, List<(int GiverId, DateTime Day, int ReceiverId)> Path, HashSet<DateTime> VisitedDays, HashSet<int> VisitedUsers)>();
            queue.Enqueue((initialDate, donor.UserId, new(), new() { initialDate }, new() { donor.UserId }));

            var iterations = 0;
            while (queue.Count > 0 && ++iterations <= 300)
            {
                var (dayCur, giverId, path, visDays, visUsers) = queue.Dequeue();
                if (path.Count >= 4)
                {
                    continue;
                }

                var dayNightAsgs = solution.GetShiftAssignments(nightShift.ShiftId, dayCur).Where(a => !a.IsOnCall).ToList();
                var (reqTotal, reqL1) = ShiftManagerRules.GetRequirement(nightShift);
                var mgrsWithoutGiver = dayNightAsgs.Count(a => a.UserId != giverId && ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)));
                var l1WithoutGiver = dayNightAsgs.Count(a => a.UserId != giverId && ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)));

                var needMgr = mgrsWithoutGiver < reqTotal;
                var needL1 = l1WithoutGiver < reqL1;

                var candidateUsers = constraints.UserConstraints
                    .Where(u => u.IsActive && u.UserId != giverId && !visUsers.Contains(u.UserId))
                    .Where(u => !needL1 || ShiftManagerRules.IsLevel1(u))
                    .Where(u => !needMgr || ShiftManagerRules.IsManager(u))
                    .OrderBy(u => u.UserId == receiver.UserId ? 0 : 1)
                    .ToList();

                foreach (var cand in candidateUsers)
                {
                    if (solution.HasAssignment(cand.UserId, nightShift.ShiftId, dayCur))
                    {
                        continue;
                    }

                    var candMinGap = ResolveNightSpacingGap(constraints, cand);
                    if (ViolatesNightSpacing(solution, constraints, cand, dayCur, candMinGap))
                    {
                        continue;
                    }

                    if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, dayCur, cand.SpecialtyId, giverId))
                    {
                        continue;
                    }

                    if (!IsPersonallyFeasibleNightDate(solution, constraints, cand, nightShift, dayCur, holidayOnly: false)
                        || !CanAcceptNightAfterClearing(solution, constraints, cand, nightShift, dayCur))
                    {
                        continue;
                    }

                    var newPath = new List<(int GiverId, DateTime Day, int ReceiverId)>(path)
                    {
                        (giverId, dayCur, cand.UserId)
                    };

                    if (cand.UserId == receiver.UserId)
                    {
                        var appliedChanges = new List<(int GiverId, DateTime Day, int ReceiverId, bool GiverWasSkeleton, List<SaShiftAssignment> ReceiverSnapshot)>();
                        var success = true;

                        foreach (var (gId, d, rId) in newPath)
                        {
                            var rUser = constraints.UserConstraints.FirstOrDefault(u => u.UserId == rId);
                            if (rUser == null) { success = false; break; }

                            var gAsg = solution.GetShiftAssignments(nightShift.ShiftId, d).FirstOrDefault(a => a.UserId == gId);
                            var wasSkeleton = gAsg != null && gAsg.IsSkeleton;
                            var rSnap = Snapshot3DayWindow(solution, rId, d);

                            solution.UnlockSkeletonAssignment(gId, nightShift.ShiftId, d);
                            solution.RemoveAssignment(gId, nightShift.ShiftId, d, force: true);
                            ClearConflictingForNight(solution, constraints, rUser, d);
                            AddNightSafely(solution, constraints, rUser, nightShift, d);

                            appliedChanges.Add((gId, d, rId, wasSkeleton, rSnap));
                        }

                        if (success)
                        {
                            var countOk = CountNights(solution, receiver.UserId) > receiverBefore
                                && CountNights(solution, donor.UserId) >= (donor.ExactNightShiftCount ?? 0);

                            var allUsersInPathOk = newPath.Select(p => p.ReceiverId).Concat(new[] { donor.UserId }).Distinct()
                                .All(uid =>
                                {
                                    var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == uid);
                                    if (u == null) return true;
                                    var minN = u.ExactNightShiftCount ?? 0;
                                    var nOk = CountNights(solution, uid) >= minN;
                                    var restOk = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(uid), constraints.HardRules);
                                    var runOk = !constraints.HardRules.EnforceMaxConsecutiveShifts
                                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, uid) <= u.MaxConsecutiveShifts;
                                    return nOk && restOk && runOk;
                                });

                            var allDatesInPathOk = newPath.Select(p => p.Day).Distinct()
                                .All(d => IsSlotManagerMixSatisfied(solution, constraints, nightShift, d));

                            var noOverCap = !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints);

                            if (countOk && allUsersInPathOk && allDatesInPathOk && noOverCap)
                            {
                                return true;
                            }
                        }

                        // Delta Undo: بازگرداندن تغییرات به ترتیب معکوس
                        for (var i = appliedChanges.Count - 1; i >= 0; i--)
                        {
                            var (gId, d, rId, wasSkeleton, rSnap) = appliedChanges[i];
                            solution.RemoveAssignment(rId, nightShift.ShiftId, d, force: true);
                            Rollback3DayWindow(solution, rId, d, rSnap);
                            solution.AddAssignment(gId, nightShift.ShiftId, d, ShiftLabel.Night, isOnCall: false, isSkeleton: wasSkeleton);
                        }
                        continue;
                    }

                    var candNights = GetNights(solution, cand.UserId);
                    foreach (var nextNightAsg in candNights)
                    {
                        var dNext = nextNightAsg.Date.Date;
                        if (visDays.Contains(dNext)) continue;
                        if (IsProtected(constraints, cand.UserId, nextNightAsg)) continue;

                        var newVisDays = new HashSet<DateTime>(visDays) { dNext };
                        var newVisUsers = new HashSet<int>(visUsers) { cand.UserId };
                        queue.Enqueue((dNext, cand.UserId, newPath, newVisDays, newVisUsers));
                    }
                }
            }
        }

        return false;
    }

    private static IEnumerable<(UserConstraint Donor, SaShiftAssignment Night)> EnumerateSurplusNights(
        ShiftSolution solution,
        ShiftConstraints constraints,
        int excludeUserId)
    {
        foreach (var donor in constraints.UserConstraints.Where(u => u.UserId != excludeUserId))
        {
            var nights = GetNights(solution, donor.UserId);
            var min = donor.ExactNightShiftCount ?? 0;
            var surplus = donor.HasExactNightQuota ? nights.Count - min : nights.Count;
            if (surplus <= 0)
            {
                continue;
            }

            var holidayNights = donor.ExactHolidayWeekendNightShiftCount.HasValue
                ? nights.Count(a => constraints.IsHolidayWeekendNight(a.Date))
                : 0;

            foreach (var night in nights
                         .Where(a => !IsProtected(constraints, donor.UserId, a))
                         .OrderByDescending(a => constraints.IsHolidayWeekendNight(a.Date) ? 0 : 1)
                         .ThenByDescending(a => a.Date))
            {
                if (donor.ExactHolidayWeekendNightShiftCount.HasValue
                    && constraints.IsHolidayWeekendNight(night.Date)
                    && holidayNights <= donor.ExactHolidayWeekendNightShiftCount.Value)
                {
                    continue;
                }

                yield return (donor, night);
            }
        }
    }

    public static bool TrySatisfyDeficitViaOpenSlotBridge(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint receiver,
        ShiftRequirement nightShift)
    {
        var receiverBefore = CountNights(solution, receiver.UserId);
        var openDates = AllCandidateDates(constraints, holidayOnly: false)
            .Where(d => constraints.UserConstraints.Any(u => u.IsActive && ShiftEligibilityResolver.MayEverTakeLabel(u, ShiftLabel.Night) && HasSpecialtyCapacity(solution, constraints, nightShift, d, u.SpecialtyId)))
            .ToList();

        if (openDates.Count == 0)
        {
            return false;
        }

        var receiverMinGap = ResolveNightSpacingGap(constraints, receiver);

        foreach (var vacantDate in openDates)
        {
            // ۱) اگر گیرنده مستقیماً می‌تواند صندلی خالی را بگیرد
            if (IsPersonallyFeasibleNightDate(solution, constraints, receiver, nightShift, vacantDate, holidayOnly: false)
                && CanAcceptNightAfterClearing(solution, constraints, receiver, nightShift, vacantDate)
                && !ViolatesNightSpacing(solution, constraints, receiver, vacantDate, receiverMinGap))
            {
                var recSnapshot = Snapshot3DayWindow(solution, receiver.UserId, vacantDate);
                ClearConflictingForNight(solution, constraints, receiver, vacantDate);
                AddNightSafely(solution, constraints, receiver, nightShift, vacantDate);
                if (CountNights(solution, receiver.UserId) > receiverBefore
                    && IsSlotManagerMixSatisfied(solution, constraints, nightShift, vacantDate)
                    && !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints)
                    && !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(receiver.UserId), constraints.HardRules))
                {
                    return true;
                }
                solution.RemoveAssignment(receiver.UserId, nightShift.ShiftId, vacantDate, force: true);
                Rollback3DayWindow(solution, receiver.UserId, vacantDate, recSnapshot);
            }

            // ۲) گیرنده نمی‌تواند مستقیماً صندلی خالی را بگیرد؛ جستجوی کاربر واسط bridge (1-hop bridge)
            foreach (var bridge in constraints.UserConstraints.Where(u => u.IsActive && u.UserId != receiver.UserId))
            {
                if (!ShiftEligibilityResolver.MayEverTakeLabel(bridge, ShiftLabel.Night))
                {
                    continue;
                }

                if (bridge.UnavailableDates.Any(d => d.Date == vacantDate.Date)
                    || bridge.UnavailableShiftSlots.Any(s => s.Date.Date == vacantDate.Date && s.ShiftLabel == ShiftLabel.Night))
                {
                    continue;
                }

                var bridgeMinGap = ResolveNightSpacingGap(constraints, bridge);
                var bridgeNights = GetNights(solution, bridge.UserId).Select(a => a.Date.Date).ToList();

                foreach (var bridgeDate in bridgeNights)
                {
                    if (bridgeDate == vacantDate) continue;

                    // اگر شب مبدأ bridge درخواست تأییدشده است یا برای مسئول بحرانی است، جابجا نشود
                    var hasBridgeAsg = solution.TryGetAssignment(bridge.UserId, nightShift.ShiftId, bridgeDate, out var bridgeAssignment);
                    var isProt = hasBridgeAsg && IsProtected(constraints, bridge.UserId, bridgeAssignment);
                    var isCrit = hasBridgeAsg && ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, bridgeAssignment) && !ShiftManagerRules.IsManager(receiver);

                    if (isProt || isCrit)
                    {
                        continue;
                    }

                    if (receiver.UnavailableDates.Any(d => d.Date == bridgeDate.Date)
                        || receiver.UnavailableShiftSlots.Any(s => s.Date.Date == bridgeDate.Date && s.ShiftLabel == ShiftLabel.Night))
                    {
                        continue;
                    }

                    if (!HasSpecialtyCapacity(solution, constraints, nightShift, vacantDate, bridge.SpecialtyId)
                        || !HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, bridgeDate, receiver.SpecialtyId, bridge.UserId))
                    {
                        continue;
                    }

                    if (!CanAcceptNightAfterClearing(solution, constraints, bridge, nightShift, vacantDate)
                        || !CanAcceptNightAfterClearing(solution, constraints, receiver, nightShift, bridgeDate))
                    {
                        continue;
                    }

                    var bridgeWasSkeleton = bridgeAssignment != null && bridgeAssignment.IsSkeleton;
                    var bridgeSnapshotVacant = Snapshot3DayWindow(solution, bridge.UserId, vacantDate);
                    var bridgeSnapshotBridge = Snapshot3DayWindow(solution, bridge.UserId, bridgeDate);
                    var recSnapshot = Snapshot3DayWindow(solution, receiver.UserId, bridgeDate);

                    // واسط صندلی خالی را می‌گیرد و شب قبلی‌اش را آزاد می‌کند
                    solution.UnlockSkeletonAssignment(bridge.UserId, nightShift.ShiftId, bridgeDate);
                    solution.RemoveAssignment(bridge.UserId, nightShift.ShiftId, bridgeDate, force: true);
                    ClearConflictingForNight(solution, constraints, bridge, vacantDate);
                    AddNightSafely(solution, constraints, bridge, nightShift, vacantDate);

                    // گیرنده شب آزادشدهٔ واسط را می‌گیرد
                    ClearConflictingForNight(solution, constraints, receiver, bridgeDate);
                    AddNightSafely(solution, constraints, receiver, nightShift, bridgeDate);

                    var countOk = CountNights(solution, receiver.UserId) > receiverBefore
                        && CountNights(solution, bridge.UserId) >= (bridge.ExactNightShiftCount ?? 0);
                    var mixVacant = IsSlotManagerMixSatisfied(solution, constraints, nightShift, vacantDate);
                    var mixBridge = IsSlotManagerMixSatisfied(solution, constraints, nightShift, bridgeDate);

                    var spacingBridge = !ViolatesNightSpacing(solution, constraints, bridge, vacantDate, bridgeMinGap);
                    var spacingReceiver = !ViolatesNightSpacing(solution, constraints, receiver, bridgeDate, receiverMinGap);

                    var restBridge = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(bridge.UserId), constraints.HardRules);
                    var restReceiver = !AdjacentShiftRestRules.HasForbiddenAdjacentPair(solution.GetUserAllAssignments(receiver.UserId), constraints.HardRules);

                    var runBridge = !constraints.HardRules.EnforceMaxConsecutiveShifts
                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, bridge.UserId) <= bridge.MaxConsecutiveShifts;
                    var runReceiver = !constraints.HardRules.EnforceMaxConsecutiveShifts
                        || MaxConsecutiveWorkdayRules.GetMaxConsecutiveWorkRun(solution, receiver.UserId) <= receiver.MaxConsecutiveShifts;

                    if (countOk && mixVacant && mixBridge && spacingBridge && spacingReceiver && restBridge && restReceiver && runBridge && runReceiver
                        && !ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints))
                    {
                        return true;
                    }

                    // Delta undo
                    solution.RemoveAssignment(receiver.UserId, nightShift.ShiftId, bridgeDate, force: true);
                    solution.RemoveAssignment(bridge.UserId, nightShift.ShiftId, vacantDate, force: true);
                    Rollback3DayWindow(solution, receiver.UserId, bridgeDate, recSnapshot);
                    Rollback3DayWindow(solution, bridge.UserId, vacantDate, bridgeSnapshotVacant);
                    Rollback3DayWindow(solution, bridge.UserId, bridgeDate, bridgeSnapshotBridge);
                    solution.AddAssignment(bridge.UserId, nightShift.ShiftId, bridgeDate, ShiftLabel.Night, false, isSkeleton: bridgeWasSkeleton);
                }
            }
        }

        return false;
    }

    private static SaShiftAssignment? FindMandatoryDonor(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift,
        DateTime date,
        int receiverUserId,
        HashSet<int> visitedUsers = null,
        bool allowCriticalDonor = false)
    {
        var receiverUser = constraints.UserConstraints.FirstOrDefault(u => u.UserId == receiverUserId);
        var receiverSpecialtyId = receiverUser?.SpecialtyId ?? 0;
        return solution.GetShiftAssignments(nightShift.ShiftId, date)
            .Where(a => !a.IsOnCall && a.UserId != receiverUserId && (visitedUsers == null || !visitedUsers.Contains(a.UserId)))
            .Select(a =>
            {
                var donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId);
                return (Assignment: a, Donor: donor);
            })
            .Where(x => x.Donor != null && HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, receiverSpecialtyId, x.Donor!.UserId))
            .Where(x => !IsProtected(constraints, x.Donor!.UserId, x.Assignment))
            .Where(x =>
            {
                if (ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, x.Assignment))
                {
                    var receiverUser = constraints.UserConstraints.FirstOrDefault(u => u.UserId == receiverUserId);
                    if (receiverUser != null)
                    {
                        var (reqTotal, reqL1) = ShiftManagerRules.GetRequirement(nightShift);
                        var assigneesWithoutDonor = solution.GetShiftAssignments(nightShift.ShiftId, date)
                            .Where(a => !a.IsOnCall && a.UserId != x.Donor!.UserId)
                            .Select(a => constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))
                            .Where(u => u != null)
                            .Cast<UserConstraint>()
                            .ToList();
                        assigneesWithoutDonor.Add(receiverUser);
                        if (ShiftManagerRules.IsSatisfied(assigneesWithoutDonor, reqTotal, reqL1))
                        {
                            return true;
                        }
                    }
                    if (ShiftManagerRules.IsLevel1(x.Donor!) && (receiverUser == null || !ShiftManagerRules.IsLevel1(receiverUser)))
                    {
                        return false;
                    }
                    return allowCriticalDonor;
                }
                return true;
            })
            .OrderBy(x => CanDonateNight(solution, constraints, x.Donor!, x.Assignment) ? 0 : 1)
            .ThenBy(x => x.Donor!.HasExactNightQuota ? 1 : 0)
            .ThenBy(x => DonorPriority(solution, constraints, x.Donor!, x.Assignment, holidayClaim: false))
            .Select(x => x.Assignment)
            .FirstOrDefault();
    }


    /// <summary>جبران فوری سهمیه شب یک کاربر پس از جابجایی برای مسئول شیفت.</summary>
    public static void EnforceExactNightQuotaForUser(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        if (nightShift == null)
        {
            return;
        }

        EnforceForUser(solution, constraints, user, nightShift);
    }

    /// <summary>
    /// آخرین تلاش: اگر سهمیه کل هنوز کامل نشده، رزرو «باقی‌مانده برای تعطیل» را نادیده بگیر
    /// و از زنجیرهٔ دو مرحله‌ای برای جابه‌جایی در ماه پر استفاده کن.
    /// </summary>
    private static void ForceFillRemainingTotalIgnoringHolidayReservation(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            var anyProgress = false;
            foreach (var user in OrderUsersByDeficit(solution, constraints))
            {
                if (!user.ExactNightShiftCount.HasValue)
                {
                    continue;
                }

                var remaining = user.ExactNightShiftCount.Value - CountNights(solution, user.UserId);
                if (remaining <= 0)
                {
                    continue;
                }

                var minGap = ResolveNightSpacingGap(constraints, user);
                var before = CountNights(solution, user.UserId);
                TryFillNights(solution, constraints, user, nightShift, remaining, holidayOnly: false);
                var stillNeed = user.ExactNightShiftCount.Value - CountNights(solution, user.UserId);
                if (stillNeed > 0)
                {
                    ClaimNightsFromDonors(solution, constraints, user, nightShift, stillNeed, holidayOnly: false, minGap, ignoreHolidayReservation: true);
                    stillNeed = user.ExactNightShiftCount.Value - CountNights(solution, user.UserId);
                }

                if (stillNeed > 0)
                {
                    ClaimViaTwoHopChain(solution, constraints, user, nightShift, stillNeed, holidayOnly: false, minGap, ignoreHolidayReservation: true);
                }

                if (CountNights(solution, user.UserId) > before)
                {
                    anyProgress = true;
                }
            }

            if (!anyProgress)
            {
                break;
            }
        }
    }

    public static List<DateTime> GetFeasibleNightDates(ShiftConstraints constraints, UserConstraint user)
    {
        if (!ShiftEligibilityResolver.MayEverTakeLabel(user, ShiftLabel.Night))
        {
            return new List<DateTime>();
        }

        var allDates = AllCandidateDates(constraints, holidayOnly: false).ToList();
        var unavailDates = new HashSet<DateTime>(user.UnavailableDates.Select(d => d.Date));
        var unavailNightSlots = new HashSet<DateTime>(user.UnavailableShiftSlots
            .Where(s => s.ShiftLabel == ShiftLabel.Night)
            .Select(s => s.Date.Date));
        var approvedNonNightSlots = new HashSet<DateTime>(user.RequiredShiftSlots
            .Where(s => s.ShiftLabel != ShiftLabel.Night)
            .Select(s => s.Date.Date));
        var approvedNightDates = new HashSet<DateTime>(user.RequiredShiftSlots
            .Where(s => s.ShiftLabel == ShiftLabel.Night)
            .Select(s => s.Date.Date));

        var allowNightAfterNight = user.ResolveAllowNightShiftAfterNightShift(constraints.HardRules.AllowNightShiftAfterNightShift);
        var allowEveningAfterNight = user.ResolveAllowEveningAfterNightShift(constraints.HardRules.AllowEveningAfterNightShift);

        var feasible = new List<DateTime>();
        for (int i = 0; i < allDates.Count; i++)
        {
            var date = allDates[i].Date;
            if (approvedNightDates.Contains(date))
            {
                feasible.Add(date);
                continue;
            }

            if (unavailDates.Contains(date)) continue;
            if (unavailNightSlots.Contains(date)) continue;
            if (!UserWeeklyPatternRules.IsNightAllowedOnWeekday(user, date)) continue;
            var weeklyRule = UserWeeklyPatternRules.GetMatchingWeeklyDayPattern(user, date);
            if (weeklyRule != null &&
                !UserWeeklyPatternRules.GetPatternLabels(weeklyRule.TargetPattern).Contains(ShiftLabel.Night))
            {
                continue;
            }
            if (approvedNonNightSlots.Contains(date)) continue;

            // Rest rules with approved requests:
            if (i > 0)
            {
                var prevDate = allDates[i - 1].Date;
                if (!allowNightAfterNight && approvedNightDates.Contains(prevDate))
                {
                    continue;
                }
            }

            if (i < allDates.Count - 1)
            {
                var nextDate = allDates[i + 1].Date;
                if (!allowNightAfterNight && approvedNightDates.Contains(nextDate))
                {
                    continue;
                }
                // Morning after night is strictly forbidden
                if (user.RequiredShiftSlots.Any(s => s.Date.Date == nextDate && s.ShiftLabel == ShiftLabel.Morning))
                {
                    continue;
                }
                // Evening after night check
                if (!allowEveningAfterNight && user.RequiredShiftSlots.Any(s => s.Date.Date == nextDate && s.ShiftLabel == ShiftLabel.Evening))
                {
                    continue;
                }
            }

            feasible.Add(date);
        }

        return feasible;
    }

    public static int CalculateNightSlack(ShiftConstraints constraints, UserConstraint user)
    {
        if (!user.ExactNightShiftCount.HasValue)
        {
            return int.MaxValue;
        }

        var totalDays = (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1;
        if (totalDays < user.ExactNightShiftCount.Value)
        {
            return int.MaxValue;
        }

        var feasibleDates = GetFeasibleNightDates(constraints, user);
        return Math.Max(0, feasibleDates.Count - user.ExactNightShiftCount.Value);
    }

    /// <summary>
    /// برای کاربرانی که حاشیه مانورشان صفر است (Slack == 0 یعنی تعداد کل روزهای ممکن دقیقاً برابر سهمیه شب است)،
    /// تمام تاریخ‌های ممکن فوراً به عنوان شب پیش‌انتساب داده می‌شوند تا ظرفیت شب یا فاصله روزهای مجاور توسط دیگران پر نشود.
    /// </summary>
    public static void PreassignZeroSlackNights(ShiftSolution solution, ShiftConstraints constraints)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        if (nightShift == null)
        {
            return;
        }

        var totalDays = (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1;
        foreach (var user in constraints.UserConstraints.Where(u => u.ExactNightShiftCount.HasValue && totalDays >= u.ExactNightShiftCount.Value))
        {
            var feasible = GetFeasibleNightDates(constraints, user);
            if (feasible.Count <= user.ExactNightShiftCount!.Value)
            {
                foreach (var date in feasible)
                {
                    if (!solution.HasAssignment(user.UserId, nightShift.ShiftId, date))
                    {
                        ClearConflictingForNight(solution, constraints, user, date);
                        solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, isOnCall: false);
                    }
                }
            }
        }
    }

    private static IEnumerable<UserConstraint> OrderUsersByDeficit(
        ShiftSolution solution,
        ShiftConstraints constraints)
    {
        return constraints.UserConstraints
            .Where(u => u.HasExactNightQuota || u.ExactHolidayWeekendNightShiftCount.HasValue)
            .Select(u =>
            {
                var nights = GetNights(solution, u.UserId);
                var holiday = nights.Count(a => constraints.IsHolidayWeekendNight(a.Date));
                var holidayDeficit = Math.Max(0, (u.ExactHolidayWeekendNightShiftCount ?? 0) - holiday);
                var totalDeficit = Math.Max(0, (u.ExactNightShiftCount ?? 0) - nights.Count);
                var slack = CalculateNightSlack(constraints, u);
                return (User: u, HolidayDeficit: holidayDeficit, TotalDeficit: totalDeficit, Slack: slack);
            })
            .Where(x => x.HolidayDeficit > 0 || x.TotalDeficit > 0)
            .OrderBy(x => x.Slack)
            .ThenByDescending(x => x.HolidayDeficit)
            .ThenByDescending(x => x.TotalDeficit)
            .ThenBy(x => x.User.ExactNightShiftCount ?? 0)
            .Select(x => x.User);
    }

    private static void EnforceForUser(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift)
    {
        var targetTotal = user.ExactNightShiftCount;
        var targetHoliday = user.ExactHolidayWeekendNightShiftCount;

        var nights = GetNights(solution, user.UserId);
        var holidayNights = nights.Where(a => constraints.IsHolidayWeekendNight(a.Date)).ToList();

        if (targetHoliday.HasValue)
        {
            var holidayNeed = targetHoliday.Value - holidayNights.Count;
            if (holidayNeed > 0)
            {
                // اول تعویض شب عادی↔تعطیل (تعداد کل ثابت می‌ماند)
                var minGap = ResolveNightSpacingGap(constraints, user);
                SwapWeekdayForHoliday(solution, constraints, user, nightShift, holidayNeed, minGap);
                nights = GetNights(solution, user.UserId);
                holidayNights = nights.Where(a => constraints.IsHolidayWeekendNight(a.Date)).ToList();
                holidayNeed = targetHoliday.Value - holidayNights.Count;
            }

            if (holidayNeed > 0)
            {
                // فقط اگر هنوز زیر سقف/حداقل کل هستیم، شب تعطیل اضافه کن — هرگز از ExactNight بالاتر نرو
                var roomForAdd = targetTotal.HasValue
                    ? Math.Max(0, targetTotal.Value - nights.Count)
                    : holidayNeed;
                if (roomForAdd > 0)
                {
                    TryFillNights(solution, constraints, user, nightShift, Math.Min(holidayNeed, roomForAdd), holidayOnly: true);
                    nights = GetNights(solution, user.UserId);
                    holidayNights = nights.Where(a => constraints.IsHolidayWeekendNight(a.Date)).ToList();
                }
            }
        }

        // اگر به‌اشتباه بالای ExactNight رفته‌ایم، مازاد غیرمحافظت‌شده را بردار
        TrimExcessNightsAboveExact(solution, constraints, user);

        nights = GetNights(solution, user.UserId);
        holidayNights = nights.Where(a => constraints.IsHolidayWeekendNight(a.Date)).ToList();

        if (targetTotal.HasValue)
        {
            var remaining = targetTotal.Value - nights.Count;
            if (remaining > 0)
            {
                var stillNeedHoliday = targetHoliday.HasValue
                    ? Math.Max(0, targetHoliday.Value - holidayNights.Count)
                    : 0;
                if (stillNeedHoliday > 0)
                {
                    // فقط در سقف باقی‌ماندهٔ کل
                    TryFillNights(solution, constraints, user, nightShift, Math.Min(stillNeedHoliday, remaining), holidayOnly: true);
                    remaining = targetTotal.Value - CountNights(solution, user.UserId);
                }

                if (remaining > 0)
                {
                    TryFillNights(solution, constraints, user, nightShift, remaining, holidayOnly: false);
                }
            }
        }

        TrimExcessNightsAboveExact(solution, constraints, user);
    }

    /// <summary>
    /// ExactNight حداقل است ولی نباید با افزودن شب تعطیل از آن بیشتر شویم وقتی ماه بدون مازاد ظرفیت است.
    /// شب‌های مازاد غیرمحافظت‌شده حذف می‌شوند (ترجیحاً غیرتعطیل اگر سهمیه تعطیل حفظ شود).
    /// </summary>
    private static void TrimExcessNightsAboveExact(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user)
    {
        var maxTotal = NightQuotaEligibility.GetMaxAllowedTotal(user);
        if (maxTotal == int.MaxValue)
        {
            return;
        }

        var targetHoliday = user.ExactHolidayWeekendNightShiftCount ?? 0;

        while (CountNights(solution, user.UserId) > maxTotal)
        {
            var nights = GetNights(solution, user.UserId);
            var holidayCount = nights.Count(a => constraints.IsHolidayWeekendNight(a.Date));

            var removable = nights
                .Where(a => !IsProtected(constraints, user.UserId, a)
                            && !ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, a))
                .Select(a =>
                {
                    var isHol = constraints.IsHolidayWeekendNight(a.Date);
                    // حذف شب تعطیل فقط اگر بعد از حذف هنوز ≥ سهمیه تعطیل بمانیم
                    var canRemoveHoliday = !isHol || holidayCount - 1 >= targetHoliday;
                    return (Assignment: a, IsHol: isHol, CanRemove: canRemoveHoliday);
                })
                .Where(x => x.CanRemove)
                // ترجیح حذف غیرتعطیل تا سهمیه تعطیل حفظ شود؛ وگرنه تعطیل
                .OrderBy(x => x.IsHol ? 1 : 0)
                .ThenByDescending(x => x.Assignment.Date)
                .Select(x => x.Assignment)
                .FirstOrDefault();

            if (removable == null)
            {
                break;
            }

            solution.UnlockSkeletonAssignment(removable.UserId, removable.ShiftId, removable.Date);
            var removed = solution.RemoveAssignment(removable.UserId, removable.ShiftId, removable.Date, force: true);
            if (!removed)
            {
                break;
            }
        }
    }

    private static List<SaShiftAssignment> GetNights(ShiftSolution solution, int userId) =>
        solution.GetUserAllAssignments(userId)
            .Where(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall)
            .OrderBy(a => a.Date)
            .ToList();

    private static int CountNights(ShiftSolution solution, int userId) =>
        GetNights(solution, userId).Count;

    private static void TryFillNights(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        int needed,
        bool holidayOnly)
    {
        if (needed <= 0)
        {
            return;
        }

        MakeRoomForMorningNightComboQuota(solution, constraints, user);

        // صبح/عصر روز بعد از شب‌های موجود (مثلاً از ProductivityHourFill) مانع افزودن شب جدید می‌شود
        ClearStalePostNightConflicts(solution, constraints, user);

        var minGap = ResolveNightSpacingGap(constraints, user);
        var filled = 0;

        // ۱) صندلی‌های خالی
        filled += FillIntoOpenCapacity(solution, constraints, user, nightShift, needed, holidayOnly, minGap);
        needed -= filled;
        if (needed <= 0)
        {
            return;
        }

        // ۲) تبدیل شب عادی به شب تعطیل (بدون کم‌کردن تعداد کل اهداکننده)
        if (holidayOnly)
        {
            filled = SwapWeekdayForHoliday(solution, constraints, user, nightShift, needed, minGap);
            needed -= filled;
            if (needed <= 0)
            {
                return;
            }
        }

        // ۳) گرفتن شب از اهداکننده‌ای که بالای حداقل خودش است
        var beforeClaim = CountNights(solution, user.UserId);
        ClaimNightsFromDonors(solution, constraints, user, nightShift, needed, holidayOnly, minGap);
        needed -= CountNights(solution, user.UserId) - beforeClaim;
        if (needed <= 0)
        {
            return;
        }

        // ۴) زنجیره دو مرحله‌ای: صندلی مناسب گیرنده را از نفر روی کف بگیر،
        //    و او را با شب مازاد اهداکنندهٔ دیگر جبران کن (سناریوی sum(quota)=ظرفیت)
        var beforeChain = CountNights(solution, user.UserId);
        ClaimViaTwoHopChain(solution, constraints, user, nightShift, needed, holidayOnly, minGap);
        needed -= CountNights(solution, user.UserId) - beforeChain;
        if (needed <= 0)
        {
            return;
        }

        // ۵) جابه‌جایی شب خود گیرنده برای باز کردن فاصله، سپس ادعای مجدد
        var beforeRelocate = CountNights(solution, user.UserId);
        RelocateOwnNightsThenClaim(solution, constraints, user, nightShift, needed, holidayOnly, minGap);
        needed -= CountNights(solution, user.UserId) - beforeRelocate;
        if (needed <= 0)
        {
            return;
        }

        // ۶) اگر سهمیه تعطیل هنوز ناقص مانده ولی ظرفیت ماه پر است، برای تکمیل کل شب
        //    رزرو تعطیل را موقتاً نادیده بگیر (کسری تعطیل در پاس holidayOnly جداگانه پیگیری می‌شود)
        if (!holidayOnly && user.ExactHolidayWeekendNightShiftCount.HasValue && needed > 0)
        {
            var beforeRelax = CountNights(solution, user.UserId);
            ClaimNightsFromDonors(solution, constraints, user, nightShift, needed, holidayOnly: false, minGap, ignoreHolidayReservation: true);
            needed -= CountNights(solution, user.UserId) - beforeRelax;
            if (needed > 0)
            {
                beforeRelax = CountNights(solution, user.UserId);
                ClaimViaTwoHopChain(solution, constraints, user, nightShift, needed, holidayOnly: false, minGap, ignoreHolidayReservation: true);
                needed -= CountNights(solution, user.UserId) - beforeRelax;
            }
        }
    }

    /// <summary>
    /// وقتی کاربر شب عادی دارد ولی شب تعطیل کم دارد، شب عادی‌اش را با شب تعطیل اهداکننده‌ای که مازاد تعطیل دارد عوض می‌کند.
    /// تعداد کل شب هر دو ثابت می‌ماند — حتی اگر اهداکننده روی ExactNight باشد.
    /// </summary>
    private static int SwapWeekdayForHoliday(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        int needed,
        int minGap)
    {
        var swapped = 0;
        while (swapped < needed)
        {
            var weekdayNight = GetNights(solution, user.UserId)
                .Where(a => !constraints.IsHolidayWeekendNight(a.Date))
                .Where(a => !IsProtected(constraints, user.UserId, a))
                .OrderBy(a => a.Date)
                .FirstOrDefault();
            if (weekdayNight == null)
            {
                break;
            }

            var weekdayDate = weekdayNight.Date.Date;
            var holidayDates = AllCandidateDates(constraints, holidayOnly: true)
                .Where(d => d != weekdayDate)
                .Where(d => IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, d, holidayOnly: true))
                .Where(d =>
                {
                    var otherNights = GetNights(solution, user.UserId)
                        .Where(a => a.Date.Date != weekdayDate)
                        .Select(a => a.Date.Date);
                    return !otherNights.Any(o => Math.Abs((o - d).Days) < minGap);
                })
                .ToList();

            SaShiftAssignment? bestDonorAssignment = null;
            UserConstraint? bestDonor = null;
            DateTime? bestHolidayDate = null;
            var bestScore = int.MaxValue;

            foreach (var holidayDate in holidayDates)
            {
                var occupants = solution.GetShiftAssignments(nightShift.ShiftId, holidayDate)
                    .Where(a => !a.IsOnCall && a.UserId != user.UserId)
                    .ToList();

                foreach (var occupant in occupants)
                {
                    var donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == occupant.UserId);
                    if (donor == null || !CanDonateHolidayViaSwap(solution, constraints, donor, occupant))
                    {
                        continue;
                    }

                    if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, holidayDate, user.SpecialtyId, donor.UserId)
                        || !HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, weekdayDate, donor.SpecialtyId, user.UserId))
                    {
                        continue;
                    }

                    if (!CanSwapNight(solution, constraints, user, donor, weekdayDate, holidayDate, nightShift, minGap))
                    {
                        continue;
                    }

                    var donorNights = GetNights(solution, donor.UserId);
                    var holidaySurplus = donorNights.Count(a => constraints.IsHolidayWeekendNight(a.Date))
                                         - (donor.ExactHolidayWeekendNightShiftCount ?? 0);
                    var score = -(holidaySurplus * 100 + donorNights.Count);
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestDonorAssignment = occupant;
                        bestDonor = donor;
                        bestHolidayDate = holidayDate;
                    }
                }
            }

            if (bestDonorAssignment == null || bestDonor == null || bestHolidayDate == null)
            {
                break;
            }

            ClearConflictingForNight(solution, constraints, user, bestHolidayDate.Value);
            ClearConflictingForNight(solution, constraints, bestDonor, weekdayDate);

            solution.RemoveAssignment(user.UserId, nightShift.ShiftId, weekdayDate);
            solution.RemoveAssignment(bestDonor.UserId, nightShift.ShiftId, bestHolidayDate.Value);
            solution.AddAssignment(user.UserId, nightShift.ShiftId, bestHolidayDate.Value, ShiftLabel.Night, false);
            solution.AddAssignment(bestDonor.UserId, nightShift.ShiftId, weekdayDate, ShiftLabel.Night, false);
            swapped++;
        }

        return swapped;
    }

    /// <summary>
    /// اهداکننده می‌تواند شب تعطیل را در قالب تعویض بدهد اگر بعد از آن زیر حداقل تعطیل نرود.
    /// </summary>
    private static bool CanDonateHolidayViaSwap(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint donor,
        SaShiftAssignment assignment)
    {
        if (assignment.ShiftLabel != ShiftLabel.Night || assignment.IsOnCall)
        {
            return false;
        }

        if (!constraints.IsHolidayWeekendNight(assignment.Date))
        {
            return false;
        }

        if (IsProtected(constraints, donor.UserId, assignment))
        {
            return false;
        }

        if (!donor.ExactHolidayWeekendNightShiftCount.HasValue)
        {
            return true;
        }

        var holidayNights = GetNights(solution, donor.UserId)
            .Count(a => constraints.IsHolidayWeekendNight(a.Date));
        return holidayNights - 1 >= donor.ExactHolidayWeekendNightShiftCount.Value;
    }

    private static int FillIntoOpenCapacity(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        int needed,
        bool holidayOnly,
        int minGap)
    {
        var existingNightDates = GetNights(solution, user.UserId).Select(a => a.Date.Date).ToList();
        var candidates = AllCandidateDates(constraints, holidayOnly)
            .Where(d => HasSpecialtyCapacity(solution, constraints, nightShift, d, user.SpecialtyId))
            .Where(d => IsFeasibleNightDate(solution, constraints, user, nightShift, d, holidayOnly, ignoreUserNightOnDate: false))
            .ToList();

        var picks = PickSpreadDates(candidates, existingNightDates, needed, minGap);
        var allDates = picks.Concat(candidates.Except(picks)).ToList();
        var added = 0;
        foreach (var date in allDates)
        {
            if (added >= needed)
            {
                break;
            }

            if (!HasSpecialtyCapacity(solution, constraints, nightShift, date, user.SpecialtyId))
            {
                continue;
            }

            if (!IsFeasibleNightDate(solution, constraints, user, nightShift, date, holidayOnly, ignoreUserNightOnDate: false))
            {
                continue;
            }

            if (ViolatesNightSpacing(solution, constraints, user, date, minGap))
            {
                continue;
            }

            ClearConflictingForNight(solution, constraints, user, date);
            solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, isOnCall: false);
            added++;
        }

        return added;
    }

    private static void ClaimNightsFromDonors(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        int needed,
        bool holidayOnly,
        int minGap,
        bool ignoreHolidayReservation = false)
    {
        var claimed = 0;
        var candidateDates = PickSpreadDates(
            AllCandidateDates(constraints, holidayOnly).ToList(),
            GetNights(solution, user.UserId).Select(a => a.Date.Date).ToList(),
            needed * 4,
            minGap);

        // اگر spread کافی نبود، همه تاریخ‌های مجاز را هم امتحان کن؛ تاریخ‌هایی که تداخل صبح/عصر پاک نمی‌کنند اولویت دارند
        var dates = candidateDates
            .Concat(AllCandidateDates(constraints, holidayOnly))
            .Distinct()
            .OrderBy(d => GetClearableConflictingForNight(solution, constraints, user, d).Count)
            .ToList();

        foreach (var date in dates)
        {
            if (claimed >= needed)
            {
                break;
            }

            if (!IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, date, holidayOnly, ignoreHolidayReservation))
            {
                continue;
            }

            if (ViolatesNightSpacing(solution, constraints, user, date, minGap))
            {
                continue;
            }

            if (!CanAcceptNightAfterClearing(solution, constraints, user, nightShift, date))
            {
                continue;
            }

            if (HasSpecialtyCapacity(solution, constraints, nightShift, date, user.SpecialtyId))
            {
                ClearConflictingForNight(solution, constraints, user, date);
                solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, isOnCall: false);
                claimed++;
                continue;
            }

            var donorAssignment = FindBestDonorAssignment(solution, constraints, nightShift, date, user.UserId, holidayOnly);
            if (donorAssignment == null)
            {
                continue;
            }

            ClearConflictingForNight(solution, constraints, user, date);
            solution.UnlockSkeletonAssignment(donorAssignment.UserId, donorAssignment.ShiftId, donorAssignment.Date);
            solution.RemoveAssignment(donorAssignment.UserId, donorAssignment.ShiftId, donorAssignment.Date, force: true);
            solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, isOnCall: false);
            claimed++;
        }
    }

    /// <summary>
    /// وقتی صندلی مناسب گیرنده در اختیار نفر روی کف سهمیه است، او را با شب مازاد فرد سوم جبران می‌کند.
    /// R ← date (از O)، O ← Ds (از S مازاد)، S از دست می‌دهد.
    /// </summary>
    private static void ClaimViaTwoHopChain(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        int needed,
        bool holidayOnly,
        int minGap,
        bool ignoreHolidayReservation = false)
    {
        var claimed = 0;
        var dates = AllCandidateDates(constraints, holidayOnly).ToList();

        while (claimed < needed)
        {
            var progress = false;

            foreach (var date in dates)
            {
                if (claimed >= needed)
                {
                    break;
                }

                if (!IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, date, holidayOnly, ignoreHolidayReservation)
                    || ViolatesNightSpacing(solution, constraints, user, date, minGap)
                    || !CanAcceptNightAfterClearing(solution, constraints, user, nightShift, date))
                {
                    continue;
                }

                var occupant = solution.GetShiftAssignments(nightShift.ShiftId, date)
                    .FirstOrDefault(a => !a.IsOnCall && a.UserId != user.UserId);
                if (occupant == null)
                {
                    continue;
                }

                var bridge = constraints.UserConstraints.FirstOrDefault(u => u.UserId == occupant.UserId);
                if (bridge == null
                    || IsProtected(constraints, bridge.UserId, occupant)
                    || ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, occupant))
                {
                    continue;
                }

                // اگر bridge خودش می‌تواند اهدا کند، ادعای مستقیم کافی است (اینجا فقط زنجیره)
                if (CanDonateNight(solution, constraints, bridge, occupant, forHolidayClaim: holidayOnly)
                    && HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, user.SpecialtyId, occupant.UserId))
                {
                    ClearConflictingForNight(solution, constraints, user, date);
                    solution.RemoveAssignment(occupant.UserId, occupant.ShiftId, occupant.Date);
                    solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false);
                    claimed++;
                    progress = true;
                    break;
                }

                var surplusNight = FindSurplusNightForBridge(
                    solution, constraints, nightShift, bridge, user.UserId, date, holidayOnly);
                if (surplusNight == null)
                {
                    continue;
                }

                var surplusDonor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == surplusNight.UserId);
                if (surplusDonor == null
                    || !CanDonateNight(solution, constraints, surplusDonor, surplusNight, forHolidayClaim: holidayOnly))
                {
                    continue;
                }

                var ds = surplusNight.Date.Date;
                if (!CanUserAcceptNightAfterLeaving(solution, constraints, bridge, nightShift, leaveDate: date, takeDate: ds, minGap)
                    || !HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, ds, bridge.SpecialtyId, surplusNight.UserId)
                    || !HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, user.SpecialtyId, bridge.UserId))
                {
                    continue;
                }

                ClearConflictingForNight(solution, constraints, bridge, ds);
                ClearConflictingForNight(solution, constraints, user, date);
                solution.RemoveAssignment(surplusNight.UserId, surplusNight.ShiftId, ds);
                solution.RemoveAssignment(bridge.UserId, nightShift.ShiftId, date);
                solution.AddAssignment(bridge.UserId, nightShift.ShiftId, ds, ShiftLabel.Night, false);
                solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false);
                claimed++;
                progress = true;
                break;
            }

            if (!progress)
            {
                break;
            }
        }
    }

    /// <summary>
    /// اگر فاصلهٔ شب‌های خود گیرنده مانع گرفتن شب مازاد است، یکی از شب‌های مسدودکننده را جابه‌جا می‌کند.
    /// </summary>
    private static void RelocateOwnNightsThenClaim(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        int needed,
        bool holidayOnly,
        int minGap)
    {
        var surplusDates = constraints.UserConstraints
            .SelectMany(donor =>
            {
                var nights = GetNights(solution, donor.UserId);
                var surplus = nights.Count - (donor.ExactNightShiftCount ?? int.MaxValue);
                if (surplus <= 0 && donor.HasExactNightQuota)
                {
                    return Array.Empty<(UserConstraint Donor, SaShiftAssignment Night)>();
                }

                if (!donor.HasExactNightQuota)
                {
                    surplus = nights.Count;
                }

                return nights
                    .Where(a => !IsProtected(constraints, donor.UserId, a))
                    .Where(a => CanDonateNight(solution, constraints, donor, a, forHolidayClaim: holidayOnly))
                    .OrderByDescending(a => DonorPriority(solution, constraints, donor, a, holidayOnly))
                    .Take(Math.Max(1, surplus))
                    .Select(a => (Donor: donor, Night: a));
            })
            .ToList();

        foreach (var (donor, surplusNight) in surplusDates)
        {
            if (needed <= 0)
            {
                break;
            }

            var date = surplusNight.Date.Date;
            if (holidayOnly && !constraints.IsHolidayWeekendNight(date))
            {
                continue;
            }

            if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, user.SpecialtyId, surplusNight.UserId))
            {
                continue;
            }

            if (!IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, date, holidayOnly)
                || !CanAcceptNightAfterClearing(solution, constraints, user, nightShift, date))
            {
                continue;
            }

            if (!ViolatesNightSpacing(solution, constraints, user, date, minGap))
            {
                // فاصله OK — ادعای مستقیم
                ClearConflictingForNight(solution, constraints, user, date);
                solution.RemoveAssignment(surplusNight.UserId, surplusNight.ShiftId, date);
                solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false);
                needed--;
                continue;
            }

            // یکی از شب‌های نزدیک را جابه‌جا کن تا فاصله باز شود
            var blocking = GetNights(solution, user.UserId)
                .Where(a => Math.Abs((a.Date.Date - date).Days) <= minGap)
                .Where(a => !IsSticky(constraints, solution, user.UserId, a))
                .OrderBy(a => Math.Abs((a.Date.Date - date).Days))
                .FirstOrDefault();
            if (blocking == null)
            {
                continue;
            }

            var moved = TryMoveNightToAnyFeasibleDate(
                solution, constraints, user, nightShift, blocking.Date.Date, excludeDate: date, minGap);
            if (!moved)
            {
                continue;
            }

            if (ViolatesNightSpacing(solution, constraints, user, date, minGap)
                || !CanAcceptNightAfterClearing(solution, constraints, user, nightShift, date)
                || !CanDonateNight(solution, constraints, donor, surplusNight, forHolidayClaim: holidayOnly))
            {
                continue;
            }

            ClearConflictingForNight(solution, constraints, user, date);
            solution.RemoveAssignment(surplusNight.UserId, surplusNight.ShiftId, date);
            solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, false);
            needed--;
        }

        if (needed > 0)
        {
            var before = CountNights(solution, user.UserId);
            ClaimNightsFromDonors(solution, constraints, user, nightShift, needed, holidayOnly, minGap);
            needed -= CountNights(solution, user.UserId) - before;
            if (needed > 0)
            {
                ClaimViaTwoHopChain(solution, constraints, user, nightShift, needed, holidayOnly, minGap);
            }
        }
    }

    private static SaShiftAssignment? FindSurplusNightForBridge(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift,
        UserConstraint bridge,
        int receiverUserId,
        DateTime bridgeLeaveDate,
        bool holidayClaim)
    {
        return constraints.UserConstraints
            .Where(d => d.UserId != bridge.UserId && d.UserId != receiverUserId)
            .SelectMany(donor => GetNights(solution, donor.UserId)
                .Where(a => a.Date.Date != bridgeLeaveDate.Date)
                .Where(a => !IsProtected(constraints, donor.UserId, a))
                .Where(a => CanDonateNight(solution, constraints, donor, a, forHolidayClaim: holidayClaim))
                .Select(a => (Donor: donor, Night: a)))
            .OrderBy(x => DonorPriority(solution, constraints, x.Donor, x.Night, holidayClaim))
            .Select(x => x.Night)
            .FirstOrDefault();
    }

    private static bool TryMoveNightToAnyFeasibleDate(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime fromDate,
        DateTime excludeDate,
        int minGap)
    {
        // اگر شب مبدأ اسکلت/sticky است نباید جابجا شود
        if (solution.TryGetAssignment(user.UserId, nightShift.ShiftId, fromDate, out var fromAssign)
            && IsSticky(constraints, solution, user.UserId, fromAssign))
        {
            return false;
        }

        var candidates = AllCandidateDates(constraints, holidayOnly: false)
            .Where(d => d != fromDate && d != excludeDate)
            .Where(d => !GetNights(solution, user.UserId).Any(n => n.Date.Date == d))
            .Where(d =>
            {
                var others = GetNights(solution, user.UserId)
                    .Where(n => n.Date.Date != fromDate)
                    .Select(n => n.Date.Date);
                return !others.Any(o => Math.Abs((o - d).Days) <= minGap);
            })
            .OrderBy(d => Math.Abs((d - fromDate).Days))
            .ToList();

        foreach (var target in candidates)
        {
            // نادیده گرفتن شب فعلی از تاریخ from برای بررسی تداخل
            if (AdjacentShiftRestRules.WouldConflict(
                    AssignmentsIgnoringClearableForNight(solution, constraints, user, target)
                        .Where(a => !(a.ShiftLabel == ShiftLabel.Night && a.Date.Date == fromDate)),
                    target,
                    ShiftLabel.Night,
                    constraints))
            {
                continue;
            }

            if (user.UnavailableDates.Any(d => d.Date == target)
                || user.UnavailableShiftSlots.Any(s => s.Date.Date == target && s.ShiftLabel == ShiftLabel.Night)
                || !ShiftEligibilityResolver.MayEverTakeLabel(user, ShiftLabel.Night))
            {
                continue;
            }

            if (HasSpecialtyCapacity(solution, constraints, nightShift, target, user.SpecialtyId))
            {
                var wasSkeleton = solution.TryGetAssignment(user.UserId, nightShift.ShiftId, fromDate, out var fromAss) && fromAss.IsSkeleton;
                ClearConflictingForNight(solution, constraints, user, target);
                solution.RemoveAssignment(user.UserId, nightShift.ShiftId, fromDate);
                solution.AddAssignment(user.UserId, nightShift.ShiftId, target, ShiftLabel.Night, false, isSkeleton: wasSkeleton);
                return true;
            }

            var donorAssignment = FindBestDonorAssignment(solution, constraints, nightShift, target, user.UserId, holidayClaim: false);
            if (donorAssignment == null)
            {
                continue;
            }

            var wasSkel = solution.TryGetAssignment(user.UserId, nightShift.ShiftId, fromDate, out var fAss) && fAss.IsSkeleton;
            ClearConflictingForNight(solution, constraints, user, target);
            solution.RemoveAssignment(user.UserId, nightShift.ShiftId, fromDate);
            solution.RemoveAssignment(donorAssignment.UserId, donorAssignment.ShiftId, donorAssignment.Date);
            solution.AddAssignment(user.UserId, nightShift.ShiftId, target, ShiftLabel.Night, false, isSkeleton: wasSkel);
            return true;
        }

        return false;
    }

    private static bool CanUserAcceptNightAfterLeaving(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime leaveDate,
        DateTime takeDate,
        int minGap)
    {
        if (user.UnavailableDates.Any(d => d.Date == takeDate.Date)
            || user.UnavailableShiftSlots.Any(s => s.Date.Date == takeDate.Date && s.ShiftLabel == ShiftLabel.Night)
            || !ShiftEligibilityResolver.MayEverTakeLabel(user, ShiftLabel.Night)
            || solution.HasAssignment(user.UserId, nightShift.ShiftId, takeDate))
        {
            return false;
        }

        var otherNights = GetNights(solution, user.UserId)
            .Where(a => a.Date.Date != leaveDate.Date)
            .Select(a => a.Date.Date);
        if (otherNights.Any(d => Math.Abs((d - takeDate.Date).Days) <= minGap))
        {
            return false;
        }

        var assignments = AssignmentsIgnoringClearableForNight(solution, constraints, user, takeDate)
            .Where(a => !(a.ShiftLabel == ShiftLabel.Night && a.Date.Date == leaveDate.Date));
        if (AdjacentShiftRestRules.WouldConflict(assignments, takeDate, ShiftLabel.Night, constraints))
        {
            return false;
        }

        var labels = solution.GetUserAssignments(user.UserId, takeDate)
            .Where(a => !(a.ShiftLabel == ShiftLabel.Night && a.Date.Date == takeDate.Date))
            .Select(a => a.ShiftLabel)
            .ToList();
        var maxPerDay = GetMaxShiftsPerDay(constraints, user, takeDate);
        if (!DailyAssignmentRules.CanAddShift(labels, ShiftLabel.Night, maxPerDay))
        {
            return false;
        }
        return ShiftEligibilityResolver.IsAssignmentAllowed(
            user,
            labels,
            ShiftLabel.Night,
            maxPerDay,
            forbidDuplicateLabels: true,
            date: takeDate,
            rangeStartDate: constraints.StartDate);
    }

    private static bool HasSpecialtyCapacityIgnoring(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift,
        DateTime date,
        int specialtyId,
        int ignoreUserId)
    {
        var isHoliday = constraints.IsHoliday(date);
        var totalRegular = solution.GetShiftAssignments(nightShift.ShiftId, date)
            .Count(a => !a.IsOnCall && a.UserId != ignoreUserId);
        var totalCapacity = nightShift.SpecialtyRequirements
            .Sum(r => r.ForDate(date, isHoliday).RequiredTotalCount);
        if (totalCapacity <= 0 || totalRegular >= totalCapacity)
        {
            return false;
        }

        var specialtyReq = nightShift.SpecialtyRequirements.FirstOrDefault(r => r.SpecialtyId == specialtyId)
                           ?? nightShift.SpecialtyRequirements.FirstOrDefault();
        if (specialtyReq == null)
        {
            return true;
        }

        var day = specialtyReq.ForDate(date, isHoliday);
        if (day.RequiredTotalCount <= 0)
        {
            return false;
        }

        var current = solution.GetShiftAssignments(nightShift.ShiftId, date)
            .Count(a => !a.IsOnCall
                        && a.UserId != ignoreUserId
                        && (GetSpecialty(constraints, a.UserId) == specialtyReq.SpecialtyId ||
                            (nightShift.SpecialtyRequirements.Count == 1 && GetSpecialty(constraints, a.UserId) <= 0)));
        return current < day.RequiredTotalCount;
    }

    private static SaShiftAssignment? FindBestDonorAssignment(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift,
        DateTime date,
        int receiverUserId,
        bool holidayClaim)
    {
        var receiverUser = constraints.UserConstraints.FirstOrDefault(u => u.UserId == receiverUserId);
        var receiverSpecialtyId = receiverUser?.SpecialtyId ?? 0;
        var occupants = solution.GetShiftAssignments(nightShift.ShiftId, date)
            .Where(a => !a.IsOnCall && a.UserId != receiverUserId)
            .ToList();

        return occupants
            .Select(a =>
            {
                var donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId);
                return (Assignment: a, Donor: donor);
            })
            .Where(x => x.Donor != null
                        && HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, date, receiverSpecialtyId, x.Donor!.UserId)
                        && CanDonateNight(solution, constraints, x.Donor!, x.Assignment, forHolidayClaim: holidayClaim))
            .Where(x => !ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, x.Assignment))
            .OrderBy(x => ShiftManagerRules.IsLevel1(x.Donor!) ? 1 : 0)
            .ThenBy(x => DonorPriority(solution, constraints, x.Donor!, x.Assignment, holidayClaim))
            .Select(x => x.Assignment)
            .FirstOrDefault();
    }

    private static int DonorPriority(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint donor,
        SaShiftAssignment assignment,
        bool holidayClaim)
    {
        var nights = GetNights(solution, donor.UserId);
        var holiday = nights.Count(a => constraints.IsHolidayWeekendNight(a.Date));
        var totalSurplus = nights.Count - (donor.ExactNightShiftCount ?? 0);
        var holidaySurplus = holiday - (donor.ExactHolidayWeekendNightShiftCount ?? 0);

        // بدون سهمیه = بهترین اهداکننده
        if (!donor.HasExactNightQuota && !donor.ExactHolidayWeekendNightShiftCount.HasValue)
        {
            return -10000 - nights.Count;
        }

        if (holidayClaim)
        {
            return -(holidaySurplus * 100 + totalSurplus * 10 + nights.Count);
        }

        return -(totalSurplus * 100 + holidaySurplus * 10 + nights.Count);
    }

    /// <summary>
    /// آیا اهداکننده می‌تواند این شب را از دست بدهد بدون افت زیر حداقل؟
    /// برای ادعای شب تعطیل، اگر مازاد تعطیل دارد حتی روی کف ExactNight هم می‌تواند اهدا کند
    /// (کسری ExactNight در پاس بعدی Enforce جبران می‌شود).
    /// </summary>
    public static bool CanDonateNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        SaShiftAssignment assignment,
        bool forHolidayClaim = false)
    {
        if (assignment.ShiftLabel != ShiftLabel.Night || assignment.IsOnCall)
        {
            return true;
        }

        if (IsProtected(constraints, user.UserId, assignment))
        {
            return false;
        }

        if (ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, assignment))
        {
            return false;
        }

        var nights = GetNights(solution, user.UserId);
        var isHolidayNight = constraints.IsHolidayWeekendNight(assignment.Date);
        var holidayNights = nights.Count(a => constraints.IsHolidayWeekendNight(a.Date));
        var holidaySurplus = user.ExactHolidayWeekendNightShiftCount.HasValue
            ? holidayNights - user.ExactHolidayWeekendNightShiftCount.Value
            : holidayNights;

        var remainingTotal = nights.Count - 1;
        var minRequired = user.ExactNightShiftCount ?? (user.MinimumShiftsRequired.TryGetValue(ShiftLabel.Night, out var minN) ? minN : (int?)null);
        if (minRequired.HasValue && remainingTotal < minRequired.Value)
        {
            // مازاد شب تعطیل را برای رفع کسری تعطیل دیگران قفل نکن
            if (!(forHolidayClaim && isHolidayNight && holidaySurplus > 0))
            {
                return false;
            }
        }

        if (user.ExactHolidayWeekendNightShiftCount.HasValue && isHolidayNight)
        {
            if (holidayNights - 1 < user.ExactHolidayWeekendNightShiftCount.Value)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// اگر سقف سهمیه ترکیبی صبح/شب (fallback=false) پر است، برای افزودن شب جدید ابتدا صبح غیرمحافظت‌شده حذف می‌شود.
    /// </summary>
    private static void MakeRoomForMorningNightComboQuota(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user)
    {
        if (!ComboShiftQuotaEligibility.HasComboQuotaConfigured(user))
        {
            return;
        }

        var userStub = new Domain.Entities.UserModel.User
        {
            Id = user.UserId,
            ShiftType = user.ShiftType,
            ShiftSubType = user.ShiftSubType,
            TwoShiftRotationPattern = user.TwoShiftRotationPattern
        };
        if (!ShiftQuotaTypeValidator.CanUseMorningNightPattern(userStub, user.AllowedShiftPermissions))
        {
            return;
        }

        var maxTotal = ComboShiftQuotaEligibility.GetMaxAllowedMorningNightTotal(user);
        if (maxTotal == int.MaxValue)
        {
            return;
        }

        while (ComboShiftQuotaEligibility.CountMorningNightAssignments(solution, user.UserId) >= maxTotal)
        {
            var removableMorning = solution.GetUserAllAssignments(user.UserId)
                .Where(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning)
                .Where(a => !IsProtected(constraints, user.UserId, a) && !solution.IsLockedSkeleton(a.UserId, a.ShiftId, a.Date))
                .OrderByDescending(a => a.Date)
                .FirstOrDefault();
            if (removableMorning != null)
            {
                var removed = solution.RemoveAssignment(removableMorning.UserId, removableMorning.ShiftId, removableMorning.Date);
                if (removed)
                {
                    continue;
                }
            }

            break;
        }
    }

    /// <summary>
    /// شیفت‌های غیرمحافظت‌شدهٔ روز بعد از شب‌های فعلی را پاک می‌کند تا افزودن شب جدید مسدود نشود.
    /// </summary>
    private static void ClearStalePostNightConflicts(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user)
    {
        foreach (var night in GetNights(solution, user.UserId))
        {
            RemoveForbiddenOnDayAfterNight(solution, constraints, user, night.Date.Date.AddDays(1));
        }
    }

    private static void RemoveForbiddenOnDayAfterNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime date)
    {
        foreach (var assignment in solution.GetUserAssignments(user.UserId, date).ToList())
        {
            if (IsProtected(constraints, user.UserId, assignment))
            {
                continue;
            }

            if (constraints.HardRules.IsForbiddenOnDayAfterNight(assignment.ShiftLabel, user))
            {
                solution.UnlockSkeletonAssignment(assignment.UserId, assignment.ShiftId, assignment.Date);
                solution.RemoveAssignment(assignment.UserId, assignment.ShiftId, assignment.Date, force: true);
            }
        }
    }

    private static void AddNightSafely(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime date)
    {
        ClearConflictingForNight(solution, constraints, user, date);
        if (solution.HasAssignment(user.UserId, nightShift.ShiftId, date))
        {
            return;
        }

        solution.AddAssignment(user.UserId, nightShift.ShiftId, date, ShiftLabel.Night, isOnCall: false);
    }

    private static void ClearConflictingForNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime date)
    {
        var day = date.Date;
        var next = day.AddDays(1);
        var prev = day.AddDays(-1);
        var maxPerDay = GetMaxShiftsPerDay(constraints);

        // عصر همان روز با شب متوالی است
        RemoveClearableAssignments(solution, constraints, user, day, ShiftLabel.Evening);

        // با سقف ۱ شیفت در روز (یا بدون مجوز صبح+شب)، هر شیفت دیگر همان روز باید کنار برود
        var canKeepSameDayMorning = maxPerDay >= 2
                                    && ShiftEligibilityResolver.SupportsMorningNightCombo(user)
                                    && ShiftEligibilityResolver.MayTakeLabelOnDate(user, ShiftLabel.Morning, day);
        if (!canKeepSameDayMorning)
        {
            RemoveClearableAssignments(solution, constraints, user, day, ShiftLabel.Morning);
        }

        // روز بعد از شب
        RemoveForbiddenOnDayAfterNight(solution, constraints, user, next);

        // روز قبل از شب (اگر عصر بعد از شب غیرمجاز است)
        if (!user.ResolveAllowEveningAfterNightShift(constraints.HardRules.AllowEveningAfterNightShift))
        {
            RemoveClearableAssignments(solution, constraints, user, prev, ShiftLabel.Evening);
        }
    }

    private static void RemoveClearableAssignments(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime date,
        ShiftLabel label)
    {
        var toRemove = solution.GetUserAssignments(user.UserId, date)
            .Where(a => !a.IsOnCall)
            .Where(a => a.ShiftLabel == label)
            .Where(a => !IsProtected(constraints, user.UserId, a))
            .ToList();

        foreach (var a in toRemove)
        {
            solution.UnlockSkeletonAssignment(a.UserId, a.ShiftId, a.Date);
            solution.RemoveAssignment(a.UserId, a.ShiftId, a.Date, force: true);
        }
    }

    private static void RemoveAllClearableOnDate(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime date)
    {
        var toRemove = solution.GetUserAssignments(user.UserId, date)
            .Where(a => !a.IsOnCall)
            .Where(a => !IsProtected(constraints, user.UserId, a))
            .ToList();

        foreach (var a in toRemove)
        {
            solution.UnlockSkeletonAssignment(a.UserId, a.ShiftId, a.Date);
            solution.RemoveAssignment(a.UserId, a.ShiftId, a.Date, force: true);
        }
    }

    private static List<SaShiftAssignment> GetClearableConflictingForNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime nightDate)
    {
        var day = nightDate.Date;
        var next = day.AddDays(1);
        var prev = day.AddDays(-1);
        var maxPerDay = GetMaxShiftsPerDay(constraints);
        var canKeepSameDayMorning = maxPerDay >= 2
                                    && ShiftEligibilityResolver.SupportsMorningNightCombo(user)
                                    && ShiftEligibilityResolver.MayTakeLabelOnDate(user, ShiftLabel.Morning, day);
        var allowEveningAfterNight = user.ResolveAllowEveningAfterNightShift(constraints.HardRules.AllowEveningAfterNightShift);
        var allowNightAfterNight = user.ResolveAllowNightShiftAfterNightShift(constraints.HardRules.AllowNightShiftAfterNightShift);

        return solution.GetUserAllAssignments(user.UserId)
            .Where(a => !a.IsOnCall && !IsProtected(constraints, user.UserId, a))
            .Where(a =>
                (a.Date.Date == day && a.ShiftLabel == ShiftLabel.Evening)
                || (a.Date.Date == day && a.ShiftLabel == ShiftLabel.Morning && !canKeepSameDayMorning)
                || (a.Date.Date == next && (a.ShiftLabel == ShiftLabel.Morning
                                            || (a.ShiftLabel == ShiftLabel.Evening && !allowEveningAfterNight)
                                            || (a.ShiftLabel == ShiftLabel.Night && !allowNightAfterNight)))
                || (a.Date.Date == prev && a.ShiftLabel == ShiftLabel.Evening && !allowEveningAfterNight))
            .ToList();
    }

    private static bool CanClearConflictingForNightSafely(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime nightDate)
    {
        var toClear = GetClearableConflictingForNight(solution, constraints, user, nightDate);
        if (toClear.Count == 0)
        {
            return true;
        }

        if (toClear.Any(a => a.ShiftLabel == ShiftLabel.Night))
        {
            return false;
        }

        if (toClear.Any(a => ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, a)))
        {
            return false;
        }

        if (user.ExactMorningShiftCount.HasValue)
        {
            var remainingMorning = solution.GetUserAllAssignments(user.UserId)
                .Count(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning && !toClear.Contains(a));
            if (remainingMorning < user.ExactMorningShiftCount.Value)
            {
                return false;
            }
        }

        if (user.ExactEveningShiftCount.HasValue)
        {
            var remainingEvening = solution.GetUserAllAssignments(user.UserId)
                .Count(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Evening && !toClear.Contains(a));
            if (remainingEvening < user.ExactEveningShiftCount.Value)
            {
                return false;
            }
        }

        if (user.ExactHolidayMorningShiftCount.HasValue)
        {
            var remainingHolMorning = solution.GetUserAllAssignments(user.UserId)
                .Count(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning && constraints.IsHoliday(a.Date) && !toClear.Contains(a));
            if (remainingHolMorning < user.ExactHolidayMorningShiftCount.Value)
            {
                return false;
            }
        }

        if (user.ExactHolidayEveningShiftCount.HasValue)
        {
            var remainingHolEvening = solution.GetUserAllAssignments(user.UserId)
                .Count(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Evening && constraints.IsHoliday(a.Date) && !toClear.Contains(a));
            if (remainingHolEvening < user.ExactHolidayEveningShiftCount.Value)
            {
                return false;
            }
        }

        return true;
    }

    private static IEnumerable<SaShiftAssignment> AssignmentsIgnoringClearableForNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime nightDate,
        DateTime? excludingNightDate = null)
    {
        var day = nightDate.Date;
        var next = day.AddDays(1);
        var prev = day.AddDays(-1);
        var userNightDates = GetNights(solution, user.UserId).Select(a => a.Date.Date).ToHashSet();
        var maxPerDay = GetMaxShiftsPerDay(constraints);
        var canKeepSameDayMorning = maxPerDay >= 2
                                    && ShiftEligibilityResolver.SupportsMorningNightCombo(user)
                                    && ShiftEligibilityResolver.MayTakeLabelOnDate(user, ShiftLabel.Morning, day);

        return solution.GetUserAllAssignments(user.UserId)
            .Where(a =>
            {
                if (a.IsOnCall)
                {
                    return true;
                }

                if (excludingNightDate.HasValue && a.Date.Date == excludingNightDate.Value.Date && a.ShiftLabel == ShiftLabel.Night)
                {
                    return false;
                }

                if (a.Date.Date == day && a.ShiftLabel == ShiftLabel.Evening && !IsProtected(constraints, user.UserId, a))
                {
                    return false;
                }

                if (a.Date.Date == day && a.ShiftLabel == ShiftLabel.Morning && !canKeepSameDayMorning && !IsProtected(constraints, user.UserId, a))
                {
                    return false;
                }

                if (a.Date.Date == next && !IsProtected(constraints, user.UserId, a))
                {
                    return false;
                }

                if (a.Date.Date == prev && a.ShiftLabel == ShiftLabel.Evening && !user.ResolveAllowEveningAfterNightShift(constraints.HardRules.AllowEveningAfterNightShift) && !IsProtected(constraints, user.UserId, a))
                {
                    return false;
                }

                return true;
            });
    }

    public static bool CanAcceptNightAfterClearing(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime date,
        DateTime? excludingNightDate = null)
    {
        var existingWithoutClearable = AssignmentsIgnoringClearableForNight(solution, constraints, user, date, excludingNightDate);

        if (AdjacentShiftRestRules.WouldConflict(
                existingWithoutClearable,
                date,
                ShiftLabel.Night,
                constraints,
                userId: user.UserId))
        {
            return false;
        }

        var maxPerDay = GetMaxShiftsPerDay(constraints);
        var canKeepSameDayMorning = maxPerDay >= 2
                                    && ShiftEligibilityResolver.SupportsMorningNightCombo(user)
                                    && ShiftEligibilityResolver.MayTakeLabelOnDate(user, ShiftLabel.Morning, date);
        var labels = solution.GetUserAssignments(user.UserId, date)
            .Where(a =>
            {
                if (a.IsOnCall)
                {
                    return true;
                }

                if (excludingNightDate.HasValue && a.Date.Date == excludingNightDate.Value.Date && a.ShiftLabel == ShiftLabel.Night)
                {
                    return false;
                }

                if (a.Date.Date == date.Date && a.ShiftLabel == ShiftLabel.Evening && !IsProtected(constraints, user.UserId, a))
                {
                    return false;
                }

                if (a.Date.Date == date.Date && a.ShiftLabel == ShiftLabel.Morning && !canKeepSameDayMorning && !IsProtected(constraints, user.UserId, a))
                {
                    return false;
                }

                return true;
            })
            .Select(a => a.ShiftLabel);
        if (!DailyAssignmentRules.CanAddShift(labels, ShiftLabel.Night, maxPerDay)
            || !ShiftEligibilityResolver.IsAssignmentAllowed(user, labels, ShiftLabel.Night, maxPerDay, date: date, rangeStartDate: constraints.StartDate))
        {
            return false;
        }

        if (HolidayQuotaRules.IsHolidayShiftForbidden(user, constraints, date, ShiftLabel.Night, nightShift.ShiftId))
        {
            return false;
        }

        if (user.ExactHolidayShiftCount.HasValue && (constraints.IsHolidayWeekendNight(date) || constraints.IsHoliday(date)))
        {
            var total = HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, user.UserId);
            if (total >= user.ExactHolidayShiftCount.Value && user.HolidayWeekendNightFallbackParticipation != true)
            {
                return false;
            }
        }

        return ShiftEligibilityResolver.MayTakeLabelOnDate(user, ShiftLabel.Night, date)
               && !user.UnavailableDates.Any(d => d.Date == date.Date)
               && !user.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Night)
               && !solution.HasAssignment(user.UserId, nightShift.ShiftId, date)
               && (HasNightQuotaDeficit(solution, user)
                   || !MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(
                       solution, constraints, user, date));
    }

    private static IEnumerable<DateTime> AllCandidateDates(ShiftConstraints constraints, bool holidayOnly)
    {
        var nightShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Night);
        return Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(offset => constraints.StartDate.Date.AddDays(offset))
            .Where(d => !holidayOnly || constraints.IsHolidayWeekendNight(d))
            .Where(d =>
            {
                if (nightShift == null) return false;
                var isHoliday = constraints.IsHoliday(d);
                var cap = nightShift.SpecialtyRequirements.Sum(r => r.ForDate(d, isHoliday).RequiredTotalCount);
                if (cap > 0) return true;
                return constraints.UserConstraints.Any(u =>
                    u.RequiredShiftSlots.Any(s => s.Date.Date == d.Date && s.ShiftLabel == ShiftLabel.Night));
            });
    }

    /// <summary>
    /// جابه‌جایی شب‌های موجود به تاریخ‌های خلوت‌تر بدون خالی گذاشتن ظرفیت (در صورت نیاز swap و آزادسازی تداخل‌های غیرمحافظت‌شده).
    /// </summary>
    private static void ImproveNightSpread(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        List<(int ShiftId, DateTime Date, int SpecialtyId)> clearedDaySlots)
    {
        var minGap = ResolveNightSpacingGap(constraints, user);

        for (var iter = 0; iter < 24; iter++)
        {
            var nights = GetNights(solution, user.UserId)
                .Where(a => !IsSticky(constraints, solution, user.UserId, a))
                .ToList();
            if (nights.Count < 2)
            {
                return;
            }

            var currentDates = GetNights(solution, user.UserId).Select(a => a.Date.Date).ToList();
            var currentPenalty = CalculateSpreadPenalty(currentDates, constraints.StartDate, constraints.EndDate);

            var allDates = Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
                .Select(offset => constraints.StartDate.Date.AddDays(offset))
                .ToList();

            SaShiftAssignment? bestFrom = null;
            DateTime? bestTo = null;
            int? swapUserId = null;
            var bestRequiresClearing = false;
            var bestCombinedDelta = 0.0;

            foreach (var night in nights)
            {
                foreach (var target in allDates)
                {
                    if (target == night.Date.Date || currentDates.Contains(target))
                    {
                        continue;
                    }

                    if (user.ExactHolidayWeekendNightShiftCount.HasValue)
                    {
                        var fromHol = constraints.IsHolidayWeekendNight(night.Date);
                        var toHol = constraints.IsHolidayWeekendNight(target);
                        if (fromHol != toHol)
                        {
                            var holidayCount = currentDates.Count(d => constraints.IsHolidayWeekendNight(d));
                            var projected = holidayCount - (fromHol ? 1 : 0) + (toHol ? 1 : 0);
                            if (projected < user.ExactHolidayWeekendNightShiftCount.Value)
                            {
                                continue;
                            }
                        }
                    }

                    if (user.ExactHolidayShiftCount.HasValue)
                    {
                        var fromHol = constraints.IsHolidayWeekendNight(night.Date) || constraints.IsHoliday(night.Date);
                        var toHol = constraints.IsHolidayWeekendNight(target) || constraints.IsHoliday(target);
                        if (fromHol != toHol)
                        {
                            var totalHol = HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, user.UserId);
                            var projectedHol = totalHol - (fromHol ? 1 : 0) + (toHol ? 1 : 0);
                            if (projectedHol < user.ExactHolidayShiftCount.Value)
                            {
                                continue;
                            }
                        }
                    }

                    var projectedDates = currentDates.Where(d => d != night.Date.Date).Append(target).ToList();
                    if (projectedDates.Where(d => d != target).Any(d => Math.Abs((d - target).Days) <= minGap))
                    {
                        continue;
                    }

                    if (WouldBlockRequiredHolidayMorning(solution, constraints, user, target))
                    {
                        continue;
                    }

                    var projectedPenalty = CalculateSpreadPenalty(projectedDates, constraints.StartDate, constraints.EndDate);
                    var userDelta = projectedPenalty - currentPenalty;
                    if (userDelta >= -0.01)
                    {
                        continue;
                    }

                    var fromDayReq = nightShift.SpecialtyRequirements.Sum(s => s.ForDate(night.Date, constraints.IsHoliday(night.Date)).RequiredTotalCount);
                    var fromCurrentAssignees = solution.GetShiftAssignments(nightShift.ShiftId, night.Date).Count(a => !a.IsOnCall);
                    if (fromCurrentAssignees > fromDayReq
                        && IsFeasibleNightDate(solution, constraints, user, nightShift, target, holidayOnly: false, ignoreUserNightOnDate: false)
                        && HasSpecialtyCapacity(solution, constraints, nightShift, target, user.SpecialtyId))
                    {
                        if (userDelta < bestCombinedDelta - 0.01)
                        {
                            bestCombinedDelta = userDelta;
                            bestFrom = night;
                            bestTo = target;
                            swapUserId = null;
                            bestRequiresClearing = false;
                        }
                        continue;
                    }

                    var occupants = solution.GetShiftAssignments(nightShift.ShiftId, target)
                        .Where(a => !a.IsOnCall && a.UserId != user.UserId)
                        .ToList();
                    if (occupants.Count == 0)
                    {
                        continue;
                    }

                    foreach (var occupant in occupants)
                    {
                        var other = constraints.UserConstraints.FirstOrDefault(u => u.UserId == occupant.UserId);
                        if (other == null || other.ShiftType == ShiftTypes.FixedShift)
                        {
                            continue;
                        }

                        if (IsProtected(constraints, other.UserId, occupant))
                        {
                            continue;
                        }

                        if (ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, occupant))
                        {
                            continue;
                        }

                        // در صورتی که طرف مقابل سهمیه شب تعطیل دارد، نباید سهمیه او دچار کسری شود
                        if (other.ExactHolidayWeekendNightShiftCount.HasValue)
                        {
                            var toHol = constraints.IsHolidayWeekendNight(target);
                            var fromHol = constraints.IsHolidayWeekendNight(night.Date);
                            if (toHol && !fromHol)
                            {
                                var otherHols = solution.GetUserAllAssignments(other.UserId)
                                    .Count(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall && constraints.IsHolidayWeekendNight(a.Date));
                                if (otherHols <= other.ExactHolidayWeekendNightShiftCount.Value)
                                {
                                    continue;
                                }
                            }
                        }

                        if (other.ExactHolidayShiftCount.HasValue)
                        {
                            var toHol = constraints.IsHolidayWeekendNight(target) || constraints.IsHoliday(target);
                            var fromHol = constraints.IsHolidayWeekendNight(night.Date) || constraints.IsHoliday(night.Date);
                            if (toHol && !fromHol)
                            {
                                var otherTotalHol = HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, other.UserId);
                                if (otherTotalHol <= other.ExactHolidayShiftCount.Value)
                                {
                                    continue;
                                }
                            }
                        }

                        if (!HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, target, user.SpecialtyId, other.UserId)
                            || !HasSpecialtyCapacityIgnoring(solution, constraints, nightShift, night.Date.Date, other.SpecialtyId, user.UserId))
                        {
                            continue;
                        }

                        var otherNightsList = solution.GetUserAllAssignments(other.UserId)
                            .Where(a => a.ShiftLabel == ShiftLabel.Night && !a.IsOnCall)
                            .Select(a => a.Date.Date)
                            .ToList();
                        if (otherNightsList.Count < 2)
                        {
                            continue;
                        }

                        if (WouldBlockRequiredHolidayMorning(solution, constraints, other, night.Date.Date))
                        {
                            continue;
                        }

                        var directSwapOk = CanSwapNight(solution, constraints, user, other, night.Date.Date, target, nightShift, minGap);
                        var clearingSwapOk = !directSwapOk
                            && CanSwapNightWithClearing(solution, constraints, user, other, night.Date.Date, target, nightShift, minGap);

                        if (!directSwapOk && !clearingSwapOk)
                        {
                            continue;
                        }

                        var otherProjNights = otherNightsList.Where(d => d != target).Append(night.Date.Date).ToList();
                        var otherCurrentPen = otherNightsList.Count >= 2
                            ? CalculateSpreadPenalty(otherNightsList, constraints.StartDate, constraints.EndDate)
                            : 0.0;
                        var otherProjPen = otherProjNights.Count >= 2
                            ? CalculateSpreadPenalty(otherProjNights, constraints.StartDate, constraints.EndDate)
                            : 0.0;

                        var otherDelta = otherProjPen - otherCurrentPen;
                        var combinedDelta = userDelta + otherDelta;

                        var otherOrdered = otherProjNights.OrderBy(d => d).ToList();
                        var createsTightClusterForOther = false;
                        for (var k = 1; k < otherOrdered.Count; k++)
                        {
                            if ((otherOrdered[k] - otherOrdered[k - 1]).Days <= 2)
                            {
                                createsTightClusterForOther = true;
                                break;
                            }
                        }

                        // در صورتی که این جابه‌جایی برای همکار خوشه فشرده (فاصله ۱ روز استراحت) ایجاد کند، رد می‌شود
                        if (createsTightClusterForOther && otherOrdered.Count <= 8)
                        {
                            continue;
                        }

                        if (otherDelta > 120.0 || combinedDelta >= -0.01)
                        {
                            continue;
                        }

                        var isBetter = combinedDelta < bestCombinedDelta - 0.01
                            || (Math.Abs(combinedDelta - bestCombinedDelta) <= 0.01 && !clearingSwapOk && bestRequiresClearing);
                        if (!isBetter)
                        {
                            continue;
                        }

                        bestCombinedDelta = combinedDelta;
                        bestFrom = night;
                        bestTo = target;
                        swapUserId = other.UserId;
                        bestRequiresClearing = clearingSwapOk;
                    }
                }
            }


            if (bestFrom == null || bestTo == null)
            {
                return;
            }

            var respViolationsBefore = ShiftResponsibilityRules.IsApplicable(constraints)
                ? ShiftResponsibilityRules.GetViolations(solution, constraints).Count
                : 0;
            var underCapBefore = ShiftCoverageGuard.GetUnderCapacityViolations(solution, constraints).Count;
            var adjBefore = AdjacentShiftRestGuard.GetViolations(solution, constraints).Count;
            var consecBefore = MaxConsecutiveWorkdayRules.GetViolations(solution, constraints).Count;
            var coupledBefore = CoupledShiftRuleGuard.GetViolations(solution, constraints).Count;

            var fromDate = bestFrom.Date.Date;
            var toDate = bestTo.Value.Date;

            if (swapUserId.HasValue)
            {
                var other = constraints.UserConstraints.First(u => u.UserId == swapUserId.Value);
                var clearedUserAsgs = bestRequiresClearing
                    ? GetClearableConflictingForNight(solution, constraints, user, toDate)
                    : new List<SaShiftAssignment>();
                var clearedOtherAsgs = bestRequiresClearing
                    ? GetClearableConflictingForNight(solution, constraints, other, fromDate)
                    : new List<SaShiftAssignment>();

                var userWasSkeleton = solution.TryGetAssignment(user.UserId, nightShift.ShiftId, fromDate, out var userFromAss) && userFromAss.IsSkeleton;
                var swapWasSkeleton = solution.TryGetAssignment(swapUserId.Value, nightShift.ShiftId, toDate, out var swapToAss) && swapToAss.IsSkeleton;

                if (bestRequiresClearing)
                {
                    ClearConflictingForNight(solution, constraints, user, toDate);
                    ClearConflictingForNight(solution, constraints, other, fromDate);
                }

                solution.UnlockSkeletonAssignment(user.UserId, nightShift.ShiftId, fromDate);
                solution.UnlockSkeletonAssignment(swapUserId.Value, nightShift.ShiftId, toDate);
                solution.RemoveAssignment(user.UserId, nightShift.ShiftId, fromDate, force: true);
                solution.RemoveAssignment(swapUserId.Value, nightShift.ShiftId, toDate, force: true);
                solution.AddAssignment(user.UserId, nightShift.ShiftId, toDate, ShiftLabel.Night, false, isSkeleton: userWasSkeleton);
                solution.AddAssignment(swapUserId.Value, nightShift.ShiftId, fromDate, ShiftLabel.Night, false, isSkeleton: swapWasSkeleton);

                var localCleared = clearedUserAsgs.Concat(clearedOtherAsgs).ToList();
                var addedRefills = new List<SaShiftAssignment>();
                var localClearedSlots = localCleared
                    .Select(c => (c.ShiftId, Date: c.Date.Date, SpecialtyId: c.UserId == user.UserId ? user.SpecialtyId : other.SpecialtyId))
                    .Distinct()
                    .ToList();
                if (localClearedSlots.Count > 0)
                {
                    RefillClearedDaySlotsTracking(solution, constraints, localClearedSlots, addedRefills);
                }

                var breaksResp = ShiftResponsibilityRules.IsApplicable(constraints)
                    && ShiftResponsibilityRules.GetViolations(solution, constraints).Count > respViolationsBefore;
                var breaksUnderCap = localClearedSlots.Count > 0
                    && ShiftCoverageGuard.GetUnderCapacityViolations(solution, constraints).Count > underCapBefore;
                var breaksAdjOrConsec = AdjacentShiftRestGuard.GetViolations(solution, constraints).Count > adjBefore
                    || MaxConsecutiveWorkdayRules.GetViolations(solution, constraints).Count > consecBefore
                    || CoupledShiftRuleGuard.GetViolations(solution, constraints).Count > coupledBefore;

                if (!IsSlotManagerMixSatisfied(solution, constraints, nightShift, fromDate) ||
                    !IsSlotManagerMixSatisfied(solution, constraints, nightShift, toDate) ||
                    ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints) ||
                    breaksResp ||
                    breaksUnderCap ||
                    breaksAdjOrConsec)
                {
                    foreach (var added in addedRefills)
                    {
                        solution.RemoveAssignment(added.UserId, added.ShiftId, added.Date, force: true);
                    }
                    solution.UnlockSkeletonAssignment(user.UserId, nightShift.ShiftId, toDate);
                    solution.UnlockSkeletonAssignment(swapUserId.Value, nightShift.ShiftId, fromDate);
                    solution.RemoveAssignment(user.UserId, nightShift.ShiftId, toDate, force: true);
                    solution.RemoveAssignment(swapUserId.Value, nightShift.ShiftId, fromDate, force: true);
                    solution.AddAssignment(user.UserId, nightShift.ShiftId, fromDate, ShiftLabel.Night, false, isSkeleton: userWasSkeleton);
                    solution.AddAssignment(swapUserId.Value, nightShift.ShiftId, toDate, ShiftLabel.Night, false, isSkeleton: swapWasSkeleton);

                    foreach (var cleared in clearedUserAsgs.Concat(clearedOtherAsgs))
                    {
                        solution.AddAssignment(cleared.UserId, cleared.ShiftId, cleared.Date, cleared.ShiftLabel, cleared.IsOnCall, isSkeleton: cleared.IsSkeleton);
                    }
                    return;
                }
                else
                {
                    var morningShift = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == ShiftLabel.Morning);
                    if (morningShift != null)
                    {
                        if (user.NightRequiresMorning)
                        {
                            var oldMorning = solution.GetUserAssignments(user.UserId, fromDate)
                                .FirstOrDefault(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning && !IsProtected(constraints, user.UserId, a));
                            var canDropOldMorning = oldMorning != null
                                && (!user.ExactHolidayMorningShiftCount.HasValue
                                    || !constraints.IsHoliday(fromDate)
                                    || solution.GetUserAllAssignments(user.UserId).Count(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning && constraints.IsHoliday(a.Date)) > user.ExactHolidayMorningShiftCount.Value);
                            if (canDropOldMorning && oldMorning != null)
                            {
                                solution.UnlockSkeletonAssignment(user.UserId, oldMorning.ShiftId, fromDate);
                                solution.RemoveAssignment(user.UserId, oldMorning.ShiftId, fromDate, force: true);
                                clearedDaySlots.Add((oldMorning.ShiftId, fromDate, user.SpecialtyId));
                            }
                            if (!solution.GetUserAssignments(user.UserId, toDate).Any(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning)
                                && !user.UnavailableDates.Any(d => d.Date == toDate.Date)
                                && !user.UnavailableShiftSlots.Any(s => s.Date.Date == toDate.Date && s.ShiftLabel == ShiftLabel.Morning)
                                && HasSpecialtyCapacity(solution, constraints, morningShift, toDate, user.SpecialtyId))
                            {
                                solution.AddAssignment(user.UserId, morningShift.ShiftId, toDate, ShiftLabel.Morning, isOnCall: false);
                            }
                        }

                        if (other.NightRequiresMorning)
                        {
                            var oldMorning = solution.GetUserAssignments(other.UserId, toDate)
                                .FirstOrDefault(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning && !IsProtected(constraints, other.UserId, a));
                            if (oldMorning != null)
                            {
                                solution.UnlockSkeletonAssignment(other.UserId, oldMorning.ShiftId, toDate);
                                solution.RemoveAssignment(other.UserId, oldMorning.ShiftId, toDate, force: true);
                                clearedDaySlots.Add((oldMorning.ShiftId, toDate, other.SpecialtyId));
                            }
                            if (!solution.GetUserAssignments(other.UserId, fromDate).Any(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning)
                                && !other.UnavailableDates.Any(d => d.Date == fromDate.Date)
                                && !other.UnavailableShiftSlots.Any(s => s.Date.Date == fromDate.Date && s.ShiftLabel == ShiftLabel.Morning)
                                && HasSpecialtyCapacity(solution, constraints, morningShift, fromDate, other.SpecialtyId))
                            {
                                solution.AddAssignment(other.UserId, morningShift.ShiftId, fromDate, ShiftLabel.Morning, isOnCall: false);
                            }
                        }
                    }

                    foreach (var cleared in clearedUserAsgs)
                    {
                        clearedDaySlots.Add((cleared.ShiftId, cleared.Date.Date, user.SpecialtyId));
                    }
                    foreach (var cleared in clearedOtherAsgs)
                    {
                        clearedDaySlots.Add((cleared.ShiftId, cleared.Date.Date, other.SpecialtyId));
                    }
                }
            }
            else
            {
                var userWasSkeleton = solution.TryGetAssignment(user.UserId, nightShift.ShiftId, fromDate, out var userFromAss2) && userFromAss2.IsSkeleton;
                solution.UnlockSkeletonAssignment(user.UserId, nightShift.ShiftId, fromDate);
                solution.RemoveAssignment(user.UserId, nightShift.ShiftId, fromDate, force: true);
                solution.AddAssignment(user.UserId, nightShift.ShiftId, toDate, ShiftLabel.Night, false, isSkeleton: userWasSkeleton);

                var breaksRespSingle = (ShiftResponsibilityRules.IsApplicable(constraints)
                        && ShiftResponsibilityRules.GetViolations(solution, constraints).Count > respViolationsBefore)
                    || AdjacentShiftRestGuard.GetViolations(solution, constraints).Count > adjBefore
                    || MaxConsecutiveWorkdayRules.GetViolations(solution, constraints).Count > consecBefore
                    || CoupledShiftRuleGuard.GetViolations(solution, constraints).Count > coupledBefore;
                if (!IsSlotManagerMixSatisfied(solution, constraints, nightShift, fromDate) ||
                    !IsSlotManagerMixSatisfied(solution, constraints, nightShift, toDate) ||
                    ShiftCoverageGuard.HasAnyOverCapacity(solution, constraints) ||
                    breaksRespSingle)
                {
                    solution.UnlockSkeletonAssignment(user.UserId, nightShift.ShiftId, toDate);
                    solution.RemoveAssignment(user.UserId, nightShift.ShiftId, toDate, force: true);
                    solution.AddAssignment(user.UserId, nightShift.ShiftId, fromDate, ShiftLabel.Night, false, isSkeleton: userWasSkeleton);
                    return;
                }
            }
        }
    }

    private static bool CanSwapNightWithClearing(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        UserConstraint other,
        DateTime userFrom,
        DateTime userTo,
        ShiftRequirement nightShift,
        int minGap)
    {
        if (other.UnavailableDates.Any(d => d.Date == userFrom) ||
            user.UnavailableDates.Any(d => d.Date == userTo))
        {
            return false;
        }

        if (other.UnavailableShiftSlots.Any(s => s.Date.Date == userFrom && s.ShiftLabel == ShiftLabel.Night) ||
            user.UnavailableShiftSlots.Any(s => s.Date.Date == userTo && s.ShiftLabel == ShiftLabel.Night))
        {
            return false;
        }

        var userOtherNights = GetNights(solution, user.UserId)
            .Where(a => a.Date.Date != userFrom)
            .Select(a => a.Date.Date);
        if (userOtherNights.Any(d => Math.Abs((d - userTo).Days) <= minGap))
        {
            return false;
        }

        var otherMinGap = ResolveNightSpacingGap(constraints, other);
        var otherOtherNights = GetNights(solution, other.UserId)
            .Where(a => a.Date.Date != userTo)
            .Select(a => a.Date.Date);
        if (otherOtherNights.Any(d => Math.Abs((d - userFrom).Days) <= otherMinGap))
        {
            return false;
        }

        if (!ShiftEligibilityResolver.MayEverTakeLabel(other, ShiftLabel.Night)
            || !ShiftEligibilityResolver.MayEverTakeLabel(user, ShiftLabel.Night))
        {
            return false;
        }

        if (!CanClearConflictingForNightSafely(solution, constraints, user, userTo)
            || !CanClearConflictingForNightSafely(solution, constraints, other, userFrom))
        {
            return false;
        }

        if (!HasCoupledMorningSupportForNight(solution, constraints, user, userTo)
            || !HasCoupledMorningSupportForNight(solution, constraints, other, userFrom))
        {
            return false;
        }

        return CanAcceptNightAfterClearing(solution, constraints, user, nightShift, userTo, excludingNightDate: userFrom)
               && CanAcceptNightAfterClearing(solution, constraints, other, nightShift, userFrom, excludingNightDate: userTo);
    }

    private static bool CanSwapNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        UserConstraint other,
        DateTime userFrom,
        DateTime userTo,
        ShiftRequirement nightShift,
        int minGap)
    {
        if (other.UnavailableDates.Any(d => d.Date == userFrom) ||
            user.UnavailableDates.Any(d => d.Date == userTo))
        {
            return false;
        }

        if (other.UnavailableShiftSlots.Any(s => s.Date.Date == userFrom && s.ShiftLabel == ShiftLabel.Night) ||
            user.UnavailableShiftSlots.Any(s => s.Date.Date == userTo && s.ShiftLabel == ShiftLabel.Night))
        {
            return false;
        }

        if (AdjacentShiftRestRules.WouldConflict(
                solution.GetUserAllAssignments(user.UserId).Where(a => !(a.ShiftLabel == ShiftLabel.Night && a.Date.Date == userFrom)),
                userTo, ShiftLabel.Night, constraints, userId: user.UserId))
        {
            return false;
        }

        if (AdjacentShiftRestRules.WouldConflict(
                solution.GetUserAllAssignments(other.UserId).Where(a => !(a.ShiftLabel == ShiftLabel.Night && a.Date.Date == userTo)),
                userFrom, ShiftLabel.Night, constraints, userId: other.UserId))
        {
            return false;
        }

        var userOtherNights = GetNights(solution, user.UserId)
            .Where(a => a.Date.Date != userFrom)
            .Select(a => a.Date.Date);
        if (userOtherNights.Any(d => Math.Abs((d - userTo).Days) <= minGap))
        {
            return false;
        }

        var otherMinGap = ResolveNightSpacingGap(constraints, other);
        var otherOtherNights = GetNights(solution, other.UserId)
            .Where(a => a.Date.Date != userTo)
            .Select(a => a.Date.Date);
        if (otherOtherNights.Any(d => Math.Abs((d - userFrom).Days) <= otherMinGap))
        {
            return false;
        }

        var otherLabelsAtFrom = solution.GetUserAssignments(other.UserId, userFrom)
            .Where(a => !(a.ShiftLabel == ShiftLabel.Night && a.Date.Date == userFrom))
            .Select(a => a.ShiftLabel)
            .ToList();
        var otherMaxPerDay = GetMaxShiftsPerDay(constraints, other, userFrom);
        if (!DailyAssignmentRules.CanAddShift(otherLabelsAtFrom, ShiftLabel.Night, otherMaxPerDay)
            || !ShiftEligibilityResolver.IsAssignmentAllowed(other, otherLabelsAtFrom, ShiftLabel.Night, otherMaxPerDay, forbidDuplicateLabels: true, date: userFrom, rangeStartDate: constraints.StartDate))
        {
            return false;
        }

        var userLabelsAtTo = solution.GetUserAssignments(user.UserId, userTo)
            .Where(a => !(a.ShiftId == nightShift.ShiftId && a.Date.Date == userTo))
            .Select(a => a.ShiftLabel)
            .ToList();
        var userMaxPerDay = GetMaxShiftsPerDay(constraints, user, userTo);
        if (!DailyAssignmentRules.CanAddShift(userLabelsAtTo, ShiftLabel.Night, userMaxPerDay)
            || !ShiftEligibilityResolver.IsAssignmentAllowed(user, userLabelsAtTo, ShiftLabel.Night, userMaxPerDay, forbidDuplicateLabels: true, date: userTo, rangeStartDate: constraints.StartDate))
        {
            return false;
        }

        if (!HasCoupledMorningSupportForNight(solution, constraints, user, userTo)
            || !HasCoupledMorningSupportForNight(solution, constraints, other, userFrom))
        {
            return false;
        }

        return ShiftEligibilityResolver.MayEverTakeLabel(other, ShiftLabel.Night)
               && ShiftEligibilityResolver.MayEverTakeLabel(user, ShiftLabel.Night);
    }

    private static bool WouldBlockRequiredHolidayMorning(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime candidateNightDate)
    {
        if (!user.ExactHolidayMorningShiftCount.HasValue || user.ExactHolidayMorningShiftCount.Value <= 0)
        {
            return false;
        }

        var nextDay = candidateNightDate.Date.AddDays(1);
        if (!constraints.IsHoliday(nextDay))
        {
            return false;
        }

        var otherHolidayMornings = solution.GetUserAllAssignments(user.UserId)
            .Count(a => !a.IsOnCall
                        && a.ShiftLabel == ShiftLabel.Morning
                        && constraints.IsHoliday(a.Date)
                        && a.Date.Date != nextDay);
        return otherHolidayMornings < user.ExactHolidayMorningShiftCount.Value;
    }

    private static bool HasCoupledMorningSupportForNight(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime nightDate)
    {
        if (!user.NightRequiresMorning)
        {
            return true;
        }

        return solution.GetUserAssignments(user.UserId, nightDate)
            .Any(a => !a.IsOnCall && a.ShiftLabel == ShiftLabel.Morning);
    }

    public static List<DateTime> PickSpreadDates(
        IReadOnlyList<DateTime> candidates,
        IReadOnlyList<DateTime> alreadyOccupied,
        int needed,
        int minGapDays)
    {
        var result = new List<DateTime>();
        if (needed <= 0 || candidates.Count == 0)
        {
            return result;
        }

        var sorted = candidates.Select(d => d.Date).Distinct().OrderBy(d => d).ToList();
        var occupied = alreadyOccupied.Select(d => d.Date).ToHashSet();

        for (var i = 0; i < needed; i++)
        {
            var idealIdx = needed == 1
                ? (sorted.Count - 1) / 2.0
                : i * (sorted.Count - 1.0) / Math.Max(1, needed - 1);

            var pick = sorted
                .Select((d, idx) => (d, idx))
                .Where(x => !occupied.Contains(x.d) && !result.Contains(x.d))
                .Where(x => occupied.Concat(result).All(o => Math.Abs((x.d - o).Days) > minGapDays))
                .OrderBy(x => Math.Abs(x.idx - idealIdx))
                .ThenByDescending(x =>
                {
                    var others = occupied.Concat(result).ToList();
                    return others.Count == 0 ? 1000 : others.Min(o => Math.Abs((x.d - o).Days));
                })
                .Select(x => (DateTime?)x.d)
                .FirstOrDefault();

            if (pick == null)
            {
                pick = sorted
                    .Select((d, idx) => (d, idx))
                    .Where(x => !occupied.Contains(x.d) && !result.Contains(x.d))
                    .OrderBy(x => Math.Abs(x.idx - idealIdx))
                    .Select(x => (DateTime?)x.d)
                    .FirstOrDefault();
            }

            if (pick == null)
            {
                break;
            }

            result.Add(pick.Value);
        }

        return result;
    }

    private static bool IsFeasibleNightDate(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime date,
        bool holidayOnly,
        bool ignoreUserNightOnDate)
    {
        if (!IsPersonallyFeasibleNightDate(solution, constraints, user, nightShift, date, holidayOnly))
        {
            return false;
        }

        if (!ignoreUserNightOnDate && solution.HasAssignment(user.UserId, nightShift.ShiftId, date))
        {
            return false;
        }

        var existingLabels = solution.GetUserAssignments(user.UserId, date)
            .Where(a => !(ignoreUserNightOnDate && a.ShiftLabel == ShiftLabel.Night))
            .Where(a => !(a.Date.Date == date.Date && a.ShiftLabel == ShiftLabel.Evening && !IsProtected(constraints, user.UserId, a)))
            .Select(a => a.ShiftLabel)
            .ToList();
        var maxPerDay = GetMaxShiftsPerDay(constraints, user, date);
        if (!DailyAssignmentRules.CanAddShift(existingLabels, ShiftLabel.Night, maxPerDay))
        {
            return false;
        }

        if (!ShiftEligibilityResolver.IsAssignmentAllowed(
            user,
            existingLabels,
            ShiftLabel.Night,
            maxPerDay,
            forbidDuplicateLabels: true,
            date: date,
            rangeStartDate: constraints.StartDate))
        {
            return false;
        }

        var forAdjacency = AssignmentsIgnoringClearableForNight(solution, constraints, user, date)
            .Where(a => !(ignoreUserNightOnDate && a.ShiftLabel == ShiftLabel.Night && a.Date.Date == date.Date));
        if (AdjacentShiftRestRules.WouldConflict(
                forAdjacency,
                date,
                ShiftLabel.Night,
                constraints,
                ignoreShiftId: null,
                ignoreSettingsControlledAfterNight: false))
        {
            return false;
        }

        if (ShiftManagerRules.IsLevel1(user))
        {
            var existingL1 = solution.GetShiftAssignments(nightShift.ShiftId, date)
                .Count(a => !a.IsOnCall && ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)));
            if (existingL1 >= 1)
            {
                var anyDateWithoutL1 = AllCandidateDates(constraints, holidayOnly: false)
                    .Any(d => d != date && solution.GetShiftAssignments(nightShift.ShiftId, d)
                        .All(a => a.IsOnCall || !ShiftManagerRules.IsLevel1(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))));
                if (anyDateWithoutL1)
                {
                    return false;
                }
            }
        }
        else if (ShiftManagerRules.IsManager(user))
        {
            var existingManagers = solution.GetShiftAssignments(nightShift.ShiftId, date)
                .Count(a => !a.IsOnCall && ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)));
            if (existingManagers >= 2)
            {
                var anyDateWithout2Managers = AllCandidateDates(constraints, holidayOnly: false)
                    .Any(d => d != date && solution.GetShiftAssignments(nightShift.ShiftId, d)
                        .Count(a => !a.IsOnCall && ShiftManagerRules.IsManager(constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))) < 2);
                if (anyDateWithout2Managers)
                {
                    return false;
                }
            }
        }

        return HasSpecialtyCapacity(solution, constraints, nightShift, date, user.SpecialtyId);
    }

    private static bool IsPersonallyFeasibleNightDate(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement nightShift,
        DateTime date,
        bool holidayOnly,
        bool ignoreHolidayReservation = false)
    {
        if (holidayOnly && !constraints.IsHolidayWeekendNight(date))
        {
            return false;
        }

        // رزرو ظرفیت باقی‌مانده برای تکمیل حداقل شب تعطیل
        if (!ignoreHolidayReservation && !holidayOnly && user.ExactHolidayWeekendNightShiftCount.HasValue)
        {
            var holidayCount = GetNights(solution, user.UserId).Count(a => constraints.IsHolidayWeekendNight(a.Date));
            var totalCount = CountNights(solution, user.UserId);
            var remainingTotal = (user.ExactNightShiftCount ?? int.MaxValue) - totalCount;
            var remainingHoliday = user.ExactHolidayWeekendNightShiftCount.Value - holidayCount;
            if (!constraints.IsHolidayWeekendNight(date) && remainingHoliday > 0 && remainingTotal <= remainingHoliday)
            {
                return false;
            }
        }

        if (solution.HasAssignment(user.UserId, nightShift.ShiftId, date))
        {
            return false;
        }

        if (user.UnavailableDates.Any(d => d.Date == date.Date))
        {
            return false;
        }

        if (user.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == ShiftLabel.Night))
        {
            return false;
        }

        return ShiftEligibilityResolver.MayTakeLabelOnDate(user, ShiftLabel.Night, date, constraints.StartDate)
               && (HasNightQuotaDeficit(solution, user)
                   || !MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(
                       solution, constraints, user, date));
    }

    private static bool HasSpecialtyCapacity(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement nightShift,
        DateTime date,
        int specialtyId)
    {
        var isHoliday = constraints.IsHoliday(date);
        var totalRegular = solution.GetShiftAssignments(nightShift.ShiftId, date)
            .Count(a => !a.IsOnCall);
        var totalCapacity = nightShift.SpecialtyRequirements
            .Sum(r => r.ForDate(date, isHoliday).RequiredTotalCount);
        if (totalCapacity <= 0 || totalRegular >= totalCapacity)
        {
            return false;
        }

        var specialtyReq = nightShift.SpecialtyRequirements.FirstOrDefault(r => r.SpecialtyId == specialtyId)
                           ?? nightShift.SpecialtyRequirements.FirstOrDefault();
        if (specialtyReq == null)
        {
            return true;
        }

        var day = specialtyReq.ForDate(date, isHoliday);
        if (day.RequiredTotalCount <= 0)
        {
            return false;
        }

        var current = solution.GetShiftAssignments(nightShift.ShiftId, date)
            .Count(a => !a.IsOnCall &&
                        (GetSpecialty(constraints, a.UserId) == specialtyReq.SpecialtyId ||
                         (nightShift.SpecialtyRequirements.Count == 1 && GetSpecialty(constraints, a.UserId) <= 0)));
        return current < day.RequiredTotalCount;
    }

    private static int GetMaxShiftsPerDay(ShiftConstraints constraints, UserConstraint user = null, DateTime? date = null)
    {
        var baseMax = constraints.HardRules.EnforceMaxShiftsPerDay
            ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;
        if (user != null)
        {
            if ((user.HasCoupledShiftRules || (date.HasValue && UserWeeklyPatternRules.HasDateCoupledRule(user, date.Value))) && baseMax < 2)
            {
                baseMax = 2;
            }
            if (date.HasValue)
            {
                var approvedCount = user.RequiredShiftSlots.Count(s => s.Date.Date == date.Value.Date);
                return Math.Max(baseMax, approvedCount);
            }
        }
        return baseMax;
    }

    private static int GetSpecialty(ShiftConstraints constraints, int userId) =>
        constraints.UserConstraints.FirstOrDefault(u => u.UserId == userId)?.SpecialtyId ?? 0;

    /// <summary>
    /// فاصلهٔ حداقل بین شب‌ها (بر حسب اختلاف روز تقویمی که هنوز مجاز نیست).
    /// اگر «شب روز بعد از شب» مجاز باشد → ۰ (شب متوالی تا سقف MaxConsecutiveNightShifts).
    /// در غیر این صورت حداقل ۱: شب‌های مجاور ممنوع؛ الگوی N / استراحت / N مجاز است.
    /// </summary>
    private static int ResolveNightSpacingGap(ShiftConstraints constraints, UserConstraint user)
    {
        if (user.ResolveAllowNightShiftAfterNightShift(constraints.HardRules.AllowNightShiftAfterNightShift))
        {
            return 0;
        }

        return Math.Max(1, user.MinDaysBetweenNightShifts);
    }

    private static bool ViolatesNightSpacing(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime candidateDate,
        int minGap)
    {
        foreach (var nightDate in GetNights(solution, user.UserId).Select(a => a.Date.Date))
        {
            if (nightDate == candidateDate.Date)
            {
                continue;
            }

            if (Math.Abs((candidateDate.Date - nightDate).Days) <= minGap)
            {
                return true;
            }
        }

        if (minGap == 0 && WouldExceedMaxConsecutiveNights(solution, constraints, user, candidateDate))
        {
            return true;
        }

        return false;
    }

    private static bool WouldExceedMaxConsecutiveNights(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        DateTime candidateDate)
    {
        var maxRun = Math.Max(1, constraints.GlobalConstraints.MaxConsecutiveNightShifts);
        var nights = GetNights(solution, user.UserId)
            .Select(a => a.Date.Date)
            .Append(candidateDate.Date)
            .ToHashSet();

        var left = 0;
        for (var d = candidateDate.Date.AddDays(-1); nights.Contains(d); d = d.AddDays(-1))
        {
            left++;
        }

        var right = 0;
        for (var d = candidateDate.Date.AddDays(1); nights.Contains(d); d = d.AddDays(1))
        {
            right++;
        }

        return 1 + left + right > maxRun;
    }

    private static bool IsProtected(ShiftConstraints constraints, int userId, SaShiftAssignment assignment)
    {
        var user = constraints.UserConstraints.FirstOrDefault(u => u.UserId == userId);
        if (user == null)
        {
            return false;
        }

        return user.RequiredShiftSlots.Any(s =>
            s.Date.Date == assignment.Date.Date && s.ShiftLabel == assignment.ShiftLabel);
    }

    private static bool IsSticky(
        ShiftConstraints constraints,
        ShiftSolution solution,
        int userId,
        SaShiftAssignment assignment) =>
        IsProtected(constraints, userId, assignment)
        || ShiftManagerRules.IsCriticalForManagerMix(constraints, solution, assignment);

    public static double CalculateSpreadPenalty(
        IReadOnlyList<DateTime> nightDates,
        DateTime rangeStart,
        DateTime rangeEnd)
    {
        if (nightDates.Count < 2)
        {
            return 0;
        }

        var ordered = nightDates.Select(d => d.Date).Distinct().OrderBy(d => d).ToList();
        var spanDays = Math.Max(1, (rangeEnd.Date - rangeStart.Date).Days);
        var idealGap = spanDays / (double)(ordered.Count - 1);
        double penalty = 0;
        for (var i = 1; i < ordered.Count; i++)
        {
            var gap = (ordered[i] - ordered[i - 1]).Days;
            var deficit = idealGap - gap;
            if (deficit > 0)
            {
                penalty += deficit * deficit;
            }

            // جریمه مضاعف برای فاصله‌های بسیار کم (مثلاً فقط ۱ روز استراحت بین دو شب) وقتی امکان پخش هست
            if (gap <= 2 && idealGap >= 3.5)
            {
                penalty += 100.0;
            }
            else if (gap <= 3 && idealGap >= 5.0)
            {
                penalty += 40.0;
            }
        }

        // جریمه شدید برای تجمع ۳ شیفت شب یا بیشتر در یک پنجره ۷ روزه (مثلاً هفته آخر)
        if (idealGap >= 4.0 && ordered.Count >= 3)
        {
            for (var i = 0; i < ordered.Count; i++)
            {
                var windowEnd = ordered[i].AddDays(6);
                var countInWindow = ordered.Count(d => d >= ordered[i] && d <= windowEnd);
                if (countInWindow >= 3)
                {
                    penalty += (countInWindow - 2) * 150.0;
                }
            }
        }

        // جریمه فاصله‌های خالی طولانی در ابتدا و انتهای ماه
        var leadingGap = (ordered[0] - rangeStart.Date).Days;
        var trailingGap = (rangeEnd.Date - ordered[^1]).Days;
        var edgeDeficit = Math.Max(0, leadingGap - idealGap * 1.5) + Math.Max(0, trailingGap - idealGap * 1.5);
        if (edgeDeficit > 0)
        {
            penalty += edgeDeficit * 6.0;
        }

        var mid = rangeStart.Date.AddDays(spanDays / 2.0);
        var inFirstHalf = ordered.Count(d => d < mid);
        var imbalance = Math.Abs(inFirstHalf - (ordered.Count - inFirstHalf));
        penalty += imbalance * 8;

        return penalty;
    }


    private static bool IsSlotManagerMixSatisfied(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        DateTime date)
    {
        if (!ShiftManagerRules.IsApplicable(constraints))
        {
            return true;
        }

        var (requiredTotal, minLevel1) = ShiftManagerRules.GetRequirement(shiftReq, constraints);
        if (requiredTotal <= 0)
        {
            return true;
        }

        var assignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
            .Where(a => !a.IsOnCall)
            .Select(a => constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId))
            .Where(u => u != null)
            .Cast<UserConstraint>()
            .ToList();

        return ShiftManagerRules.IsSatisfied(assignees, requiredTotal, minLevel1);
    }
}
