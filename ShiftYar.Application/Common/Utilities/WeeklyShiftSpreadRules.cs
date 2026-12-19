using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace ShiftYar.Application.Common.Utilities;

/// <summary>
/// محاسبهٔ میزان عدم تعادل توزیع شیفت‌های یک کاربر در هفته‌های مختلف بازهٔ زمانی
/// (متناسب با تعداد روزهای هر هفته، بدون باگ مرز سال میلادی).
/// </summary>
public static class WeeklyShiftSpreadRules
{
    public static DateTime GetWeekStartSaturday(DateTime date)
    {
        var d = date.Date;
        var offset = ((int)d.DayOfWeek - (int)DayOfWeek.Saturday + 7) % 7;
        return d.AddDays(-offset);
    }

    public static List<(DateTime WeekStart, int DayCount)> GetWeeksInRange(DateTime startDate, DateTime endDate)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        if (end < start)
        {
            return new List<(DateTime, int)>();
        }

        var counts = new Dictionary<DateTime, int>();
        for (var d = start; d <= end; d = d.AddDays(1))
        {
            var ws = GetWeekStartSaturday(d);
            counts[ws] = counts.TryGetValue(ws, out var c) ? c + 1 : 1;
        }

        return counts
            .OrderBy(kv => kv.Key)
            .Select(kv => (kv.Key, kv.Value))
            .ToList();
    }

    public static double CalculateUserWeeklySpreadPenalty(
        IReadOnlyCollection<SaShiftAssignment> userAssignments,
        DateTime startDate,
        DateTime endDate)
    {
        if (userAssignments == null || userAssignments.Count <= 1)
        {
            return 0;
        }

        var totalDays = (endDate.Date - startDate.Date).Days + 1;
        if (totalDays <= 7)
        {
            return 0;
        }

        var weeks = GetWeeksInRange(startDate, endDate);
        if (weeks.Count <= 1)
        {
            return 0;
        }

        var countsByWeek = new Dictionary<DateTime, int>();
        foreach (var assignment in userAssignments)
        {
            var ws = GetWeekStartSaturday(assignment.Date);
            countsByWeek[ws] = countsByWeek.TryGetValue(ws, out var c) ? c + 1 : 1;
        }

        var totalShifts = userAssignments.Count;
        double penalty = 0;

        foreach (var (weekStart, dayCount) in weeks)
        {
            var expected = totalShifts * (dayCount / (double)totalDays);
            var actual = countsByWeek.TryGetValue(weekStart, out var c) ? c : 0;
            var excess = Math.Abs(actual - expected) - 0.75;
            if (excess > 0)
            {
                penalty += excess * excess * 12.0;
            }
        }

        return penalty;
    }
}
