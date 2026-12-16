using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;

/// <summary>
/// تضمین سهمیه دقیق صبح/عصر و حذف مازاد برای کاربران بدون fallback.
/// </summary>
public static class ExactDayShiftQuotaGuard
{
    public static void EnforceAll(ShiftSolution solution, ShiftConstraints constraints)
    {
        Enforce(solution, constraints, ShiftLabel.Morning);
        Enforce(solution, constraints, ShiftLabel.Evening);
    }

    public static void Enforce(ShiftSolution solution, ShiftConstraints constraints, ShiftLabel label)
    {
        if (label != ShiftLabel.Morning && label != ShiftLabel.Evening)
        {
            return;
        }

        var shiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == label);
        if (shiftReq == null)
        {
            return;
        }

        for (var pass = 0; pass < 5; pass++)
        {
            var deficits = OrderUsersByDeficit(solution, constraints, label).ToList();
            if (deficits.Count == 0) break;

            foreach (var user in deficits)
            {
                EnforceForUser(solution, constraints, user, shiftReq, label);
            }
        }

        TrimExcessWithoutFallback(solution, constraints, label);
    }

    public static List<string> GetViolations(ShiftSolution solution, ShiftConstraints constraints, ShiftLabel label)
    {
        var violations = new List<string>();
        foreach (var user in constraints.UserConstraints)
        {
            var exact = label == ShiftLabel.Morning ? user.ExactMorningShiftCount : user.ExactEveningShiftCount;
            var holidayExact = label == ShiftLabel.Morning
                ? user.ExactHolidayMorningShiftCount
                : user.ExactHolidayEveningShiftCount;

            var total = DayShiftQuotaEligibility.CountLabel(solution, user.UserId, label);
            if (exact.HasValue && total < exact.Value)
            {
                violations.Add(
                    $"User {user.UserId} minimum {label} quota not met ({total}/{exact.Value}).");
            }

            if (holidayExact.HasValue)
            {
                var holidayCount = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, label);
                if (holidayCount < holidayExact.Value)
                {
                    var diag = DiagnoseHolidayBlockers(solution, constraints, user, label);
                    violations.Add(
                        $"User {user.UserId} minimum holiday {label} quota not met ({holidayCount}/{holidayExact.Value}). [{diag}]");
                }
            }
        }

        return violations;
    }

    public static List<string> GetFallbackPoolWarnings(ShiftSolution solution, ShiftConstraints constraints)
    {
        var warnings = new List<string>();
        foreach (var label in new[] { ShiftLabel.Morning, ShiftLabel.Evening })
        {
            var shiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == label);
            if (shiftReq == null)
            {
                continue;
            }

            var dates = EnumerateDates(constraints).ToList();
            foreach (var date in dates)
            {
                foreach (var specialtyReq in shiftReq.SpecialtyRequirements)
                {
                    var day = specialtyReq.ForDate(date, constraints.IsHoliday(date));
                    var needed = day.RequiredTotalCount;
                    if (needed <= 0)
                    {
                        continue;
                    }

                    var current = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                        .Count(a => !a.IsOnCall &&
                                    constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)?.SpecialtyId
                                    == specialtyReq.SpecialtyId);
                    var missing = needed - current;
                    if (missing <= 0)
                    {
                        continue;
                    }

                    var eligible = constraints.UserConstraints.Count(u =>
                        u.IsActive &&
                        u.SpecialtyId == specialtyReq.SpecialtyId &&
                        DayShiftQuotaEligibility.CanAssignInCoverageFill(solution, constraints, u, label, date));
                    if (eligible == 0)
                    {
                        warnings.Add(
                            $"No fallback-eligible users for {label} on {date:yyyy-MM-dd} specialty {specialtyReq.SpecialtyId} ({missing} slot(s) open).");
                    }
                }
            }
        }

        return warnings.Distinct().ToList();
    }

    private static IEnumerable<UserConstraint> OrderUsersByDeficit(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftLabel label) =>
        constraints.UserConstraints
            .Where(u => HasAnyQuota(u, label))
            .Select(u =>
            {
                var total = DayShiftQuotaEligibility.CountLabel(solution, u.UserId, label);
                var holiday = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, u.UserId, label);
                var holidayDeficit = Math.Max(0, (GetHolidayExact(u, label) ?? 0) - holiday);
                var totalDeficit = Math.Max(0, (GetExactTotal(u, label) ?? 0) - total);
                return (User: u, HolidayDeficit: holidayDeficit, TotalDeficit: totalDeficit);
            })
            .Where(x => x.HolidayDeficit > 0 || x.TotalDeficit > 0)
            .OrderByDescending(x => x.HolidayDeficit)
            .ThenByDescending(x => x.TotalDeficit)
            .Select(x => x.User);

    private static void EnforceForUser(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement shiftReq,
        ShiftLabel label)
    {
        var targetTotal = GetExactTotal(user, label);
        var targetHoliday = GetHolidayExact(user, label);
        var total = DayShiftQuotaEligibility.CountLabel(solution, user.UserId, label);

        if (targetHoliday.HasValue)
        {
            var holidayCount = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, label);
            var holidayNeed = targetHoliday.Value - holidayCount;
            if (holidayNeed > 0)
            {
                var room = targetTotal.HasValue ? Math.Max(0, targetTotal.Value - total) : holidayNeed;
                if (room > 0)
                {
                    TryFill(solution, constraints, user, shiftReq, label, Math.Min(holidayNeed, room), holidayOnly: true);
                }

                holidayCount = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, label);
                holidayNeed = targetHoliday.Value - holidayCount;
                if (holidayNeed > 0)
                {
                    TrySwapHoliday(solution, constraints, user, shiftReq, label, holidayNeed);
                }
            }
        }

        total = DayShiftQuotaEligibility.CountLabel(solution, user.UserId, label);
        if (targetTotal.HasValue)
        {
            var need = targetTotal.Value - total;
            if (need > 0)
            {
                TryFill(solution, constraints, user, shiftReq, label, need, holidayOnly: false);
            }
        }
    }

    private static void TryFill(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement shiftReq,
        ShiftLabel label,
        int needed,
        bool holidayOnly)
    {
        if (needed <= 0)
        {
            return;
        }

        foreach (var date in EnumerateDates(constraints))
        {
            if (holidayOnly && !constraints.IsHoliday(date))
            {
                continue;
            }

            if (!holidayOnly && constraints.IsHoliday(date) && GetHolidayExact(user, label).HasValue)
            {
                var holidayCount = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, label);
                if (holidayCount >= GetHolidayExact(user, label)!.Value)
                {
                    continue;
                }
            }

            if (solution.HasAssignment(user.UserId, shiftReq.ShiftId, date))
            {
                continue;
            }

            if (!CanPlace(solution, constraints, user, shiftReq, label, date))
            {
                continue;
            }

            var specialtyReq = shiftReq.SpecialtyRequirements.FirstOrDefault(s => s.SpecialtyId == user.SpecialtyId);
            if (specialtyReq == null)
            {
                continue;
            }

            var day = specialtyReq.ForDate(date, constraints.IsHoliday(date));
            if (day.RequiredTotalCount <= 0)
            {
                continue;
            }

            var current = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                .Count(a => !a.IsOnCall &&
                            constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)?.SpecialtyId
                            == user.SpecialtyId);
            if (current >= day.RequiredTotalCount)
            {
                continue;
            }

            solution.AddAssignment(user.UserId, shiftReq.ShiftId, date, label, isOnCall: false);
            needed--;
            if (needed <= 0)
            {
                break;
            }
        }
    }

    private static void TrySwapHoliday(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement shiftReq,
        ShiftLabel label,
        int needed)
    {
        if (needed <= 0)
        {
            return;
        }

        var specialtyReq = shiftReq.SpecialtyRequirements.FirstOrDefault(s => s.SpecialtyId == user.SpecialtyId);
        if (specialtyReq == null)
        {
            return;
        }

        var targetTotal = GetExactTotal(user, label);
        foreach (var date in EnumerateDates(constraints).Where(constraints.IsHoliday))
        {
            if (needed <= 0)
            {
                break;
            }

            if (solution.HasAssignment(user.UserId, shiftReq.ShiftId, date))
            {
                continue;
            }

            if (!CanPlace(solution, constraints, user, shiftReq, label, date))
            {
                continue;
            }

            var day = specialtyReq.ForDate(date, isHoliday: true);
            if (day.RequiredTotalCount <= 0)
            {
                continue;
            }

            var candidates = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                .Where(a => !a.IsOnCall && a.UserId != user.UserId)
                .Select(a => new
                {
                    Assignment = a,
                    Donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)
                })
                .Where(x => x.Donor != null &&
                            x.Donor.SpecialtyId == user.SpecialtyId &&
                            !IsProtected(solution, constraints, x.Donor, x.Assignment))
                .Select(x =>
                {
                    var donorHoliday = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, x.Donor!.UserId, label);
                    var donorHolidayMin = GetHolidayExact(x.Donor, label) ?? 0;
                    return new { x.Assignment, x.Donor, Surplus = donorHoliday - donorHolidayMin };
                })
                .Where(x => x.Surplus > 0)
                .OrderByDescending(x => x.Surplus)
                .ToList();

            var chosen = candidates.FirstOrDefault();
            if (chosen == null)
            {
                continue;
            }

            var total = DayShiftQuotaEligibility.CountLabel(solution, user.UserId, label);
            var userNonHoliday = TryFindRemovableNonHoliday(solution, constraints, user, label, targetTotal, total);
            if (targetTotal.HasValue && total >= targetTotal.Value && userNonHoliday == null)
            {
                continue;
            }

            if (!solution.RemoveAssignment(chosen.Donor!.UserId, shiftReq.ShiftId, date))
            {
                continue;
            }

            if (userNonHoliday != null)
            {
                solution.RemoveAssignment(user.UserId, userNonHoliday.ShiftId, userNonHoliday.Date);
                if (!solution.HasAssignment(chosen.Donor.UserId, userNonHoliday.ShiftId, userNonHoliday.Date) &&
                    CanPlace(solution, constraints, chosen.Donor, shiftReq, label, userNonHoliday.Date))
                {
                    solution.AddAssignment(chosen.Donor.UserId, userNonHoliday.ShiftId, userNonHoliday.Date, label, isOnCall: false);
                }
            }

            solution.AddAssignment(user.UserId, shiftReq.ShiftId, date, label, isOnCall: false);
            needed--;
        }

        if (needed > 0)
        {
            TryTwoStepSwapHoliday(solution, constraints, user, shiftReq, label, targetTotal, ref needed, withConsecutiveRelief: false);
        }

        if (needed > 0)
        {
            TrySwapHolidayWithConsecutiveRelief(solution, constraints, user, shiftReq, label, targetTotal, ref needed);
        }

        if (needed > 0)
        {
            TryTwoStepSwapHoliday(solution, constraints, user, shiftReq, label, targetTotal, ref needed, withConsecutiveRelief: true);
        }
    }

    private static void TryTwoStepSwapHoliday(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement shiftReq,
        ShiftLabel label,
        int? targetTotal,
        ref int needed,
        bool withConsecutiveRelief)
    {
        var holidays = EnumerateDates(constraints).Where(constraints.IsHoliday).ToList();
        foreach (var date1 in holidays)
        {
            if (needed <= 0)
            {
                break;
            }

            if (solution.HasAssignment(user.UserId, shiftReq.ShiftId, date1) ||
                !CanPlace(solution, constraints, user, shiftReq, label, date1, ignoreMaxConsecutive: withConsecutiveRelief))
            {
                continue;
            }

            SaShiftAssignment? relief = null;
            if (withConsecutiveRelief && MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(solution, constraints, user, date1))
            {
                relief = FindConsecutiveReliefShift(solution, constraints, user, label, date1);
                if (relief == null)
                {
                    continue;
                }
            }

            var bridges = solution.GetShiftAssignments(shiftReq.ShiftId, date1)
                .Where(a => !a.IsOnCall && a.UserId != user.UserId)
                .Select(a => new
                {
                    Assignment = a,
                    Bridge = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)
                })
                .Where(x => x.Bridge != null &&
                            x.Bridge.SpecialtyId == user.SpecialtyId &&
                            !IsProtected(solution, constraints, x.Bridge, x.Assignment))
                .ToList();

            foreach (var b in bridges)
            {
                if (needed <= 0)
                {
                    break;
                }

                var bridge = b.Bridge!;
                var total = DayShiftQuotaEligibility.CountLabel(solution, user.UserId, label);
                var userNonHoliday = relief != null && relief.ShiftLabel == label
                    ? relief
                    : TryFindRemovableNonHoliday(solution, constraints, user, label, targetTotal, total);
                if (targetTotal.HasValue && total >= targetTotal.Value && userNonHoliday == null)
                {
                    continue;
                }

                var swapped = false;
                foreach (var date2 in holidays)
                {
                    if (date2 == date1 ||
                        solution.HasAssignment(bridge.UserId, shiftReq.ShiftId, date2) ||
                        !CanPlace(solution, constraints, bridge, shiftReq, label, date2))
                    {
                        continue;
                    }

                    var donorMatch = solution.GetShiftAssignments(shiftReq.ShiftId, date2)
                        .Where(a => !a.IsOnCall && a.UserId != user.UserId && a.UserId != bridge.UserId)
                        .Select(a => new
                        {
                            Assignment = a,
                            Donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)
                        })
                        .Where(x => x.Donor != null &&
                                    x.Donor.SpecialtyId == user.SpecialtyId &&
                                    !IsProtected(solution, constraints, x.Donor, x.Assignment))
                        .Select(x =>
                        {
                            var donorHoliday = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, x.Donor!.UserId, label);
                            var donorHolidayMin = GetHolidayExact(x.Donor, label) ?? 0;
                            return new { x.Assignment, x.Donor, Surplus = donorHoliday - donorHolidayMin };
                        })
                        .Where(x => x.Surplus > 0)
                        .OrderByDescending(x => x.Surplus)
                        .FirstOrDefault();

                    if (donorMatch == null)
                    {
                        continue;
                    }

                    if (!solution.RemoveAssignment(bridge.UserId, shiftReq.ShiftId, date1))
                    {
                        continue;
                    }

                    if (!solution.RemoveAssignment(donorMatch.Donor!.UserId, shiftReq.ShiftId, date2))
                    {
                        solution.AddAssignment(bridge.UserId, shiftReq.ShiftId, date1, label, isOnCall: false);
                        continue;
                    }

                    if (relief != null && (userNonHoliday == null || relief.Date != userNonHoliday.Date || relief.ShiftId != userNonHoliday.ShiftId))
                    {
                        solution.RemoveAssignment(user.UserId, relief.ShiftId, relief.Date);
                    }

                    if (userNonHoliday != null)
                    {
                        solution.RemoveAssignment(user.UserId, userNonHoliday.ShiftId, userNonHoliday.Date);
                        if (!solution.HasAssignment(donorMatch.Donor.UserId, userNonHoliday.ShiftId, userNonHoliday.Date) &&
                            CanPlace(solution, constraints, donorMatch.Donor, shiftReq, label, userNonHoliday.Date))
                        {
                            solution.AddAssignment(donorMatch.Donor.UserId, userNonHoliday.ShiftId, userNonHoliday.Date, label, isOnCall: false);
                        }
                    }

                    solution.AddAssignment(user.UserId, shiftReq.ShiftId, date1, label, isOnCall: false);
                    solution.AddAssignment(bridge.UserId, shiftReq.ShiftId, date2, label, isOnCall: false);
                    needed--;
                    swapped = true;
                    break;
                }

                if (swapped)
                {
                    break;
                }
            }
        }
    }

    private static void TrySwapHolidayWithConsecutiveRelief(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement shiftReq,
        ShiftLabel label,
        int? targetTotal,
        ref int needed)
    {
        foreach (var date in EnumerateDates(constraints).Where(constraints.IsHoliday))
        {
            if (needed <= 0)
            {
                break;
            }

            if (solution.HasAssignment(user.UserId, shiftReq.ShiftId, date) ||
                !CanPlace(solution, constraints, user, shiftReq, label, date, ignoreMaxConsecutive: true))
            {
                continue;
            }

            if (!MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(solution, constraints, user, date))
            {
                continue;
            }

            var donorMatch = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                .Where(a => !a.IsOnCall && a.UserId != user.UserId)
                .Select(a => new
                {
                    Assignment = a,
                    Donor = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId)
                })
                .Where(x => x.Donor != null &&
                            x.Donor.SpecialtyId == user.SpecialtyId &&
                            !IsProtected(solution, constraints, x.Donor, x.Assignment))
                .Select(x =>
                {
                    var donorHoliday = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, x.Donor!.UserId, label);
                    var donorHolidayMin = GetHolidayExact(x.Donor, label) ?? 0;
                    return new { x.Assignment, x.Donor, Surplus = donorHoliday - donorHolidayMin };
                })
                .Where(x => x.Surplus > 0)
                .OrderByDescending(x => x.Surplus)
                .FirstOrDefault();

            if (donorMatch == null)
            {
                continue;
            }

            // Find an unprotected non-holiday shift of `user` near `date` whose removal clears the consecutive-workday block
            var relief = FindConsecutiveReliefShift(solution, constraints, user, label, date);
            if (relief == null)
            {
                continue;
            }

            if (!solution.RemoveAssignment(donorMatch.Donor!.UserId, shiftReq.ShiftId, date))
            {
                continue;
            }

            solution.RemoveAssignment(user.UserId, relief.ShiftId, relief.Date);
            if (relief.ShiftLabel == label &&
                !solution.HasAssignment(donorMatch.Donor.UserId, relief.ShiftId, relief.Date) &&
                CanPlace(solution, constraints, donorMatch.Donor, shiftReq, label, relief.Date))
            {
                solution.AddAssignment(donorMatch.Donor.UserId, relief.ShiftId, relief.Date, label, isOnCall: false);
            }

            solution.AddAssignment(user.UserId, shiftReq.ShiftId, date, label, isOnCall: false);
            needed--;
        }
    }

    private static SaShiftAssignment? FindConsecutiveReliefShift(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftLabel label,
        DateTime date)
    {
        var nearNonHolidays = solution.GetUserAllAssignments(user.UserId)
            .Where(a => !a.IsOnCall &&
                        !constraints.IsHoliday(a.Date) &&
                        !IsProtected(solution, constraints, user, a) &&
                        Math.Abs((a.Date.Date - date.Date).Days) <= Math.Max(1, user.MaxConsecutiveShifts))
            .OrderByDescending(a => a.ShiftLabel == label ? 1 : 0)
            .ThenBy(a => Math.Abs((a.Date.Date - date.Date).Days))
            .ToList();

        foreach (var candidate in nearNonHolidays)
        {
            solution.RemoveAssignment(user.UserId, candidate.ShiftId, candidate.Date);
            var ok = !MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(solution, constraints, user, date);
            solution.AddAssignment(user.UserId, candidate.ShiftId, candidate.Date, candidate.ShiftLabel, candidate.IsOnCall);
            if (ok)
            {
                return candidate;
            }
        }

        return null;
    }

    private static SaShiftAssignment? TryFindRemovableNonHoliday(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftLabel label,
        int? targetTotal,
        int currentTotal)
    {
        if (!targetTotal.HasValue || currentTotal < targetTotal.Value)
        {
            return null;
        }

        return solution.GetUserAllAssignments(user.UserId)
            .Where(a => a.ShiftLabel == label &&
                        !a.IsOnCall &&
                        !constraints.IsHoliday(a.Date) &&
                        !IsProtected(solution, constraints, user, a))
            .OrderByDescending(a => a.Date)
            .FirstOrDefault();
    }

    private static void TrimExcessWithoutFallback(
        ShiftSolution solution,
        ShiftConstraints constraints,
        ShiftLabel label)
    {
        foreach (var user in constraints.UserConstraints.Where(u => HasAnyQuota(u, label)))
        {
            var max = DayShiftQuotaEligibility.GetMaxAllowedTotal(user, label);
            if (max == int.MaxValue)
            {
                continue;
            }

            while (DayShiftQuotaEligibility.CountLabel(solution, user.UserId, label) > max)
            {
                var removable = solution.GetUserAllAssignments(user.UserId)
                    .Where(a => a.ShiftLabel == label && !a.IsOnCall)
                    .Where(a => !IsProtected(solution, constraints, user, a) && !solution.IsLockedSkeleton(a.UserId, a.ShiftId, a.Date))
                    .OrderByDescending(a => constraints.IsHoliday(a.Date) ? 0 : 1)
                    .ThenByDescending(a => a.Date)
                    .FirstOrDefault();
                if (removable == null)
                {
                    break;
                }

                var removed = solution.RemoveAssignment(removable.UserId, removable.ShiftId, removable.Date);
                if (!removed)
                {
                    break;
                }
            }
        }
    }

    private static bool CanPlace(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftRequirement shiftReq,
        ShiftLabel label,
        DateTime date,
        bool ignoreMaxConsecutive = false)
    {
        if (HolidayQuotaRules.IsHolidayShiftForbidden(user, constraints, date, label, shiftReq.ShiftId))
        {
            return false;
        }

        var holidayExact = GetHolidayExact(user, label);
        var needsHolidayLabel = holidayExact.HasValue &&
            DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, user.UserId, label) < holidayExact.Value;

        if (!needsHolidayLabel && user.ExactHolidayShiftCount.HasValue && constraints.IsHoliday(date))
        {
            var total = HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, user.UserId);
            var fallback = label == ShiftLabel.Morning ? user.MorningHolidayFallbackParticipation : user.EveningHolidayFallbackParticipation;
            if (total >= user.ExactHolidayShiftCount.Value && fallback != true)
            {
                return false;
            }
        }

        if (!ShiftEligibilityResolver.MayTakeLabelOnDate(user, label, date))
        {
            return false;
        }

        if (user.UnavailableDates.Any(d => d.Date == date.Date))
        {
            return false;
        }

        if (user.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == label))
        {
            return false;
        }

        var existing = solution.GetUserAssignments(user.UserId, date).Select(a => a.ShiftLabel).ToList();
        var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
            ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;
        var approvedCount = user.RequiredShiftSlots.Count(s => s.Date.Date == date.Date);
        var effectiveMax = Math.Max(maxPerDay, approvedCount);
        var trialLabels = existing.Append(label).Distinct().ToList();
        if (user.CanBypassMaxShiftsPerDay(trialLabels, date) && effectiveMax < 2)
        {
            effectiveMax = 2;
        }
        if (!DailyAssignmentRules.CanAddShift(
                existing, label, effectiveMax, constraints.HardRules.ForbidDuplicateDailyAssignments))
        {
            return false;
        }

        if (!ShiftEligibilityResolver.IsAssignmentAllowed(
                user,
                existing,
                label,
                effectiveMax,
                constraints.HardRules.ForbidDuplicateDailyAssignments,
                date,
                constraints.StartDate))
        {
            return false;
        }

        return !AdjacentShiftRestRules.WouldConflict(
            solution.GetUserAllAssignments(user.UserId), date, label, constraints)
               && (ignoreMaxConsecutive || !MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(
                   solution, constraints, user, date));
    }

    private static bool IsProtected(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        SaShiftAssignment assignment) =>
        solution.IsLockedSkeleton(assignment.UserId, assignment.ShiftId, assignment.Date)
        || assignment.IsSkeleton
        || ApprovedRequestGuard.IsApprovedRequiredSlot(
            user, assignment.Date, assignment.ShiftLabel, assignment.ShiftId)
        || IsCoupledAssignment(solution, user, assignment);

    private static bool IsCoupledAssignment(ShiftSolution solution, UserConstraint user, SaShiftAssignment assignment)
    {
        if (!user.HasCoupledShiftRules) return false;
        var labels = solution.GetUserAssignments(user.UserId, assignment.Date).Select(a => a.ShiftLabel).ToList();
        if (assignment.ShiftLabel == ShiftLabel.Morning)
        {
            if ((user.MorningRequiresEvening || user.EveningRequiresMorning) && labels.Contains(ShiftLabel.Evening)) return true;
            if ((user.MorningRequiresNight || user.NightRequiresMorning) && labels.Contains(ShiftLabel.Night)) return true;
        }
        else if (assignment.ShiftLabel == ShiftLabel.Evening)
        {
            if ((user.MorningRequiresEvening || user.EveningRequiresMorning) && labels.Contains(ShiftLabel.Morning)) return true;
        }
        else if (assignment.ShiftLabel == ShiftLabel.Night)
        {
            if ((user.MorningRequiresNight || user.NightRequiresMorning) && labels.Contains(ShiftLabel.Morning)) return true;
        }
        return false;
    }

    private static bool HasAnyQuota(UserConstraint user, ShiftLabel label) =>
        label == ShiftLabel.Morning
            ? user.HasExactMorningQuota || user.ExactHolidayMorningShiftCount.HasValue
            : user.HasExactEveningQuota || user.ExactHolidayEveningShiftCount.HasValue;

    private static int? GetExactTotal(UserConstraint user, ShiftLabel label) =>
        label == ShiftLabel.Morning ? user.ExactMorningShiftCount : user.ExactEveningShiftCount;

    private static int? GetHolidayExact(UserConstraint user, ShiftLabel label) =>
        label == ShiftLabel.Morning ? user.ExactHolidayMorningShiftCount : user.ExactHolidayEveningShiftCount;

    private static string DiagnoseHolidayBlockers(
        ShiftSolution solution,
        ShiftConstraints constraints,
        UserConstraint user,
        ShiftLabel label)
    {
        var shiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftLabel == label);
        if (shiftReq == null) return "NoShiftReq";

        var parts = new List<string>();
        foreach (var date in EnumerateDates(constraints).Where(constraints.IsHoliday))
        {
            string reason;
            if (solution.HasAssignment(user.UserId, shiftReq.ShiftId, date))
            {
                reason = "HasShift";
            }
            else if (HolidayQuotaRules.IsHolidayShiftForbidden(user, constraints, date, label, shiftReq.ShiftId))
            {
                reason = "Forbidden";
            }
            else if (!ShiftEligibilityResolver.MayTakeLabelOnDate(user, label, date))
            {
                reason = "Ineligible";
            }
            else if (user.UnavailableDates.Any(d => d.Date == date.Date) ||
                     user.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == label))
            {
                reason = "Unavailable";
            }
            else if (!CanPlace(solution, constraints, user, shiftReq, label, date, ignoreMaxConsecutive: true))
            {
                var existing = solution.GetUserAssignments(user.UserId, date).Select(a => a.ShiftLabel).ToList();
                if (AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(user.UserId), date, label, constraints))
                    reason = "AdjRest";
                else if (existing.Count > 0)
                    reason = $"MaxPerDay({string.Join("+", existing)})";
                else
                    reason = "Eligibility";
            }
            else if (MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(solution, constraints, user, date))
            {
                reason = "MaxConsec";
            }
            else
            {
                var donors = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                    .Where(a => !a.IsOnCall && a.UserId != user.UserId)
                    .Select(a =>
                    {
                        var d = constraints.UserConstraints.FirstOrDefault(u => u.UserId == a.UserId);
                        if (d == null) return $"U{a.UserId}:Null";
                        var prot = IsProtected(solution, constraints, d, a);
                        var dHol = DayShiftQuotaEligibility.CountHolidayLabel(solution, constraints, d.UserId, label);
                        var dMin = GetHolidayExact(d, label) ?? 0;
                        return $"U{d.UserId}(S={dHol - dMin},Prot={prot},Skel={a.IsSkeleton},Lock={solution.IsLockedSkeleton(a.UserId, a.ShiftId, a.Date)})";
                    });
                reason = "CanPlaceOK|Donors=" + string.Join(",", donors);
            }

            parts.Add($"{date:MM-dd}:{reason}");
        }

        return string.Join("; ", parts);
    }

    private static IEnumerable<DateTime> EnumerateDates(ShiftConstraints constraints) =>
        Enumerable.Range(0, (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1)
            .Select(i => constraints.StartDate.Date.AddDays(i));
}
