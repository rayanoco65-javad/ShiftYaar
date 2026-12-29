using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;

/// <summary>
/// حذف انتساب‌هایی که با مجوز نوع شیفت کاربر سازگار نیستند.
/// </summary>
public static class ShiftEligibilityGuard
{
    public static void StripIneligibleAssignments(ShiftSolution solution, ShiftConstraints constraints)
    {
        foreach (var assignment in solution.Assignments.Values.ToList())
        {
            if (!IsAssignmentEligible(solution, constraints, assignment))
            {
                solution.UnlockSkeletonAssignment(assignment.UserId, assignment.ShiftId, assignment.Date);
                solution.RemoveAssignment(assignment.UserId, assignment.ShiftId, assignment.Date, force: true);
            }
        }
    }

    public static List<string> GetViolations(ShiftSolution solution, ShiftConstraints constraints)
    {
        var violations = new List<string>();

        foreach (var assignment in solution.Assignments.Values)
        {
            var user = constraints.UserConstraints.FirstOrDefault(u => u.UserId == assignment.UserId);
            if (user == null)
            {
                continue;
            }

            var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
                ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
                : 2;
            var approvedCount = user.RequiredShiftSlots.Count(s => s.Date.Date == assignment.Date.Date);
            var effectiveMax = Math.Max(maxPerDay, approvedCount);
            var dayAssignments = solution.GetUserAssignments(user.UserId, assignment.Date).ToList();
            var dayLabels = dayAssignments.Select(a => a.ShiftLabel).Distinct().ToList();
            if (user != null && user.CanBypassMaxShiftsPerDay(dayLabels, assignment.Date) && effectiveMax < 2)
            {
                effectiveMax = 2;
            }
            if (MaxShiftsPerDayRules.WouldExceedDailyLimit(dayAssignments.Count - 1, effectiveMax, constraints.HardRules.EnforceMaxShiftsPerDay)
                && dayAssignments.Count > effectiveMax)
            {
                violations.Add(
                    $"سقف شیفت روزانه: کاربر {user.UserId} ({user.UserName}) در {assignment.Date:yyyy-MM-dd} بیش از {effectiveMax} شیفت دارد. {MaxShiftsPerDayRules.SecondShiftBlockedMessage}");
                continue;
            }

            if (!IsAssignmentEligible(solution, constraints, assignment))
            {
                if (assignment.ShiftLabel == ShiftLabel.Night &&
                    !UserWeeklyPatternRules.IsNightAllowedOnWeekday(user, assignment.Date))
                {
                    violations.Add(
                        $"محدودیت روزهای مجاز شب نقض شد: کاربر {user.UserId} ({user.UserName}) در تاریخ {assignment.Date:yyyy-MM-dd} ({assignment.Date.DayOfWeek}) مجاز به دریافت شیفت شب نیست.");
                }
                else if (UserWeeklyPatternRules.GetMatchingWeeklyDayPattern(user, assignment.Date) != null ||
                         UserWeeklyPatternRules.GetOddEvenPatternForDate(user, assignment.Date).HasValue)
                {
                    violations.Add(
                        $"الگوی هفتگی/زوج-فرد نقض شد: کاربر {user.UserId} ({user.UserName}) طبق درخواست تأییدشده مجاز به دریافت {assignment.ShiftLabel} در تاریخ {assignment.Date:yyyy-MM-dd} نیست.");
                }
                else if (user.IsWeeklyAlternatingActive && user.FirstWeekShiftLabel.HasValue
                    && (assignment.ShiftLabel == ShiftLabel.Morning || assignment.ShiftLabel == ShiftLabel.Evening))
                {
                    var refStart = constraints.StartDate != default ? constraints.StartDate : ShiftModel.Services.WeeklyAlternatingShiftService.GetPersianMonthStart(assignment.Date);
                    var weekNum = ShiftModel.Services.WeeklyAlternatingShiftService.GetWeekNumber(assignment.Date, refStart);
                    var allowed = ShiftModel.Services.WeeklyAlternatingShiftService.GetAllowedDayShift(weekNum, user.FirstWeekShiftLabel.Value);
                    violations.Add(
                        $"تناوب هفتگی نقض شد: کاربر {user.UserId} ({user.UserName}) در هفته {weekNum} شیفت متضاد {assignment.ShiftLabel} در تاریخ {assignment.Date:yyyy-MM-dd} دارد (شیفت مجاز: {allowed}).");
                }
                else
                {
                    violations.Add(
                        $"نوع شیفت نقض شد: کاربر {user.UserId} ({user.UserName}) نوع شیفتش اجازهٔ {assignment.ShiftLabel} در {assignment.Date:yyyy-MM-dd} را نمی‌دهد.");
                }
            }
        }

        return violations;
    }

    private static bool IsAssignmentEligible(
        ShiftSolution solution,
        ShiftConstraints constraints,
        SaShiftAssignment assignment)
    {
        var user = constraints.UserConstraints.FirstOrDefault(u => u.UserId == assignment.UserId);
        if (user == null)
        {
            return true;
        }

        // درخواست تأییدشده بر مجوزهای اولیه اولویت دارد
        if (ApprovedRequestGuard.IsApprovedRequiredSlot(user, assignment.Date, assignment.ShiftLabel, assignment.ShiftId))
        {
            return true;
        }

        // اسکلتون قفل شده (شامل اسلات‌های جبرانی ضروری)
        if (solution.IsLockedSkeleton(assignment.UserId, assignment.ShiftId, assignment.Date))
        {
            return true;
        }

        var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
            ? System.Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
            : 2;
        var approvedCount = user.RequiredShiftSlots.Count(s => s.Date.Date == assignment.Date.Date);
        var effectiveMax = Math.Max(maxPerDay, approvedCount);
        var existing = solution.GetUserAssignments(assignment.UserId, assignment.Date)
            .Where(a => a.ShiftId != assignment.ShiftId || a.ShiftLabel != assignment.ShiftLabel)
            .Select(a => a.ShiftLabel)
            .ToList();
        var trialLabels = existing.Append(assignment.ShiftLabel).Distinct().ToList();
        if (user != null && user.CanBypassMaxShiftsPerDay(trialLabels, assignment.Date) && effectiveMax < 2)
        {
            effectiveMax = 2;
        }


        return ShiftEligibilityResolver.IsAssignmentAllowed(
            user,
            existing,
            assignment.ShiftLabel,
            effectiveMax,
            constraints.HardRules.ForbidDuplicateDailyAssignments,
            assignment.Date,
            constraints.StartDate);
    }
}
