using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;

/// <summary>
/// متعادل‌سازی توزیع شیفت‌های پرسنل در طول ماه و بین هفته‌ها پس از بهینه‌سازی.
/// تنها جابه‌جایی‌های متقارن (تعویض دو انتساب هم‌شیفت و هم‌تخصص بین دو کاربر در دو تاریخ متفاوت)
/// انجام می‌شود تا مجموع شیفت‌ها، ساعات کار، پوشش شیفت‌ها و سهمیه‌های تعطیل بدون تغییر بمانند.
/// </summary>
public static class WeeklyShiftSpreadGuard
{
    public static int OptimizeSpread(ShiftSolution solution, ShiftConstraints constraints)
    {
        if (solution == null || constraints == null || constraints.UserConstraints.Count < 2)
        {
            return 0;
        }

        var totalDays = (constraints.EndDate.Date - constraints.StartDate.Date).Days + 1;
        if (totalDays <= 7)
        {
            return 0;
        }

        var userById = constraints.UserConstraints.ToDictionary(u => u.UserId);
        var shiftById = constraints.ShiftRequirements.ToDictionary(s => s.ShiftId);

        var eligibleUserIds = constraints.UserConstraints
            .Where(u => u.ShiftType != ShiftTypes.FixedShift
                        && !u.MorningRequiresEvening
                        && !u.MorningRequiresNight
                        && !u.EveningRequiresMorning
                        && !u.NightRequiresMorning
                        && !u.IsWeeklyAlternatingActive
                        && u.TwoShiftRotationPattern == null)
            .Select(u => u.UserId)
            .ToHashSet();

        if (eligibleUserIds.Count < 2)
        {
            return 0;
        }

        var swapsMade = 0;
        const int maxIterations = 250;

        for (var iter = 0; iter < maxIterations; iter++)
        {
            var assignmentsByUser = solution.Assignments.Values
                .Where(a => !a.IsOnCall && eligibleUserIds.Contains(a.UserId))
                .GroupBy(a => a.UserId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var penaltyByUser = assignmentsByUser.ToDictionary(
                kv => kv.Key,
                kv => WeeklyShiftSpreadRules.CalculateUserWeeklySpreadPenalty(
                    kv.Value,
                    constraints.StartDate,
                    constraints.EndDate));

            var worstUsers = penaltyByUser
                .Where(kv => kv.Value > 0.01)
                .OrderByDescending(kv => kv.Value)
                .Select(kv => kv.Key)
                .ToList();

            if (worstUsers.Count == 0)
            {
                break;
            }

            var improvedInPass = false;

            foreach (var userIdA in worstUsers)
            {
                if (!assignmentsByUser.TryGetValue(userIdA, out var listA) || listA.Count <= 1)
                {
                    continue;
                }

                var userA = userById[userIdA];
                var beforePenA = penaltyByUser[userIdA];
                var weeks = WeeklyShiftSpreadRules.GetWeeksInRange(constraints.StartDate, constraints.EndDate);
                var expectedPerDayA = listA.Count / (double)totalDays;

                var denseWeeksA = listA
                    .GroupBy(a => WeeklyShiftSpreadRules.GetWeekStartSaturday(a.Date))
                    .Select(g =>
                    {
                        var weekDays = weeks.FirstOrDefault(w => w.WeekStart == g.Key).DayCount;
                        var expected = expectedPerDayA * Math.Max(1, weekDays);
                        return (WeekStart: g.Key, Excess: g.Count() - expected);
                    })
                    .Where(x => x.Excess > 0.5)
                    .OrderByDescending(x => x.Excess)
                    .Select(x => x.WeekStart)
                    .ToHashSet();

                if (denseWeeksA.Count == 0)
                {
                    continue;
                }

                var candidateSwaps = new List<(SaShiftAssignment A, SaShiftAssignment B, double Gain)>();

                foreach (var asgA in listA)
                {
                    if (!denseWeeksA.Contains(WeeklyShiftSpreadRules.GetWeekStartSaturday(asgA.Date)))
                    {
                        continue;
                    }

                    if (IsLockedOrProtected(constraints, solution, userA, asgA))
                    {
                        continue;
                    }

                    foreach (var kvB in assignmentsByUser)
                    {
                        var userIdB = kvB.Key;
                        if (userIdB == userIdA)
                        {
                            continue;
                        }

                        var userB = userById[userIdB];
                        var beforePenB = penaltyByUser[userIdB];
                        var listB = kvB.Value;

                        foreach (var asgB in listB)
                        {
                            if (!CanSwapPair(constraints, solution, shiftById, userA, asgA, listA, userB, asgB, listB))
                            {
                                continue;
                            }

                            var afterListA = listA.Where(x => !ReferenceEquals(x, asgA)).Append(new SaShiftAssignment
                            {
                                UserId = userIdA,
                                ShiftId = asgB.ShiftId,
                                ShiftLabel = asgB.ShiftLabel,
                                Date = asgB.Date
                            }).ToList();

                            var afterListB = listB.Where(x => !ReferenceEquals(x, asgB)).Append(new SaShiftAssignment
                            {
                                UserId = userIdB,
                                ShiftId = asgA.ShiftId,
                                ShiftLabel = asgA.ShiftLabel,
                                Date = asgA.Date
                            }).ToList();

                            var afterPenA = WeeklyShiftSpreadRules.CalculateUserWeeklySpreadPenalty(
                                afterListA, constraints.StartDate, constraints.EndDate);
                            var afterPenB = WeeklyShiftSpreadRules.CalculateUserWeeklySpreadPenalty(
                                afterListB, constraints.StartDate, constraints.EndDate);

                            var gain = (beforePenA + beforePenB) - (afterPenA + afterPenB);
                            if (gain > 0.5 && afterPenA < beforePenA - 1e-6 && afterPenB <= beforePenB + 1e-6)
                            {
                                candidateSwaps.Add((asgA, asgB, gain));
                            }
                        }
                    }
                }

                if (candidateSwaps.Count > 0)
                {
                    var best = candidateSwaps.OrderByDescending(c => c.Gain).First();
                    ExecuteSwap(solution, best.A, best.B);
                    swapsMade++;
                    improvedInPass = true;
                    break;
                }
            }

            if (!improvedInPass)
            {
                break;
            }
        }

        return swapsMade;
    }

    private static bool CanSwapPair(
        ShiftConstraints constraints,
        ShiftSolution solution,
        IReadOnlyDictionary<int, ShiftRequirement> shiftById,
        UserConstraint userA,
        SaShiftAssignment asgA,
        IReadOnlyList<SaShiftAssignment> listA,
        UserConstraint userB,
        SaShiftAssignment asgB,
        IReadOnlyList<SaShiftAssignment> listB)
    {
        if (asgA.ShiftId != asgB.ShiftId ||
            asgA.Date.Date == asgB.Date.Date ||
            userA.SpecialtyId != userB.SpecialtyId ||
            userA.CanBeShiftManager != userB.CanBeShiftManager ||
            userA.ShiftManagerLevel != userB.ShiftManagerLevel ||
            asgA.ResponsibilityId != asgB.ResponsibilityId)
        {
            return false;
        }

        if (IsLockedOrProtected(constraints, solution, userB, asgB))
        {
            return false;
        }

        if (constraints.IsHoliday(asgA.Date) != constraints.IsHoliday(asgB.Date))
        {
            return false;
        }

        if (asgA.ShiftLabel == ShiftLabel.Night &&
            constraints.IsHolidayWeekendNight(asgA.Date) != constraints.IsHolidayWeekendNight(asgB.Date))
        {
            return false;
        }

        if (!shiftById.TryGetValue(asgA.ShiftId, out var shiftReq))
        {
            return false;
        }

        return CanUserTakeDate(constraints, shiftReq, userA, listA, removing: asgA, addingDate: asgB.Date)
            && CanUserTakeDate(constraints, shiftReq, userB, listB, removing: asgB, addingDate: asgA.Date);
    }

    private static bool CanUserTakeDate(
        ShiftConstraints constraints,
        ShiftRequirement shiftReq,
        UserConstraint user,
        IReadOnlyList<SaShiftAssignment> userAssignments,
        SaShiftAssignment removing,
        DateTime addingDate)
    {
        var targetDate = addingDate.Date;

        if (user.UnavailableDates.Any(d => d.Date == targetDate) ||
            user.UnavailableShiftSlots.Any(s => s.Date.Date == targetDate && s.ShiftLabel == shiftReq.ShiftLabel))
        {
            return false;
        }

        var remaining = userAssignments.Where(a => !ReferenceEquals(a, removing)).ToList();

        var sameDayAssignments = remaining.Where(a => a.Date.Date == targetDate).ToList();
        var existingLabels = sameDayAssignments.Select(a => a.ShiftLabel).ToList();
        var maxPerDay = Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay);

        if (!ShiftEligibilityResolver.IsAssignmentAllowed(
                user,
                existingLabels,
                shiftReq.ShiftLabel,
                maxPerDay,
                constraints.HardRules.ForbidDuplicateDailyAssignments,
                targetDate,
                constraints.StartDate))
        {
            return false;
        }

        if (constraints.HardRules.ForbidDuplicateDailyAssignments &&
            sameDayAssignments.Any(a => a.ShiftId == shiftReq.ShiftId))
        {
            return false;
        }

        if (AdjacentShiftRestRules.WouldConflict(
                remaining,
                targetDate,
                shiftReq.ShiftLabel,
                constraints,
                userId: user.UserId))
        {
            return false;
        }

        if (constraints.HardRules.EnforceMaxConsecutiveShifts &&
            MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(
                remaining,
                user,
                targetDate,
                enforce: true))
        {
            return false;
        }

        return true;
    }

    private static bool IsLockedOrProtected(
        ShiftConstraints constraints,
        ShiftSolution solution,
        UserConstraint user,
        SaShiftAssignment assignment)
    {
        if (assignment.IsSkeleton ||
            solution.IsLockedSkeleton(assignment.UserId, assignment.ShiftId, assignment.Date))
        {
            return true;
        }

        if (UserWeeklyPatternRules.HasDateCoupledRule(user, assignment.Date))
        {
            return true;
        }

        return user.RequiredShiftSlots.Any(s =>
            s.Date.Date == assignment.Date.Date && s.ShiftLabel == assignment.ShiftLabel);
    }

    private static void ExecuteSwap(ShiftSolution solution, SaShiftAssignment a, SaShiftAssignment b)
    {
        var oldUserA = a.UserId;
        var oldUserB = b.UserId;
        var respA = a.ResponsibilityId;
        var respB = b.ResponsibilityId;
        var isOnCallA = a.IsOnCall;
        var isOnCallB = b.IsOnCall;
        var isSkelA = a.IsSkeleton;
        var isSkelB = b.IsSkeleton;

        solution.RemoveAssignment(oldUserA, a.ShiftId, a.Date, force: true);
        solution.RemoveAssignment(oldUserB, b.ShiftId, b.Date, force: true);

        solution.AddAssignment(oldUserB, a.ShiftId, a.Date, a.ShiftLabel, isOnCall: isOnCallA, isSkeleton: isSkelA);
        solution.AddAssignment(oldUserA, b.ShiftId, b.Date, b.ShiftLabel, isOnCall: isOnCallB, isSkeleton: isSkelB);

        if (solution.TryGetAssignment(oldUserB, a.ShiftId, a.Date, out var newA))
        {
            newA.ResponsibilityId = respA;
        }
        if (solution.TryGetAssignment(oldUserA, b.ShiftId, b.Date, out var newB))
        {
            newB.ResponsibilityId = respB;
        }
    }
}
