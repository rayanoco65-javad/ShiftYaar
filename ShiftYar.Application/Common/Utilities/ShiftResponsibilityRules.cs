using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing;
using System;
using System.Collections.Generic;
using System.Linq;
using static ShiftYar.Domain.Enums.DepartmentModel.DepartmentEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;
using ShiftYar.Domain.Enums.ShiftModel;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.Common.Utilities
{
    /// <summary>
    /// قواعد و منطق چیدمان و اعتبارسنجی مسئولیت‌ها و نقش‌های تخصصی پرسنل (اتاق عمل و ...)
    /// </summary>
    public static class ShiftResponsibilityRules
    {
        /// <summary>
        /// پیش‌بررسی نقش‌های اختیاری (IsOptional):
        /// برای هر (تاریخ، شیفت) بررسی می‌کند چه تعداد پرسنل فعال و واجد شرایط در آن روز در دسترس هستند
        /// (مرخصی یا عدم حضور ثبت‌شده ندارند و مجاز به گرفتن آن شیفت هستند).
        /// اگر تعداد پرسنل در دسترس کمتر از نیاز نقش اختیاری باشد، ظرفیت مؤثر آن نقش و ظرفیت کل متناظر در
        /// SpecialtyRequirements برای همان روز کاهش می‌یابد و یک هشدار ثبت می‌شود.
        /// </summary>
        public static void ApplyOptionalResponsibilityPrecheck(ShiftConstraints constraints)
        {
            if (constraints == null || !IsApplicable(constraints)) return;

            for (var date = constraints.StartDate.Date; date <= constraints.EndDate.Date; date = date.AddDays(1))
            {
                var isHoliday = constraints.IsHoliday(date);
                var persianDate = DateConverter.ConvertToPersianDate(date);

                foreach (var shiftReq in constraints.ShiftRequirements)
                {
                    if (shiftReq.ResponsibilityRequirements == null || shiftReq.ResponsibilityRequirements.Count == 0)
                        continue;

                    foreach (var req in shiftReq.ResponsibilityRequirements.Where(r => r.IsOptional))
                    {
                        var dayCounts = req.ForDate(date, isHoliday);
                        if (dayCounts.RequiredTotalCount <= 0) continue;

                        var eligibleUsers = constraints.UserConstraints
                            .Where(u => u.IsActive)
                            .Where(u => u.CanPerformResponsibility(req.DepartmentResponsibilityId, req.IsDefault))
                            .Where(u => !u.UnavailableDates.Any(d => d.Date == date))
                            .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == date && s.ShiftLabel == shiftReq.ShiftLabel))
                            .Where(u => ShiftEligibilityResolver.MayTakeLabelOnDate(u, shiftReq.ShiftLabel, date, constraints.StartDate))
                            .Where(u => constraints.StaffingMode == DepartmentStaffingMode.ResponsibilityBased
                                        || !req.SpecialtyId.HasValue
                                        || req.SpecialtyId.Value <= 0
                                        || u.SpecialtyId <= 0
                                        || u.SpecialtyId == req.SpecialtyId.Value)
                            .ToList();

                        var availMale = eligibleUsers.Count(u => u.Gender == UserGender.Male);
                        var availFemale = eligibleUsers.Count(u => u.Gender == UserGender.Female);
                        var availTotal = eligibleUsers.Count;

                        var effMale = Math.Min(dayCounts.RequiredMaleCount, availMale);
                        var effFemale = Math.Min(dayCounts.RequiredFemaleCount, availFemale);
                        var effTotal = Math.Min(dayCounts.RequiredTotalCount, availTotal);

                        if (effTotal < dayCounts.RequiredTotalCount ||
                            effMale < dayCounts.RequiredMaleCount ||
                            effFemale < dayCounts.RequiredFemaleCount)
                        {
                            req.DateOverrides[date] = new ResponsibilityDayCounts(effMale, effFemale, effTotal);

                            var deltaTotal = Math.Max(0, dayCounts.RequiredTotalCount - effTotal);
                            var deltaMale = Math.Max(0, dayCounts.RequiredMaleCount - effMale);
                            var deltaFemale = Math.Max(0, dayCounts.RequiredFemaleCount - effFemale);

                            var targetSpecReq =
                                (req.SpecialtyId.HasValue && req.SpecialtyId.Value > 0
                                    ? shiftReq.SpecialtyRequirements.FirstOrDefault(sr => sr.SpecialtyId == req.SpecialtyId.Value)
                                    : null)
                                ?? (shiftReq.SpecialtyRequirements.Count == 1
                                    ? shiftReq.SpecialtyRequirements[0]
                                    : shiftReq.SpecialtyRequirements.FirstOrDefault(sr => sr.SpecialtyId == 0));

                            if (targetSpecReq != null && (deltaTotal > 0 || deltaMale > 0 || deltaFemale > 0))
                            {
                                var currentSpec = targetSpecReq.ForDate(date, isHoliday);
                                var newTotal = Math.Max(0, currentSpec.RequiredTotalCount - deltaTotal);
                                var newMale = Math.Min(newTotal, Math.Max(0, currentSpec.RequiredMaleCount - deltaMale));
                                var newFemale = Math.Min(Math.Max(0, newTotal - newMale), Math.Max(0, currentSpec.RequiredFemaleCount - deltaFemale));

                                targetSpecReq.DateOverrides[date] = currentSpec with
                                {
                                    RequiredMaleCount = newMale,
                                    RequiredFemaleCount = newFemale,
                                    RequiredTotalCount = newTotal
                                };
                            }

                            var title = !string.IsNullOrEmpty(req.ResponsibilityTitle)
                                ? req.ResponsibilityTitle
                                : constraints.ResponsibilityTitles.GetValueOrDefault(req.DepartmentResponsibilityId, "مسئولیت");

                            constraints.OptionalResponsibilityWarnings.Add(
                                $"هشدار (نقش اختیاری): به دلیل عدم دسترسی نیروی واجد شرایط برای '{title}' در شیفت {shiftReq.ShiftLabel} تاریخ {persianDate} ({date:yyyy-MM-dd})، ظرفیت این نقش از {dayCounts.RequiredTotalCount} به {effTotal} نفر کاهش یافت.");
                        }
                    }
                }
            }
        }

        public static bool IsApplicable(ShiftConstraints constraints)
        {
            if (constraints == null) return false;
            if (constraints.StaffingMode is DepartmentStaffingMode.ResponsibilityBased or DepartmentStaffingMode.Hybrid)
            {
                return true;
            }

            return constraints.ShiftRequirements.Any(s => s.ResponsibilityRequirements != null && s.ResponsibilityRequirements.Count > 0);
        }

        /// <summary>
        /// تخصیص بهینه و هوشمند مسئولیت‌ها به انتساب‌های یک اسلات شیفت مشخص
        /// با اولویت نقش‌های محدودتر/کمیاب‌تر و رعایت دقیق جنسیت و سهمیه کل.
        /// </summary>
        private class DemandSlot
        {
            public int RespId { get; set; }
            public bool IsDefault { get; set; }
            public UserGender? RequiredGender { get; set; }
            public int Priority { get; set; }
            public int OriginalOrder { get; set; }
        }

        /// <summary>
        /// تخصیص بهینه و هوشمند مسئولیت‌ها به انتساب‌های یک اسلات شیفت مشخص
        /// با استفاده از الگوریتم تطابق بیشینه دو‌بخشی (Bipartite Matching / Augmenting Path)
        /// با اولویت نقش‌های غیرپیش‌فرض/تخصصی‌تر و اولویت نفرات با انعطاف‌پذیری کمتر (MRV).
        /// </summary>
        public static void AssignResponsibilitiesToSlot(
            List<SaShiftAssignment> slotAssignments,
            ShiftRequirement shiftReq,
            DateTime date,
            bool isHoliday,
            IReadOnlyList<UserConstraint> allUsers,
            int? defaultDepartmentResponsibilityId = null)
        {
            if (slotAssignments == null || slotAssignments.Count == 0 || shiftReq == null)
            {
                return;
            }

            var defaultRespId = (shiftReq.ResponsibilityRequirements ?? new List<ResponsibilityRequirement>())
                .FirstOrDefault(r => r.IsDefault)?.DepartmentResponsibilityId ?? defaultDepartmentResponsibilityId;

            var usersMap = allUsers.GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First());

            // ۱. ساخت اسلات‌های مورد نیاز نقش‌ها
            var demands = new List<DemandSlot>();
            var order = 0;
            foreach (var req in (shiftReq.ResponsibilityRequirements ?? new List<ResponsibilityRequirement>()))
            {
                var dayCounts = req.ForDate(date, isHoliday);
                var requiredMale = dayCounts.RequiredMaleCount;
                var requiredFemale = dayCounts.RequiredFemaleCount;
                var requiredTotal = dayCounts.RequiredTotalCount;

                for (var i = 0; i < requiredMale; i++)
                {
                    demands.Add(new DemandSlot
                    {
                        RespId = req.DepartmentResponsibilityId,
                        IsDefault = req.IsDefault,
                        RequiredGender = UserGender.Male,
                        Priority = req.Priority,
                        OriginalOrder = order++
                    });
                }
                for (var i = 0; i < requiredFemale; i++)
                {
                    demands.Add(new DemandSlot
                    {
                        RespId = req.DepartmentResponsibilityId,
                        IsDefault = req.IsDefault,
                        RequiredGender = UserGender.Female,
                        Priority = req.Priority,
                        OriginalOrder = order++
                    });
                }
                var remaining = requiredTotal - requiredMale - requiredFemale;
                for (var i = 0; i < remaining; i++)
                {
                    demands.Add(new DemandSlot
                    {
                        RespId = req.DepartmentResponsibilityId,
                        IsDefault = req.IsDefault,
                        RequiredGender = null,
                        Priority = req.Priority,
                        OriginalOrder = order++
                    });
                }
            }

            // ترتیب اسلات‌های تقاضا: ابتدا نقش‌های غیراستاندارد/تخصصی‌تر، سپس اولویت بالاتر
            var orderedDemands = demands
                .OrderBy(d => d.IsDefault ? 1 : 0)
                .ThenByDescending(d => d.Priority)
                .ThenBy(d => d.OriginalOrder)
                .ToList();

            var assignees = slotAssignments.Where(a => !a.IsOnCall).ToList();

            bool CanAssign(DemandSlot d, SaShiftAssignment a)
            {
                if (!usersMap.TryGetValue(a.UserId, out var u)) return false;
                if (d.RequiredGender.HasValue && u.Gender != d.RequiredGender.Value) return false;
                return u.CanPerformResponsibility(d.RespId, d.IsDefault);
            }

            // ۲. تطابق دوبخشی بیشینه با مسیر افزاینده (Augmenting Paths)
            var matchDemandToAssignee = new Dictionary<int, int>();
            var matchAssigneeToDemand = new Dictionary<int, int>();

            bool TryDfs(int demandIdx, HashSet<int> visitedAssignees)
            {
                var demand = orderedDemands[demandIdx];
                var eligibleAssignees = Enumerable.Range(0, assignees.Count)
                    .Where(aIdx => CanAssign(demand, assignees[aIdx]))
                    .OrderBy(aIdx => usersMap.TryGetValue(assignees[aIdx].UserId, out var u) ? u.ResponsibilityIds.Count : 99);

                foreach (var aIdx in eligibleAssignees)
                {
                    if (visitedAssignees.Contains(aIdx)) continue;
                    visitedAssignees.Add(aIdx);

                    if (!matchAssigneeToDemand.TryGetValue(aIdx, out var prevDemandIdx) || TryDfs(prevDemandIdx, visitedAssignees))
                    {
                        matchDemandToAssignee[demandIdx] = aIdx;
                        matchAssigneeToDemand[aIdx] = demandIdx;
                        return true;
                    }
                }

                return false;
            }

            for (var dIdx = 0; dIdx < orderedDemands.Count; dIdx++)
            {
                var visited = new HashSet<int>();
                TryDfs(dIdx, visited);
            }

            // ۳. اعمال نتایج روی انتساب‌های اسلات
            for (var aIdx = 0; aIdx < assignees.Count; aIdx++)
            {
                if (matchAssigneeToDemand.TryGetValue(aIdx, out var matchedDemandIdx))
                {
                    assignees[aIdx].ResponsibilityId = orderedDemands[matchedDemandIdx].RespId;
                }
                else if (defaultRespId.HasValue)
                {
                    assignees[aIdx].ResponsibilityId = defaultRespId.Value;
                }
            }
        }

        /// <summary>
        /// اجرای انتساب مسئولیت‌ها برای تمام اسلات‌های کل راه‌حل
        /// </summary>
        public static void AssignResponsibilitiesToAllSlots(ShiftSolution solution, ShiftConstraints constraints)
        {
            if (solution == null || constraints == null) return;

            for (var date = constraints.StartDate.Date; date <= constraints.EndDate.Date; date = date.AddDays(1))
            {
                var isHoliday = constraints.IsHoliday(date);
                foreach (var shiftReq in constraints.ShiftRequirements)
                {
                    var slotAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                        .Where(a => !a.IsOnCall)
                        .ToList();

                    AssignResponsibilitiesToSlot(
                        slotAssignees,
                        shiftReq,
                        date,
                        isHoliday,
                        constraints.UserConstraints,
                        constraints.DefaultDepartmentResponsibilityId);
                }
            }
        }

        /// <summary>
        /// محاسبه میزان جریمه کسری یا عدم تطابق مسئولیت‌های مورد نیاز در طول بازه زمان‌بندی
        /// </summary>
        public static double CalculateDeficitPenalty(ShiftSolution solution, ShiftConstraints constraints)
        {
            if (solution == null || constraints == null || !IsApplicable(constraints))
                return 0;

            double penalty = 0;
            var usersMap = constraints.UserConstraints.GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First());

            for (var date = constraints.StartDate.Date; date <= constraints.EndDate.Date; date = date.AddDays(1))
            {
                var isHoliday = constraints.IsHoliday(date);
                foreach (var shiftReq in constraints.ShiftRequirements)
                {
                    if (shiftReq.ResponsibilityRequirements == null || shiftReq.ResponsibilityRequirements.Count == 0)
                        continue;

                    var slotAssignments = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                        .Where(a => !a.IsOnCall)
                        .ToList();

                    if (slotAssignments.Count > 0)
                    {
                        // انتساب موقت بر روی این اسلات جهت ارزیابی میزان ارضای نیازها
                        AssignResponsibilitiesToSlot(
                            slotAssignments,
                            shiftReq,
                            date,
                            isHoliday,
                            constraints.UserConstraints,
                            constraints.DefaultDepartmentResponsibilityId);
                    }

                    foreach (var req in shiftReq.ResponsibilityRequirements)
                    {
                        var dayCounts = req.ForDate(date, isHoliday);
                        if (dayCounts.RequiredTotalCount <= 0) continue;

                        var assigneesWithResp = slotAssignments
                            .Where(a => a.ResponsibilityId == req.DepartmentResponsibilityId)
                            .ToList();

                        var males = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Male);
                        var females = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Female);
                        var total = assigneesWithResp.Count;

                        var genderWeight = req.IsOptional ? 20000.0 : 40000.0;
                        var totalWeight = req.IsOptional ? 25000.0 : 50000.0;

                        if (dayCounts.RequiredMaleCount > 0 && males < dayCounts.RequiredMaleCount)
                        {
                            penalty += (dayCounts.RequiredMaleCount - males) * genderWeight;
                        }
                        if (dayCounts.RequiredFemaleCount > 0 && females < dayCounts.RequiredFemaleCount)
                        {
                            penalty += (dayCounts.RequiredFemaleCount - females) * genderWeight;
                        }
                        if (total < dayCounts.RequiredTotalCount)
                        {
                            penalty += (dayCounts.RequiredTotalCount - total) * totalWeight;
                        }
                    }
                }
            }

            return penalty;
        }

        /// <summary>
        /// بررسی می‌کند که آیا جایگزینی کاربر اهداکننده با کاربر گیرنده در یک اسلات (یا صرفاً حذف اهداکننده وقتی receiverUserId &lt;= 0 است)،
        /// میزان پوشش مسئولیت‌های تخصصی آن اسلات را حفظ می‌کند (باعث ایجاد کسری جدید نمی‌شود).
        /// </summary>
        public static bool WouldPreserveResponsibilities(
            ShiftSolution solution,
            ShiftConstraints constraints,
            int shiftId,
            DateTime date,
            int donorUserId,
            int receiverUserId)
        {
            if (solution == null || constraints == null || !IsApplicable(constraints))
            {
                return true;
            }

            var shiftReq = constraints.ShiftRequirements.FirstOrDefault(s => s.ShiftId == shiftId);
            if (shiftReq?.ResponsibilityRequirements == null || shiftReq.ResponsibilityRequirements.Count == 0)
            {
                return true;
            }

            var targetDate = date.Date;
            var isHoliday = constraints.IsHoliday(targetDate);
            var activeReqs = shiftReq.ResponsibilityRequirements
                .Where(r => !r.IsOptional)
                .ToList();
            if (activeReqs.Count == 0)
            {
                return true;
            }

            var existingSlots = solution.GetShiftAssignments(shiftId, targetDate)
                .Where(a => !a.IsOnCall)
                .ToList();
            if (!existingSlots.Any(a => a.UserId == donorUserId))
            {
                return true;
            }

            int ComputeDeficit(List<SaShiftAssignment> candidates)
            {
                var clones = candidates
                    .Select(a => new SaShiftAssignment
                    {
                        UserId = a.UserId,
                        ShiftId = a.ShiftId,
                        Date = a.Date,
                        ShiftLabel = a.ShiftLabel,
                        IsOnCall = a.IsOnCall,
                        IsSkeleton = a.IsSkeleton
                    })
                    .ToList();

                AssignResponsibilitiesToSlot(
                    clones,
                    shiftReq,
                    targetDate,
                    isHoliday,
                    constraints.UserConstraints,
                    constraints.DefaultDepartmentResponsibilityId);

                var usersMap = constraints.UserConstraints
                    .GroupBy(u => u.UserId)
                    .ToDictionary(g => g.Key, g => g.First());

                var deficit = 0;
                foreach (var req in activeReqs)
                {
                    var dayCounts = req.ForDate(targetDate, isHoliday);
                    if (dayCounts.RequiredTotalCount <= 0) continue;

                    var matched = clones.Where(a => a.ResponsibilityId == req.DepartmentResponsibilityId).ToList();
                    var m = matched.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Male);
                    var f = matched.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Female);

                    deficit += Math.Max(0, dayCounts.RequiredTotalCount - matched.Count);
                    if (dayCounts.RequiredMaleCount > 0) deficit += Math.Max(0, dayCounts.RequiredMaleCount - m);
                    if (dayCounts.RequiredFemaleCount > 0) deficit += Math.Max(0, dayCounts.RequiredFemaleCount - f);
                }

                return deficit;
            }

            var beforeDeficit = ComputeDeficit(existingSlots);
            var afterSlots = existingSlots.Where(a => a.UserId != donorUserId).ToList();
            if (receiverUserId > 0 && !afterSlots.Any(a => a.UserId == receiverUserId))
            {
                afterSlots.Add(new SaShiftAssignment
                {
                    UserId = receiverUserId,
                    ShiftId = shiftId,
                    Date = targetDate,
                    ShiftLabel = shiftReq.ShiftLabel,
                    IsOnCall = false
                });
            }

            var afterDeficit = ComputeDeficit(afterSlots);
            return afterDeficit <= beforeDeficit;
        }

        /// <summary>
        /// استخراج خطاهای عدم پوشش مسئولیت‌های مورد نیاز در صورت وجود
        /// قبل از بررسی، انتساب دقیق نقش‌ها بر روی تمام اسلات‌ها انجام می‌شود تا از شمارش دقیق اطمینان حاصل گردد.
        /// </summary>
        public static List<string> GetViolations(ShiftSolution solution, ShiftConstraints constraints)
        {
            var violations = new List<string>();
            if (!IsApplicable(constraints)) return violations;

            AssignResponsibilitiesToAllSlots(solution, constraints);

            var usersMap = constraints.UserConstraints.GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First());

            for (var date = constraints.StartDate.Date; date <= constraints.EndDate.Date; date = date.AddDays(1))
            {
                var isHoliday = constraints.IsHoliday(date);
                var persianDate = DateConverter.ConvertToPersianDate(date);
                foreach (var shiftReq in constraints.ShiftRequirements)
                {
                    if (shiftReq.ResponsibilityRequirements == null || shiftReq.ResponsibilityRequirements.Count == 0) continue;

                    var slotAssignments = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                        .Where(a => !a.IsOnCall)
                        .ToList();

                    foreach (var req in shiftReq.ResponsibilityRequirements)
                    {
                        if (req.IsOptional) continue;

                        var dayCounts = req.ForDate(date, isHoliday);
                        if (dayCounts.RequiredTotalCount <= 0) continue;

                        var assigneesWithResp = slotAssignments
                            .Where(a => a.ResponsibilityId == req.DepartmentResponsibilityId)
                            .ToList();

                        var males = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Male);
                        var females = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Female);
                        var total = assigneesWithResp.Count;

                        if (total < dayCounts.RequiredTotalCount ||
                            (dayCounts.RequiredMaleCount > 0 && males < dayCounts.RequiredMaleCount) ||
                            (dayCounts.RequiredFemaleCount > 0 && females < dayCounts.RequiredFemaleCount))
                        {
                            var title = !string.IsNullOrEmpty(req.ResponsibilityTitle)
                                ? req.ResponsibilityTitle
                                : constraints.ResponsibilityTitles.GetValueOrDefault(req.DepartmentResponsibilityId, "مسئولیت");

                            violations.Add($"کمبود نیرو برای مسئولیت '{title}' در شیفت {shiftReq.ShiftLabel} تاریخ {persianDate} ({date:yyyy-MM-dd}) " +
                                           $"(نیاز: کل={dayCounts.RequiredTotalCount}، مرد={dayCounts.RequiredMaleCount}، زن={dayCounts.RequiredFemaleCount} | موجود: کل={total}، مرد={males}، زن={females})");
                        }
                    }
                }
            }

            return violations;
        }

        /// <summary>
        /// استخراج هشدارهای غیربحرانی برای نقش‌های اختیاری (چه در پیش‌بررسی و چه در صورت عدم امکان تخصیص حین زمان‌بندی)
        /// </summary>
        public static List<string> GetOptionalWarnings(ShiftSolution solution, ShiftConstraints constraints)
        {
            var warnings = new List<string>();
            if (constraints == null || !IsApplicable(constraints)) return warnings;

            if (constraints.OptionalResponsibilityWarnings.Count > 0)
            {
                warnings.AddRange(constraints.OptionalResponsibilityWarnings);
            }

            if (solution == null) return warnings;

            var usersMap = constraints.UserConstraints.GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First());

            for (var date = constraints.StartDate.Date; date <= constraints.EndDate.Date; date = date.AddDays(1))
            {
                var isHoliday = constraints.IsHoliday(date);
                var persianDate = DateConverter.ConvertToPersianDate(date);
                foreach (var shiftReq in constraints.ShiftRequirements)
                {
                    if (shiftReq.ResponsibilityRequirements == null || shiftReq.ResponsibilityRequirements.Count == 0) continue;

                    var slotAssignments = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                        .Where(a => !a.IsOnCall)
                        .ToList();

                    foreach (var req in shiftReq.ResponsibilityRequirements.Where(r => r.IsOptional))
                    {
                        var dayCounts = req.ForDate(date, isHoliday);
                        if (dayCounts.RequiredTotalCount <= 0) continue;

                        var assigneesWithResp = slotAssignments
                            .Where(a => a.ResponsibilityId == req.DepartmentResponsibilityId)
                            .ToList();

                        var males = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Male);
                        var females = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Female);
                        var total = assigneesWithResp.Count;

                        if (total < dayCounts.RequiredTotalCount ||
                            (dayCounts.RequiredMaleCount > 0 && males < dayCounts.RequiredMaleCount) ||
                            (dayCounts.RequiredFemaleCount > 0 && females < dayCounts.RequiredFemaleCount))
                        {
                            var title = !string.IsNullOrEmpty(req.ResponsibilityTitle)
                                ? req.ResponsibilityTitle
                                : constraints.ResponsibilityTitles.GetValueOrDefault(req.DepartmentResponsibilityId, "مسئولیت");

                            warnings.Add($"هشدار (نقش اختیاری): در شیفت {shiftReq.ShiftLabel} تاریخ {persianDate} ({date:yyyy-MM-dd}) مسئولیت '{title}' تکمیل نشد " +
                                         $"(نیاز اختیاری={dayCounts.RequiredTotalCount} | موجود={total}).");
                        }
                    }
                }
            }

            return warnings;
        }

        /// <summary>
        /// فاز جبران و ترمیم کسری مسئولیت‌ها:
        /// شناسایی اسلات‌هایی که کمبود نقش دارند و جایگزینی پرسنل مازاد/پیش‌فرض با پرسنل واجد شرایط.
        /// </summary>
        public static void RepairResponsibilityDeficits(ShiftSolution solution, ShiftConstraints constraints)
        {
            if (solution == null || constraints == null || !IsApplicable(constraints))
                return;

            var usersMap = constraints.UserConstraints.GroupBy(u => u.UserId).ToDictionary(g => g.Key, g => g.First());

            for (var pass = 0; pass < 5; pass++)
            {
                var deficitsFound = false;

                for (var date = constraints.StartDate.Date; date <= constraints.EndDate.Date; date = date.AddDays(1))
                {
                    var isHoliday = constraints.IsHoliday(date);

                    foreach (var shiftReq in constraints.ShiftRequirements)
                    {
                        if (shiftReq.ResponsibilityRequirements == null || shiftReq.ResponsibilityRequirements.Count == 0)
                            continue;

                        foreach (var req in shiftReq.ResponsibilityRequirements)
                        {
                            var slotAssignments = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                                .Where(a => !a.IsOnCall)
                                .ToList();

                            if (slotAssignments.Count == 0) break;

                            AssignResponsibilitiesToSlot(
                                slotAssignments,
                                shiftReq,
                                date,
                                isHoliday,
                                constraints.UserConstraints,
                                constraints.DefaultDepartmentResponsibilityId);
                            var dayCounts = req.ForDate(date, isHoliday);
                            if (dayCounts.RequiredTotalCount <= 0) continue;

                            var assigneesWithResp = slotAssignments
                                .Where(a => a.ResponsibilityId == req.DepartmentResponsibilityId)
                                .ToList();

                            var males = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Male);
                            var females = assigneesWithResp.Count(a => usersMap.TryGetValue(a.UserId, out var u) && u.Gender == UserGender.Female);
                            var total = assigneesWithResp.Count;

                            var missingTotal = dayCounts.RequiredTotalCount - total;
                            var missingMale = Math.Max(0, dayCounts.RequiredMaleCount - males);
                            var missingFemale = Math.Max(0, dayCounts.RequiredFemaleCount - females);

                            if (missingTotal <= 0 && missingMale <= 0 && missingFemale <= 0)
                                continue;

                            deficitsFound = true;

                            // کاندیداهای معتبر: پرسنل فعال و واجد صلاحیت (نقش مورد نیاز یا هر نقش غیرپیش‌فرض دیگر این شیفت که حضورشان باعث آزادسازی سایر نقش‌ها شود)
                            var candidates = constraints.UserConstraints
                                .Where(u => u.IsActive)
                                .Where(u => !solution.HasAssignment(u.UserId, shiftReq.ShiftId, date))
                                .Where(u => u.SpecialtyId == 0 || shiftReq.SpecialtyRequirements.Any(sr => sr.SpecialtyId == u.SpecialtyId) || constraints.StaffingMode == DepartmentStaffingMode.ResponsibilityBased)
                                .Where(u => u.CanPerformResponsibility(req.DepartmentResponsibilityId, req.IsDefault) ||
                                            shiftReq.ResponsibilityRequirements.Any(rr => !rr.IsDefault && u.CanPerformResponsibility(rr.DepartmentResponsibilityId, false)))
                                .Where(u => missingMale == 0 || u.Gender == UserGender.Male)
                                .Where(u => missingFemale == 0 || u.Gender == UserGender.Female)
                                // نباید مرخصی یا عدم دسترسی در این تاریخ داشته باشد
                                .Where(u => !u.UnavailableDates.Any(d => d.Date == date.Date))
                                .Where(u => !u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == shiftReq.ShiftLabel))
                                // بررسی سقف شیفت روزانه دپارتمان و مجوزهای نوع شیفت کاربر (یک شیفت یا دو شیفت مجاز)
                                .Where(u =>
                                {
                                    var existingAssignments = solution.GetUserAssignments(u.UserId, date)
                                        .Where(a => !a.IsOnCall)
                                        .ToList();

                                    var maxPerDay = constraints.HardRules.EnforceMaxShiftsPerDay
                                        ? Math.Max(1, constraints.GlobalConstraints.MaxShiftsPerDay)
                                        : 2;
                                    var approvedCount = u.RequiredShiftSlots.Count(s => s.Date.Date == date.Date);
                                    var effectiveMax = Math.Max(maxPerDay, approvedCount);

                                    var existingLabels = existingAssignments.Select(a => a.ShiftLabel).Distinct().ToList();
                                    var trialLabels = existingLabels.Append(shiftReq.ShiftLabel).Distinct().ToList();
                                    if (u.CanBypassMaxShiftsPerDay(trialLabels, date) && effectiveMax < 2)
                                    {
                                        effectiveMax = 2;
                                    }

                                    if (existingAssignments.Count >= effectiveMax)
                                    {
                                        return false;
                                    }

                                    if (!DailyAssignmentRules.IsValidDaySet(trialLabels, effectiveMax, constraints.HardRules.ForbidDuplicateDailyAssignments))
                                    {
                                        return false;
                                    }

                                    return ShiftEligibilityResolver.IsAssignmentAllowed(
                                        u,
                                        existingLabels,
                                        shiftReq.ShiftLabel,
                                        effectiveMax,
                                        constraints.HardRules.ForbidDuplicateDailyAssignments,
                                        date,
                                        constraints.StartDate);
                                })
                                // عدم تداخل توالی شیفت‌های مجاور (شب قبل از صبح، عصر بعد از شب و ...)
                                .Where(u => !AdjacentShiftRestRules.WouldConflict(solution.GetUserAllAssignments(u.UserId), date, shiftReq.ShiftLabel, constraints))
                                // عدم تجاوز از سقف روزهای کاری متوالی
                                .Where(u => !MaxConsecutiveWorkdayRules.WouldExceedMaxConsecutiveWorkdays(solution, constraints, u, date))
                                .OrderByDescending(u => u.CanPerformResponsibility(req.DepartmentResponsibilityId, req.IsDefault) ? 1 : 0)
                                .ThenBy(u => u.ResponsibilityIds.Count)
                                .ToList();

                            // پرسنل قابل تعویض در این اسلات: بدون درخواست تأییدشده یا قفل اسکلتون، با اولویت نقش پیش‌فرض
                            var defaultId = constraints.DefaultDepartmentResponsibilityId ?? (shiftReq.ResponsibilityRequirements.FirstOrDefault(r => r.IsDefault)?.DepartmentResponsibilityId ?? 0);
                            var replaceable = slotAssignments
                                .Where(a =>
                                {
                                    var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
                                    if (u == null) return false;
                                    if (ApprovedRequestGuard.IsApprovedRequiredSlot(u, date, a.ShiftLabel, a.ShiftId)) return false;
                                    if (u.RequiredPresenceDates.Any(d => d.Date == date.Date)) return false;
                                    if (a.IsSkeleton || solution.IsLockedSkeleton(a.UserId, a.ShiftId, date)) return false;
                                    if (ShiftCoverageGuard.IsCoupledShiftOnDate(solution, u, date, a.ShiftLabel)) return false;
                                    return true;
                                })
                                .OrderByDescending(a => a.ResponsibilityId == defaultId ? 1 : 0)
                                .ToList();

                            var prevSatisfied = shiftReq.ResponsibilityRequirements.Sum(r => Math.Min(r.ForDate(date, isHoliday).RequiredTotalCount, slotAssignments.Count(x => x.ResponsibilityId == r.DepartmentResponsibilityId)));
                            var expectedSlotCount = slotAssignments.Count;
                            var repaired = false;

                            // استراتژی ۱: جایگزینی با پرسنل آزاد و واجد شرایط در این روز
                            foreach (var cand in candidates)
                            {
                                if (shiftReq.ShiftLabel == ShiftLabel.Night &&
                                    !NightQuotaEligibility.CanAssignInCoverageFill(solution, constraints, cand, date))
                                {
                                    continue;
                                }

                                foreach (var rep in replaceable)
                                {
                                    var uRepStrat1 = constraints.UserConstraints.FirstOrDefault(x => x.UserId == rep.UserId);
                                    if (uRepStrat1 != null && !CanRemoveLabelWithoutViolatingQuota(solution, constraints, uRepStrat1, shiftReq.ShiftLabel, date))
                                    {
                                        continue;
                                    }
                                    if (solution.HasAssignment(cand.UserId, shiftReq.ShiftId, date)) continue;
                                    if (!solution.RemoveAssignment(rep.UserId, shiftReq.ShiftId, date)) continue;
                                    solution.AddAssignment(cand.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel);

                                    var isSafe = true;
                                    if (ShiftManagerRules.RequiresAnyManager(shiftReq) &&
                                        !OvertimeBalanceGuard.WouldPreserveManagerMix(solution, constraints, shiftReq.ShiftId, date, rep.UserId, cand.UserId))
                                    {
                                        isSafe = false;
                                    }
                                    else if (AdjacentShiftRestGuard.GetViolations(solution, constraints).Count > 0 ||
                                             ShiftEligibilityGuard.GetViolations(solution, constraints).Count > 0 ||
                                             DailyDuplicateAssignmentGuard.GetViolations(solution, constraints).Count > 0 ||
                                             CoupledShiftRuleGuard.GetViolations(solution, constraints).Count > 0 ||
                                             ApprovedRequestGuard.GetUnmetViolations(solution, constraints).Count > 0)
                                    {
                                        isSafe = false;
                                    }

                                    if (isSafe)
                                    {
                                        var newSlotAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                                            .Where(a => !a.IsOnCall)
                                            .ToList();

                                        if (newSlotAssignees.Count != expectedSlotCount)
                                        {
                                            isSafe = false;
                                        }
                                        else
                                        {
                                            AssignResponsibilitiesToSlot(
                                                newSlotAssignees,
                                                shiftReq,
                                                date,
                                                isHoliday,
                                                constraints.UserConstraints,
                                                constraints.DefaultDepartmentResponsibilityId);

                                            var newSatisfied = shiftReq.ResponsibilityRequirements.Sum(r => Math.Min(r.ForDate(date, isHoliday).RequiredTotalCount, newSlotAssignees.Count(x => x.ResponsibilityId == r.DepartmentResponsibilityId)));
                                            if (newSatisfied > prevSatisfied)
                                            {
                                                repaired = true;
                                                break;
                                            }
                                            else
                                            {
                                                isSafe = false;
                                            }
                                        }
                                    }

                                    if (!isSafe)
                                    {
                                        solution.RemoveAssignment(cand.UserId, shiftReq.ShiftId, date, force: true);
                                        solution.AddAssignment(rep.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: rep.IsOnCall, isSkeleton: rep.IsSkeleton);
                                    }
                                }

                                if (repaired) break;
                            }

                            // استراتژی ۲: تعویض بین‌شیفتی در همان روز (Same-Day Inter-Shift Swap)
                            // اگر پرسنل واجد نقش تخصصی در شیفت دیگری از همان روز (عصر یا شب) هستند و پرسنل آزاد وجود ندارد
                            if (!repaired)
                            {
                                foreach (var otherShiftReq in constraints.ShiftRequirements.Where(s => s.ShiftId != shiftReq.ShiftId))
                                {
                                    var otherSlotAssignees = solution.GetShiftAssignments(otherShiftReq.ShiftId, date)
                                        .Where(a => !a.IsOnCall)
                                        .ToList();

                                    AssignResponsibilitiesToSlot(
                                        otherSlotAssignees,
                                        otherShiftReq,
                                        date,
                                        isHoliday,
                                        constraints.UserConstraints,
                                        constraints.DefaultDepartmentResponsibilityId);

                                    var swapCandidates = otherSlotAssignees
                                        .Where(a =>
                                        {
                                            var u = constraints.UserConstraints.FirstOrDefault(x => x.UserId == a.UserId);
                                            if (u == null) return false;
                                            // کاربر نباید از قبل در شیفت مقصد حضور داشته باشد
                                            if (slotAssignments.Any(sa => sa.UserId == a.UserId)) return false;
                                            if (solution.HasAssignment(a.UserId, shiftReq.ShiftId, date)) return false;
                                            if (u.UnavailableDates.Any(d => d.Date == date.Date)) return false;
                                            if (u.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == shiftReq.ShiftLabel)) return false;
                                            if (ApprovedRequestGuard.IsApprovedRequiredSlot(u, date, a.ShiftLabel, a.ShiftId)) return false;
                                            if (u.RequiredPresenceDates.Any(d => d.Date == date.Date)) return false;
                                            if (a.IsSkeleton || solution.IsLockedSkeleton(a.UserId, a.ShiftId, date)) return false;
                                            if (ShiftCoverageGuard.IsCoupledShiftOnDate(solution, u, date, a.ShiftLabel)) return false;
                                            // کاربر شیفت دیگر می‌تواند نقش مورد نیاز یا هر نقش غیرپیش‌فرض این شیفت را تأمین کند
                                            return u.CanPerformResponsibility(req.DepartmentResponsibilityId, req.IsDefault) ||
                                                   shiftReq.ResponsibilityRequirements.Any(rr => !rr.IsDefault && u.CanPerformResponsibility(rr.DepartmentResponsibilityId, false));
                                        })
                                        .ToList();

                                    if (swapCandidates.Count == 0) continue;

                                    var prevSatisfiedOther = otherShiftReq.ResponsibilityRequirements.Sum(r => Math.Min(r.ForDate(date, isHoliday).RequiredTotalCount, otherSlotAssignees.Count(x => x.ResponsibilityId == r.DepartmentResponsibilityId)));
                                    var expectedOtherCount = otherSlotAssignees.Count;

                                    foreach (var otherAssignee in swapCandidates)
                                    {
                                        var uOther = constraints.UserConstraints.First(x => x.UserId == otherAssignee.UserId);

                                        foreach (var rep in replaceable)
                                        {
                                            // کاربر جایگزین‌شونده نباید از قبل در شیفت دیگر حضور داشته باشد
                                            if (otherSlotAssignees.Any(osa => osa.UserId == rep.UserId)) continue;
                                            if (solution.HasAssignment(rep.UserId, otherShiftReq.ShiftId, date)) continue;

                                            var uRep = constraints.UserConstraints.First(x => x.UserId == rep.UserId);
                                            if (uRep.UnavailableDates.Any(d => d.Date == date.Date)) continue;
                                            if (uRep.UnavailableShiftSlots.Any(s => s.Date.Date == date.Date && s.ShiftLabel == otherShiftReq.ShiftLabel)) continue;

                                            if (!WouldPreserveQuotasOnInterShiftSwap(
                                                    solution, constraints,
                                                    uOther, otherShiftReq.ShiftLabel,
                                                    uRep, shiftReq.ShiftLabel,
                                                    date))
                                            {
                                                continue;
                                            }

                                            // تعویض آزمایشی با اطمینان از حذف موفق هر دو اسلات
                                            if (!solution.RemoveAssignment(rep.UserId, shiftReq.ShiftId, date)) continue;
                                            if (!solution.RemoveAssignment(otherAssignee.UserId, otherShiftReq.ShiftId, date))
                                            {
                                                solution.AddAssignment(rep.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: rep.IsOnCall, isSkeleton: rep.IsSkeleton);
                                                continue;
                                            }

                                            solution.AddAssignment(uOther.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel);
                                            solution.AddAssignment(uRep.UserId, otherShiftReq.ShiftId, date, otherShiftReq.ShiftLabel);

                                            var isSafe = true;

                                            if (AdjacentShiftRestGuard.GetViolations(solution, constraints).Count > 0 ||
                                                ShiftEligibilityGuard.GetViolations(solution, constraints).Count > 0 ||
                                                DailyDuplicateAssignmentGuard.GetViolations(solution, constraints).Count > 0 ||
                                                CoupledShiftRuleGuard.GetViolations(solution, constraints).Count > 0 ||
                                                MaxConsecutiveWorkdayRules.GetViolations(solution, constraints).Count > 0 ||
                                                (ShiftManagerRules.IsApplicable(constraints) && ShiftManagerMixGuard.GetViolations(solution, constraints).Count > 0) ||
                                                ApprovedRequestGuard.GetUnmetViolations(solution, constraints).Count > 0)
                                            {
                                                isSafe = false;
                                            }

                                            if (isSafe)
                                            {
                                                var newSlotAssignees = solution.GetShiftAssignments(shiftReq.ShiftId, date)
                                                    .Where(a => !a.IsOnCall)
                                                    .ToList();
                                                var newOtherAssignees = solution.GetShiftAssignments(otherShiftReq.ShiftId, date)
                                                    .Where(a => !a.IsOnCall)
                                                    .ToList();

                                                if (newSlotAssignees.Count != expectedSlotCount || newOtherAssignees.Count != expectedOtherCount)
                                                {
                                                    isSafe = false;
                                                }
                                                else
                                                {
                                                    AssignResponsibilitiesToSlot(
                                                        newSlotAssignees,
                                                        shiftReq,
                                                        date,
                                                        isHoliday,
                                                        constraints.UserConstraints,
                                                        constraints.DefaultDepartmentResponsibilityId);

                                                    AssignResponsibilitiesToSlot(
                                                        newOtherAssignees,
                                                        otherShiftReq,
                                                        date,
                                                        isHoliday,
                                                        constraints.UserConstraints,
                                                        constraints.DefaultDepartmentResponsibilityId);

                                                    var newSatisfiedThis = shiftReq.ResponsibilityRequirements.Sum(r => Math.Min(r.ForDate(date, isHoliday).RequiredTotalCount, newSlotAssignees.Count(x => x.ResponsibilityId == r.DepartmentResponsibilityId)));
                                                    var newSatisfiedOther = otherShiftReq.ResponsibilityRequirements.Sum(r => Math.Min(r.ForDate(date, isHoliday).RequiredTotalCount, newOtherAssignees.Count(x => x.ResponsibilityId == r.DepartmentResponsibilityId)));

                                                    if (newSatisfiedThis > prevSatisfied && newSatisfiedOther >= prevSatisfiedOther)
                                                    {
                                                        repaired = true;
                                                        break;
                                                    }
                                                    else
                                                    {
                                                        isSafe = false;
                                                    }
                                                }
                                            }

                                            if (!isSafe)
                                            {
                                                solution.RemoveAssignment(uOther.UserId, shiftReq.ShiftId, date, force: true);
                                                solution.RemoveAssignment(uRep.UserId, otherShiftReq.ShiftId, date, force: true);

                                                solution.AddAssignment(rep.UserId, shiftReq.ShiftId, date, shiftReq.ShiftLabel, isOnCall: rep.IsOnCall, isSkeleton: rep.IsSkeleton);
                                                solution.AddAssignment(otherAssignee.UserId, otherShiftReq.ShiftId, date, otherShiftReq.ShiftLabel, isOnCall: otherAssignee.IsOnCall, isSkeleton: otherAssignee.IsSkeleton);

                                                AssignResponsibilitiesToSlot(
                                                    slotAssignments,
                                                    shiftReq,
                                                    date,
                                                    isHoliday,
                                                    constraints.UserConstraints,
                                                    constraints.DefaultDepartmentResponsibilityId);

                                                AssignResponsibilitiesToSlot(
                                                    otherSlotAssignees,
                                                    otherShiftReq,
                                                    date,
                                                    isHoliday,
                                                    constraints.UserConstraints,
                                                    constraints.DefaultDepartmentResponsibilityId);
                                            }
                                        }

                                        if (repaired) break;
                                    }

                                    if (repaired) break;
                                }
                            }
                        }
                    }
                }

                if (!deficitsFound) break;
            }
            AssignResponsibilitiesToAllSlots(solution, constraints);
        }

        private static bool WouldPreserveQuotasOnInterShiftSwap(
            ShiftSolution solution,
            ShiftConstraints constraints,
            UserConstraint userLeavingOtherShift,
            ShiftLabel otherShiftLabel,
            UserConstraint userLeavingTargetShift,
            ShiftLabel targetShiftLabel,
            DateTime date)
        {
            if (!CanRemoveLabelWithoutViolatingQuota(solution, constraints, userLeavingOtherShift, otherShiftLabel, date))
            {
                return false;
            }

            if (!CanRemoveLabelWithoutViolatingQuota(solution, constraints, userLeavingTargetShift, targetShiftLabel, date))
            {
                return false;
            }

            if (otherShiftLabel == ShiftLabel.Night &&
                !NightQuotaEligibility.CanAssignInCoverageFill(solution, constraints, userLeavingTargetShift, date))
            {
                return false;
            }

            if (targetShiftLabel == ShiftLabel.Night &&
                !NightQuotaEligibility.CanAssignInCoverageFill(solution, constraints, userLeavingOtherShift, date))
            {
                return false;
            }

            return true;
        }

        private static bool CanRemoveLabelWithoutViolatingQuota(
            ShiftSolution solution,
            ShiftConstraints constraints,
            UserConstraint user,
            ShiftLabel label,
            DateTime date)
        {
            if (label == ShiftLabel.Night)
            {
                if (user.ExactNightShiftCount.HasValue &&
                    NightQuotaEligibility.CountNights(solution, user.UserId) <= user.ExactNightShiftCount.Value)
                {
                    return false;
                }

                if (user.ExactHolidayWeekendNightShiftCount.HasValue &&
                    constraints.IsHolidayWeekendNight(date) &&
                    NightQuotaEligibility.CountHolidayWeekendNights(solution, constraints, user.UserId) <= user.ExactHolidayWeekendNightShiftCount.Value)
                {
                    return false;
                }

                if (user.ExactHolidayShiftCount.HasValue &&
                    (constraints.IsHolidayWeekendNight(date) || constraints.IsHoliday(date)) &&
                    HolidayQuotaRules.CountTotalHolidayShifts(solution, constraints, user.UserId) <= user.ExactHolidayShiftCount.Value)
                {
                    return false;
                }
            }
            else if (label == ShiftLabel.Morning)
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

            return true;
        }
    }
}
