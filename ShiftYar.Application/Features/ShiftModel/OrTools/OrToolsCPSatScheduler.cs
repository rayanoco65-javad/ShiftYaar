using Google.OrTools.Sat;
using ShiftYar.Application.Features.ShiftModel.OrTools.Models;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ShiftYar.Domain.Enums.DepartmentModel.DepartmentEnums;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Features.ShiftModel.OrTools
{
    /// <summary>
    /// پیاده‌سازی الگوریتم OR-Tools CP-SAT برای بهینه‌سازی شیفت‌بندی
    /// </summary>
    public class OrToolsCPSatScheduler // حل‌کننده CP-SAT برای زمان‌بندی شیفت‌ها با OR-Tools
    {
        private readonly OrToolsConstraints _constraints; // محدودیت‌ها و داده‌های مسأله
        private readonly OrToolsParameters _parameters; // پارامترهای تنظیم حل‌کننده
        private readonly OrToolsStatistics _statistics; // آمار اجرا و خروجی حل‌کننده

        public OrToolsCPSatScheduler(OrToolsConstraints constraints, OrToolsParameters parameters) // سازنده با ورودی محدودیت‌ها و پارامترها
        {
            _constraints = constraints;
            _parameters = parameters;
            _statistics = new OrToolsStatistics();
        }

        /// <summary>
        /// اجرای الگوریتم OR-Tools CP-SAT
        /// </summary>
        public OrToolsShiftSolution Optimize() // اجرای فرآیند حل و تولید راه‌حل
        {
            var stopwatch = Stopwatch.StartNew();

            try
            {
                // ایجاد مدل CP-SAT
                var model = new CpModel();

                // ایجاد متغیرها
                var variables = CreateVariables(model);

                // اضافه کردن محدودیت‌ها
                AddHardConstraints(model, variables);
                AddSoftConstraints(model, variables);

                // تعریف تابع هدف
                var objective = DefineObjective(model, variables);
                model.Maximize(objective);

                // حل مدل
                var solver = new CpSolver();
                ConfigureSolver(solver);

                var status = solver.Solve(model);

                stopwatch.Stop();

                // جمع‌آوری نتایج
                var solution = ExtractSolution(solver, status, variables, stopwatch.Elapsed);

                return solution;
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                _statistics.SolverLogs.Add($"Error: {ex.Message}");

                return new OrToolsShiftSolution
                {
                    Status = OrToolsSolverStatus.Abnormal,
                    SolveTime = stopwatch.Elapsed,
                    Violations = new List<string> { $"Solver error: {ex.Message}" }
                };
            }
        }

        /// <summary>
        /// ایجاد متغیرهای مدل
        /// </summary>
        private Dictionary<string, IntVar> CreateVariables(CpModel model) // تعریف متغیرهای تصمیم‌گیری (انتساب‌ها و کمکی)
        {
            var variables = new Dictionary<string, IntVar>();
            int variableIndex = 0;

            // ایجاد متغیرهای انتساب
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                {
                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        var assignmentKey = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                        var onCallKey = OrToolsVariableKeys.GetOnCallKey(userIndex, shiftIndex, dateIndex);

                        // متغیر انتساب (0 یا 1)
                        variables[assignmentKey] = model.NewBoolVar(assignmentKey);

                        // متغیر آماده‌باش (0 یا 1)
                        variables[onCallKey] = model.NewBoolVar(onCallKey);

                        // ذخیره ایندکس متغیرها
                        var user = _constraints.UserConstraints[userIndex];
                        var shift = _constraints.ShiftRequirements[shiftIndex];
                        var date = _constraints.StartDate.AddDays(dateIndex);

                        user.AssignmentVariables[assignmentKey] = variableIndex++;
                        user.OnCallVariables[onCallKey] = variableIndex++;
                        shift.AssignmentVariables[assignmentKey] = variableIndex++;
                        shift.OnCallVariables[onCallKey] = variableIndex++;
                    }
                }
            }

            // ایجاد متغیرهای کمکی برای محدودیت‌های نرم
            CreateAuxiliaryVariables(model, variables);

            _statistics.NumVariables = variables.Count;
            return variables;
        }

        /// <summary>
        /// ایجاد متغیرهای کمکی
        /// </summary>
        private void CreateAuxiliaryVariables(CpModel model, Dictionary<string, IntVar> variables) // تعریف متغیرهای کمکی (تعادل جنسیت/تخصص)
        {
            // متغیرهای تعادل جنسیتی
            for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
            {
                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    for (int genderIndex = 0; genderIndex < 2; genderIndex++)
                    {
                        var key = OrToolsVariableKeys.GetGenderBalanceKey(shiftIndex, dateIndex, genderIndex);
                        variables[key] = model.NewIntVar(0, _constraints.NumUsers, key);
                    }
                }
            }

            // متغیرهای تعادل تخصص
            for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
            {
                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    for (int specialtyIndex = 0; specialtyIndex < _constraints.NumSpecialties; specialtyIndex++)
                    {
                        var key = OrToolsVariableKeys.GetSpecialtyBalanceKey(shiftIndex, dateIndex, specialtyIndex);
                        variables[key] = model.NewIntVar(0, _constraints.NumUsers, key);
                    }
                }
            }
        }

        /// <summary>
        /// اضافه کردن محدودیت‌های سخت
        /// </summary>
        private void AddHardConstraints(CpModel model, Dictionary<string, IntVar> variables) // افزودن قیود قطعی
        {
            // محدودیت: دسترسی، عدم حضور، درخواست‌های اجباری، شیفت مقید و قوانین استراحت بعد از شب
            AddUserEligibilityAndAvailabilityConstraints(model, variables);

            // محدودیت: سقف شیفت روزانه و ترکیب مجاز در یک روز
            if (_constraints.HardRules.ForbidDuplicateDailyAssignments)
            {
                AddDailyAssignmentConstraints(model, variables);
            }

            // محدودیت: رعایت ظرفیت موردنیاز هر تخصص
            if (_constraints.HardRules.EnforceSpecialtyCapacity)
            {
                AddSpecialtyCapacityConstraints(model, variables);
            }

            // محدودیت: حداکثر روزهای کاری متوالی
            if (_constraints.HardRules.EnforceMaxConsecutiveShifts)
            {
                AddMaxConsecutiveShiftsConstraints(model, variables);
            }
        }

        private void AddUserEligibilityAndAvailabilityConstraints(CpModel model, Dictionary<string, IntVar> variables)
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                var unavailableDates = user.UnavailableDateIndices.ToHashSet();
                var unavailableSlots = user.UnavailableShiftSlots.ToHashSet();
                var requiredSlots = user.RequiredShiftSlots.ToHashSet();

                var proxyUser = new SimulatedAnnealing.Models.UserConstraint
                {
                    UserId = user.UserId,
                    ShiftType = user.ShiftType,
                    ShiftSubType = user.ShiftSubType,
                    TwoShiftRotationPattern = user.TwoShiftRotationPattern,
                    AllowedShiftPermissions = user.AllowedShiftPermissions ??
                        Application.Common.Utilities.ShiftEligibilityResolver.ResolvePermissions(
                            null, user.ShiftType, user.ShiftSubType, user.TwoShiftRotationPattern),
                    IsWeeklyAlternatingActive = user.IsWeeklyAlternatingActive,
                    FirstWeekShiftLabel = user.FirstWeekShiftLabel,
                    UnavailableDates = user.UnavailableDateIndices
                        .Select(idx => _constraints.StartDate.Date.AddDays(idx))
                        .ToList(),
                    UnavailableShiftSlots = user.UnavailableShiftSlots
                        .Select(s => new SimulatedAnnealing.Models.ShiftSlotConstraint
                        {
                            Date = _constraints.StartDate.Date.AddDays(s.DateIndex),
                            ShiftLabel = s.Label
                        })
                        .ToList(),
                    RequiredShiftSlots = user.RequiredShiftSlots
                        .Select(s => new SimulatedAnnealing.Models.ShiftSlotConstraint
                        {
                            Date = _constraints.StartDate.Date.AddDays(s.DateIndex),
                            ShiftLabel = s.Label
                        })
                        .ToList(),
                    WeeklyDayPatternRules = user.WeeklyDayPatternRules.ToList(),
                    NightAllowedWeekdaysRules = user.NightAllowedWeekdaysRules.ToList(),
                    OddEvenWeekdayPatternRules = user.OddEvenWeekdayPatternRules.ToList()
                };

                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    var date = _constraints.StartDate.Date.AddDays(dateIndex);
                    var isHoliday = _constraints.IsHolidayDayIndex(dateIndex);

                    for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                    {
                        var shift = _constraints.ShiftRequirements[shiftIndex];
                        var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                        if (!variables.TryGetValue(key, out var assignVar))
                        {
                            continue;
                        }

                        var isRequired = requiredSlots.Contains((dateIndex, shift.ShiftLabel));
                        if (isRequired)
                        {
                            continue;
                        }

                        if (!user.IsActive ||
                            unavailableDates.Contains(dateIndex) ||
                            unavailableSlots.Contains((dateIndex, shift.ShiftLabel)) ||
                            (user.ShiftType == ShiftTypes.FixedShift && isHoliday) ||
                            !Application.Common.Utilities.ShiftEligibilityResolver.MayTakeLabelOnDate(
                                proxyUser, shift.ShiftLabel, date, _constraints.StartDate))
                        {
                            model.Add(assignVar == 0);
                        }
                    }

                    // اعمال درخواست‌های ON تأییدشده
                    foreach (var reqSlot in requiredSlots.Where(s => s.DateIndex == dateIndex))
                    {
                        var matchingVars = new List<IntVar>();
                        for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                        {
                            if (_constraints.ShiftRequirements[shiftIndex].ShiftLabel == reqSlot.Label &&
                                variables.TryGetValue(OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex), out var v))
                            {
                                matchingVars.Add(v);
                            }
                        }

                        if (matchingVars.Count > 0)
                        {
                            model.Add(LinearExpr.Sum(matchingVars) >= 1);
                        }
                    }

                    // قوانین شیفت مقید هم‌روز
                    if (user.MorningRequiresEvening || user.MorningRequiresNight ||
                        user.EveningRequiresMorning || user.NightRequiresMorning)
                    {
                        var mVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Morning);
                        var eVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Evening);
                        var nVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Night);

                        if (user.MorningRequiresEvening && mVars.Count > 0 && eVars.Count > 0)
                            model.Add(LinearExpr.Sum(mVars) <= LinearExpr.Sum(eVars));
                        if (user.MorningRequiresNight && mVars.Count > 0 && nVars.Count > 0)
                            model.Add(LinearExpr.Sum(mVars) <= LinearExpr.Sum(nVars));
                        if (user.EveningRequiresMorning && eVars.Count > 0 && mVars.Count > 0)
                            model.Add(LinearExpr.Sum(eVars) <= LinearExpr.Sum(mVars));
                        if (user.NightRequiresMorning && nVars.Count > 0 && mVars.Count > 0)
                            model.Add(LinearExpr.Sum(nVars) <= LinearExpr.Sum(mVars));
                    }

                    // قوانین شیفت مقید هفتگی/زوج-فرد برای همین تاریخ
                    {
                        var mVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Morning);
                        var eVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Evening);
                        var nVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Night);

                        var weeklyRule = Application.Common.Utilities.UserWeeklyPatternRules.GetMatchingWeeklyDayPattern(proxyUser, date);
                        if (weeklyRule != null &&
                            Application.Common.Utilities.UserWeeklyPatternRules.PatternIncludesCoupledPair(weeklyRule.TargetPattern))
                        {
                            var isUnavailDay = unavailableDates.Contains(dateIndex);
                            var mOff = isUnavailDay || unavailableSlots.Contains((dateIndex, ShiftLabel.Morning));
                            var eOff = isUnavailDay || unavailableSlots.Contains((dateIndex, ShiftLabel.Evening));
                            var nOff = isUnavailDay || unavailableSlots.Contains((dateIndex, ShiftLabel.Night));

                            if (weeklyRule.TargetPattern == Domain.Enums.ShiftRequestModel.ShiftRequestPattern.MorningEvening &&
                                mVars.Count > 0 && eVars.Count > 0 && !mOff && !eOff)
                            {
                                model.Add(LinearExpr.Sum(mVars) == LinearExpr.Sum(eVars));
                            }
                            else if (weeklyRule.TargetPattern == Domain.Enums.ShiftRequestModel.ShiftRequestPattern.MorningNight &&
                                mVars.Count > 0 && nVars.Count > 0 && !mOff && !nOff)
                            {
                                model.Add(LinearExpr.Sum(mVars) == LinearExpr.Sum(nVars));
                            }
                        }

                        var oddEvenPattern = Application.Common.Utilities.UserWeeklyPatternRules.GetOddEvenPatternForDate(proxyUser, date);
                        if (oddEvenPattern.HasValue && _constraints.GlobalConstraints.MaxShiftsPerDay >= 2)
                        {
                            var isUnavailDay = unavailableDates.Contains(dateIndex);
                            var mOff = isUnavailDay || unavailableSlots.Contains((dateIndex, ShiftLabel.Morning));
                            var eOff = isUnavailDay || unavailableSlots.Contains((dateIndex, ShiftLabel.Evening));

                            if (oddEvenPattern.Value == Domain.Enums.ShiftRequestModel.ShiftRequestPattern.MorningEvening &&
                                mVars.Count > 0 && eVars.Count > 0 && !mOff && !eOff)
                            {
                                model.Add(LinearExpr.Sum(mVars) == LinearExpr.Sum(eVars));
                            }
                            else if (oddEvenPattern.Value == Domain.Enums.ShiftRequestModel.ShiftRequestPattern.Evening &&
                                requiredSlots.Contains((dateIndex, ShiftLabel.Morning)) &&
                                !eOff && eVars.Count > 0 &&
                                Application.Common.Utilities.ShiftEligibilityResolver.SupportsMorningEveningCombo(proxyUser, _constraints.GlobalConstraints.MaxShiftsPerDay))
                            {
                                model.Add(LinearExpr.Sum(eVars) >= 1);
                            }
                            else if (oddEvenPattern.Value == Domain.Enums.ShiftRequestModel.ShiftRequestPattern.Morning &&
                                requiredSlots.Contains((dateIndex, ShiftLabel.Evening)) &&
                                !mOff && mVars.Count > 0 &&
                                Application.Common.Utilities.ShiftEligibilityResolver.SupportsMorningEveningCombo(proxyUser, _constraints.GlobalConstraints.MaxShiftsPerDay))
                            {
                                model.Add(LinearExpr.Sum(mVars) >= 1);
                            }
                        }
                    }
                }

                // قوانین استراحت بعد از شب در طول بازه (d -> d+1)
                var allowEvening = user.AllowEveningAfterNightShift ?? _constraints.HardRules.AllowEveningAfterNightShift;
                var allowNight = user.AllowNightShiftAfterNightShift ?? _constraints.HardRules.AllowNightShiftAfterNightShift;

                for (int dateIndex = 0; dateIndex < _constraints.NumDays - 1; dateIndex++)
                {
                    var nightVars = GetLabelVarsForDay(variables, userIndex, dateIndex, ShiftLabel.Night);
                    if (nightVars.Count == 0)
                    {
                        continue;
                    }

                    var nextMorningVars = GetLabelVarsForDay(variables, userIndex, dateIndex + 1, ShiftLabel.Morning);
                    if (nextMorningVars.Count > 0 &&
                        !(requiredSlots.Contains((dateIndex, ShiftLabel.Night)) &&
                          requiredSlots.Contains((dateIndex + 1, ShiftLabel.Morning))))
                    {
                        model.Add(LinearExpr.Sum(nightVars) + LinearExpr.Sum(nextMorningVars) <= 1);
                    }

                    if (!allowEvening)
                    {
                        var nextEveningVars = GetLabelVarsForDay(variables, userIndex, dateIndex + 1, ShiftLabel.Evening);
                        if (nextEveningVars.Count > 0 &&
                            !(requiredSlots.Contains((dateIndex, ShiftLabel.Night)) &&
                              requiredSlots.Contains((dateIndex + 1, ShiftLabel.Evening))))
                        {
                            model.Add(LinearExpr.Sum(nightVars) + LinearExpr.Sum(nextEveningVars) <= 1);
                        }
                    }

                    if (!allowNight)
                    {
                        var nextNightVars = GetLabelVarsForDay(variables, userIndex, dateIndex + 1, ShiftLabel.Night);
                        if (nextNightVars.Count > 0 &&
                            !(requiredSlots.Contains((dateIndex, ShiftLabel.Night)) &&
                              requiredSlots.Contains((dateIndex + 1, ShiftLabel.Night))))
                        {
                            model.Add(LinearExpr.Sum(nightVars) + LinearExpr.Sum(nextNightVars) <= 1);
                        }
                    }
                }
            }
        }

        private List<IntVar> GetLabelVarsForDay(
            Dictionary<string, IntVar> variables,
            int userIndex,
            int dateIndex,
            ShiftLabel label)
        {
            var result = new List<IntVar>();
            for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
            {
                if (_constraints.ShiftRequirements[shiftIndex].ShiftLabel == label &&
                    variables.TryGetValue(OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex), out var v))
                {
                    result.Add(v);
                }
            }
            return result;
        }

        /// <summary>
        /// اضافه کردن محدودیت‌های نرم
        /// </summary>
        private void AddSoftConstraints(CpModel model, Dictionary<string, IntVar> variables) // افزودن قیود نرم (با جریمه)
        {
            // محدودیت نرم: تعادل جنسیتی
            if (_constraints.GlobalConstraints.RequireGenderBalance)
            {
                AddGenderBalanceConstraints(model, variables);
            }

            // محدودیت نرم: حداکثر شیفت هفتگی
            if (!_constraints.HardRules.EnforceWeeklyMaxShifts)
            {
                AddWeeklyMaxShiftsConstraints(model, variables);
            }

            // محدودیت شیفت شب: سهمیه دقیق / سقف سخت / سقف نرم
            AddMonthlyNightShiftsConstraints(model, variables);

            // سهمیه دقیق شیفت‌های روز (صبح، عصر، تعطیل)
            AddMonthlyDayShiftQuotasConstraints(model, variables);
        }

        private void AddMonthlyDayShiftQuotasConstraints(CpModel model, Dictionary<string, IntVar> variables)
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];

                if (user.ExactMorningShiftCount.HasValue)
                {
                    var vars = GetAllLabelVars(variables, userIndex, ShiftLabel.Morning, holidayOnly: false);
                    if (vars.Count > 0)
                        model.Add(LinearExpr.Sum(vars) >= Math.Min(user.ExactMorningShiftCount.Value, vars.Count));
                }

                if (user.ExactHolidayMorningShiftCount.HasValue)
                {
                    var vars = GetAllLabelVars(variables, userIndex, ShiftLabel.Morning, holidayOnly: true);
                    if (vars.Count > 0)
                        model.Add(LinearExpr.Sum(vars) >= Math.Min(user.ExactHolidayMorningShiftCount.Value, vars.Count));
                }

                if (user.ExactEveningShiftCount.HasValue)
                {
                    var vars = GetAllLabelVars(variables, userIndex, ShiftLabel.Evening, holidayOnly: false);
                    if (vars.Count > 0)
                        model.Add(LinearExpr.Sum(vars) >= Math.Min(user.ExactEveningShiftCount.Value, vars.Count));
                }

                if (user.ExactHolidayEveningShiftCount.HasValue)
                {
                    var vars = GetAllLabelVars(variables, userIndex, ShiftLabel.Evening, holidayOnly: true);
                    if (vars.Count > 0)
                        model.Add(LinearExpr.Sum(vars) >= Math.Min(user.ExactHolidayEveningShiftCount.Value, vars.Count));
                }

                if (user.ExactHolidayShiftCount.HasValue)
                {
                    var holidayVars = new List<IntVar>();
                    for (int d = 0; d < _constraints.NumDays; d++)
                    {
                        if (!_constraints.IsHolidayDayIndex(d)) continue;
                        for (int s = 0; s < _constraints.NumShifts; s++)
                        {
                            if (variables.TryGetValue(OrToolsVariableKeys.GetAssignmentKey(userIndex, s, d), out var v))
                                holidayVars.Add(v);
                        }
                    }
                    if (holidayVars.Count > 0)
                        model.Add(LinearExpr.Sum(holidayVars) >= Math.Min(user.ExactHolidayShiftCount.Value, holidayVars.Count));
                }
            }
        }

        private List<IntVar> GetAllLabelVars(
            Dictionary<string, IntVar> variables,
            int userIndex,
            ShiftLabel label,
            bool holidayOnly)
        {
            var result = new List<IntVar>();
            for (int d = 0; d < _constraints.NumDays; d++)
            {
                if (holidayOnly && !_constraints.IsHolidayDayIndex(d)) continue;
                for (int s = 0; s < _constraints.NumShifts; s++)
                {
                    if (_constraints.ShiftRequirements[s].ShiftLabel == label &&
                        variables.TryGetValue(OrToolsVariableKeys.GetAssignmentKey(userIndex, s, d), out var v))
                    {
                        result.Add(v);
                    }
                }
            }
            return result;
        }

        private SimulatedAnnealing.Models.UserConstraint CreateProxyUser(OrToolsUserConstraint user)
        {
            return new SimulatedAnnealing.Models.UserConstraint
            {
                UserId = user.UserId,
                ShiftType = user.ShiftType,
                ShiftSubType = user.ShiftSubType,
                TwoShiftRotationPattern = user.TwoShiftRotationPattern,
                AllowedShiftPermissions = user.AllowedShiftPermissions ??
                    Application.Common.Utilities.ShiftEligibilityResolver.ResolvePermissions(
                        null, user.ShiftType, user.ShiftSubType, user.TwoShiftRotationPattern),
                IsWeeklyAlternatingActive = user.IsWeeklyAlternatingActive,
                FirstWeekShiftLabel = user.FirstWeekShiftLabel,
                MorningRequiresEvening = user.MorningRequiresEvening,
                MorningRequiresNight = user.MorningRequiresNight,
                EveningRequiresMorning = user.EveningRequiresMorning,
                NightRequiresMorning = user.NightRequiresMorning,
                UnavailableDates = user.UnavailableDateIndices
                    .Select(idx => _constraints.StartDate.Date.AddDays(idx))
                    .ToList(),
                UnavailableShiftSlots = user.UnavailableShiftSlots
                    .Select(s => new SimulatedAnnealing.Models.ShiftSlotConstraint
                    {
                        Date = _constraints.StartDate.Date.AddDays(s.DateIndex),
                        ShiftLabel = s.Label
                    })
                    .ToList(),
                RequiredShiftSlots = user.RequiredShiftSlots
                    .Select(s => new SimulatedAnnealing.Models.ShiftSlotConstraint
                    {
                        Date = _constraints.StartDate.Date.AddDays(s.DateIndex),
                        ShiftLabel = s.Label
                    })
                    .ToList(),
                WeeklyDayPatternRules = user.WeeklyDayPatternRules.ToList(),
                NightAllowedWeekdaysRules = user.NightAllowedWeekdaysRules.ToList(),
                OddEvenWeekdayPatternRules = user.OddEvenWeekdayPatternRules.ToList()
            };
        }

        /// <summary>
        /// محدودیت: سقف شیفت روزانه و مجوزهای ترکیب هم‌روز (صبح+عصر / صبح+شب)
        /// </summary>
        private void AddDailyAssignmentConstraints(CpModel model, Dictionary<string, IntVar> variables) // محدودیت سقف روزانه برای هر کاربر
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                var proxyUser = CreateProxyUser(user);

                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    var dailyAssignments = new List<IntVar>();
                    var morningAssignments = new List<IntVar>();
                    var eveningAssignments = new List<IntVar>();
                    var nightAssignments = new List<IntVar>();

                    for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                    {
                        var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                        if (!variables.ContainsKey(key))
                        {
                            continue;
                        }

                        var assignVar = variables[key];
                        dailyAssignments.Add(assignVar);
                        var label = _constraints.ShiftRequirements[shiftIndex].ShiftLabel;
                        if (label == Domain.Enums.ShiftModel.ShiftEnums.ShiftLabel.Morning)
                        {
                            morningAssignments.Add(assignVar);
                        }
                        else if (label == Domain.Enums.ShiftModel.ShiftEnums.ShiftLabel.Evening)
                        {
                            eveningAssignments.Add(assignVar);
                        }
                        else if (label == Domain.Enums.ShiftModel.ShiftEnums.ShiftLabel.Night)
                        {
                            nightAssignments.Add(assignVar);
                        }
                    }

                    var date = _constraints.StartDate.Date.AddDays(dateIndex);
                    var requiredToday = user.RequiredShiftSlots.Count(s => s.DateIndex == dateIndex);
                    var hasCoupled = user.MorningRequiresEvening || user.MorningRequiresNight ||
                                     user.EveningRequiresMorning || user.NightRequiresMorning ||
                                     Application.Common.Utilities.UserWeeklyPatternRules.HasDateCoupledRule(proxyUser, date);
                    var maxPerDay = _constraints.HardRules.EnforceMaxShiftsPerDay
                        ? Math.Max(1, _constraints.GlobalConstraints.MaxShiftsPerDay)
                        : 2;
                    var effectiveMax = Math.Max(maxPerDay, requiredToday);
                    if (hasCoupled && effectiveMax < 2)
                    {
                        effectiveMax = 2;
                    }

                    if (dailyAssignments.Count > 0)
                    {
                        model.Add(LinearExpr.Sum(dailyAssignments) <= effectiveMax);
                    }

                    var morningRequired = user.RequiredShiftSlots.Any(s => s.DateIndex == dateIndex && s.Label == ShiftLabel.Morning);
                    var eveningRequired = user.RequiredShiftSlots.Any(s => s.DateIndex == dateIndex && s.Label == ShiftLabel.Evening);
                    var nightRequired = user.RequiredShiftSlots.Any(s => s.DateIndex == dateIndex && s.Label == ShiftLabel.Night);

                    var maxForMorEve = proxyUser.CanBypassMaxShiftsPerDay(new[] { ShiftLabel.Morning, ShiftLabel.Evening }, date)
                        ? Math.Max(effectiveMax, 2)
                        : effectiveMax;
                    var allowMorningEvening = (morningRequired && eveningRequired) ||
                        Application.Common.Utilities.ShiftEligibilityResolver.IsAssignmentAllowed(
                            proxyUser,
                            new[] { ShiftLabel.Morning },
                            ShiftLabel.Evening,
                            maxForMorEve,
                            _constraints.HardRules.ForbidDuplicateDailyAssignments,
                            date,
                            _constraints.StartDate);

                    var maxForMorNight = proxyUser.CanBypassMaxShiftsPerDay(new[] { ShiftLabel.Morning, ShiftLabel.Night }, date)
                        ? Math.Max(effectiveMax, 2)
                        : effectiveMax;
                    var allowMorningNight = (morningRequired && nightRequired) ||
                        Application.Common.Utilities.ShiftEligibilityResolver.IsAssignmentAllowed(
                            proxyUser,
                            new[] { ShiftLabel.Morning },
                            ShiftLabel.Night,
                            maxForMorNight,
                            _constraints.HardRules.ForbidDuplicateDailyAssignments,
                            date,
                            _constraints.StartDate);

                    if (!allowMorningEvening)
                    {
                        foreach (var morningVar in morningAssignments)
                        {
                            foreach (var eveningVar in eveningAssignments)
                            {
                                model.Add(morningVar + eveningVar <= 1);
                            }
                        }
                    }

                    if (!allowMorningNight)
                    {
                        foreach (var morningVar in morningAssignments)
                        {
                            foreach (var nightVar in nightAssignments)
                            {
                                model.Add(morningVar + nightVar <= 1);
                            }
                        }
                    }

                    // عصر+شب همان روز ممنوع (مگر هر دو صراحتاً درخواست تأییدشده باشند)
                    if (!(eveningRequired && nightRequired))
                    {
                        foreach (var nightVar in nightAssignments)
                        {
                            foreach (var eveningVar in eveningAssignments)
                            {
                                model.Add(nightVar + eveningVar <= 1);
                            }
                        }
                    }

                    if (_constraints.HardRules.ForbidDuplicateDailyAssignments)
                    {
                        if (morningAssignments.Count > 1)
                            model.Add(LinearExpr.Sum(morningAssignments) <= 1);
                        if (eveningAssignments.Count > 1)
                            model.Add(LinearExpr.Sum(eveningAssignments) <= 1);
                        if (nightAssignments.Count > 1)
                            model.Add(LinearExpr.Sum(nightAssignments) <= 1);
                    }
                }
            }
        }


        /// <summary>
        /// محدودیت: رعایت ظرفیت موردنیاز هر تخصص
        /// </summary>
        private void AddSpecialtyCapacityConstraints(CpModel model, Dictionary<string, IntVar> variables) // ظرفیت نیروی موردنیاز به‌ازای تخصص
        {
            for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
            {
                var shift = _constraints.ShiftRequirements[shiftIndex];

                foreach (var specialtyReq in shift.SpecialtyRequirements)
                {
                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        var maleAssignments = new List<IntVar>();
                        var femaleAssignments = new List<IntVar>();
                        var totalAssignments = new List<IntVar>();

                        for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
                        {
                            var user = _constraints.UserConstraints[userIndex];

                            if (user.SpecialtyId == specialtyReq.SpecialtyId)
                            {
                                var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                                if (variables.ContainsKey(key))
                                {
                                    totalAssignments.Add(variables[key]);

                                    if (user.Gender == UserGender.Male)
                                    {
                                        maleAssignments.Add(variables[key]);
                                    }
                                    else
                                    {
                                        femaleAssignments.Add(variables[key]);
                                    }
                                }
                            }
                        }

                        // محدودیت تعداد کل / جنسیت — با توجه به تعطیل بودن روز و تنظیمات روزانه
                        var date = _constraints.StartDate.Date.AddDays(dateIndex);
                        var day = specialtyReq.ForDate(date, _constraints.IsHolidayDayIndex(dateIndex));
                        if (totalAssignments.Count > 0)
                        {
                            var targetCount = Math.Min(day.RequiredTotalCount, totalAssignments.Count);
                            model.Add(LinearExpr.Sum(totalAssignments) >= targetCount);
                            model.Add(LinearExpr.Sum(totalAssignments) <= day.RequiredTotalCount);
                        }

                        // محدودیت جنسیت
                        if (maleAssignments.Count > 0 && maleAssignments.Count >= day.RequiredMaleCount)
                        {
                            model.Add(LinearExpr.Sum(maleAssignments) >= day.RequiredMaleCount);
                        }

                        if (femaleAssignments.Count > 0 && femaleAssignments.Count >= day.RequiredFemaleCount)
                        {
                            model.Add(LinearExpr.Sum(femaleAssignments) >= day.RequiredFemaleCount);
                        }
                    }

                    // الزام حضور مسئول شیفت (سطح ۱ و کل مسئولین) با تفکیک نوع روز
                    if (shift.ManagerRequiredCount > 0 ||
                        shift.ManagerMinLevel1Count > 0 ||
                        (shift.HolidayManagerRequiredCount ?? 0) > 0 ||
                        (shift.HolidayManagerMinLevel1Count ?? 0) > 0 ||
                        (shift.NonFridayHolidayManagerRequiredCount ?? 0) > 0 ||
                        (shift.NonFridayHolidayManagerMinLevel1Count ?? 0) > 0)
                    {
                        for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                        {
                            var date = _constraints.StartDate.AddDays(dateIndex);
                            var (reqManagerCount, reqMinLevel1Count) = shift.GetManagerRequirementForDate(
                                date,
                                _constraints.IsHolidayDayIndex(dateIndex));

                            if (reqManagerCount <= 0 && reqMinLevel1Count <= 0)
                                continue;

                            var managerVars = new List<IntVar>();
                            var level1Vars = new List<IntVar>();
                            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
                            {
                                var user = _constraints.UserConstraints[userIndex];
                                if (!user.CanBeShiftManager) continue;
                                var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                                if (!variables.TryGetValue(key, out var v)) continue;
                                managerVars.Add(v);
                                if (user.ShiftManagerLevel == 1)
                                {
                                    level1Vars.Add(v);
                                }
                            }

                            if (reqManagerCount > 0 && managerVars.Count >= reqManagerCount)
                            {
                                model.Add(LinearExpr.Sum(managerVars) >= reqManagerCount);
                            }

                            if (reqMinLevel1Count > 0 && level1Vars.Count >= reqMinLevel1Count)
                            {
                                model.Add(LinearExpr.Sum(level1Vars) >= reqMinLevel1Count);
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// محدودیت: حداقل استراحت بین شیفت‌ها
        /// </summary>
        private void AddMinRestDaysConstraints(CpModel model, Dictionary<string, IntVar> variables) // حداقل روز استراحت بین شیفت‌ها
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];

                for (int dateIndex = 0; dateIndex < _constraints.NumDays - user.MinRestDaysBetweenShifts; dateIndex++)
                {
                    for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                    {
                        var currentKey = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);

                        for (int nextDateIndex = dateIndex + 1; nextDateIndex <= dateIndex + user.MinRestDaysBetweenShifts; nextDateIndex++)
                        {
                            if (nextDateIndex < _constraints.NumDays)
                            {
                                for (int nextShiftIndex = 0; nextShiftIndex < _constraints.NumShifts; nextShiftIndex++)
                                {
                                    var nextKey = OrToolsVariableKeys.GetAssignmentKey(userIndex, nextShiftIndex, nextDateIndex);

                                    if (variables.ContainsKey(currentKey) && variables.ContainsKey(nextKey))
                                    {
                                        model.Add(variables[currentKey] + variables[nextKey] <= 1);
                                    }
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// محدودیت: حداکثر شیفت‌های متوالی
        /// </summary>
        private void AddMaxConsecutiveShiftsConstraints(CpModel model, Dictionary<string, IntVar> variables) // سقف روزهای کاری متوالی برای هر کاربر
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                if (user.ShiftType == ShiftTypes.FixedShift ||
                    user.MaxConsecutiveShifts <= 0 ||
                    _constraints.NumDays <= user.MaxConsecutiveShifts)
                {
                    continue;
                }

                var requiredDays = user.RequiredShiftSlots.Select(s => s.DateIndex).ToHashSet();
                var workedDayVars = new IntVar[_constraints.NumDays];
                for (int d = 0; d < _constraints.NumDays; d++)
                {
                    var dayAssigns = new List<IntVar>();
                    for (int s = 0; s < _constraints.NumShifts; s++)
                    {
                        if (variables.TryGetValue(OrToolsVariableKeys.GetAssignmentKey(userIndex, s, d), out var v))
                        {
                            dayAssigns.Add(v);
                        }
                    }

                    var workedVar = model.NewBoolVar($"worked_{userIndex}_{d}");
                    workedDayVars[d] = workedVar;
                    if (dayAssigns.Count == 0)
                    {
                        model.Add(workedVar == 0);
                    }
                    else
                    {
                        foreach (var v in dayAssigns)
                        {
                            model.Add(workedVar >= v);
                        }
                        model.Add(workedVar <= LinearExpr.Sum(dayAssigns));
                    }
                }

                var windowLen = user.MaxConsecutiveShifts + 1;
                for (int startDateIndex = 0; startDateIndex <= _constraints.NumDays - windowLen; startDateIndex++)
                {
                    var windowVars = new List<IntVar>(windowLen);
                    var hasRequired = false;
                    for (int offset = 0; offset < windowLen; offset++)
                    {
                        var d = startDateIndex + offset;
                        if (requiredDays.Contains(d))
                        {
                            hasRequired = true;
                            break;
                        }
                        windowVars.Add(workedDayVars[d]);
                    }

                    if (!hasRequired && windowVars.Count == windowLen)
                    {
                        model.Add(LinearExpr.Sum(windowVars) <= user.MaxConsecutiveShifts);
                    }
                }
            }
        }

        private void AddProductivityHourConstraints(CpModel model, Dictionary<string, IntVar> variables)
        {
            const double nightHolidayMultiplier = 1.5;

            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                if (!user.ProductivityRequiredHours.HasValue)
                {
                    continue;
                }

                var maxHours = user.OvertimeConsent
                    ? user.ProductivityRequiredHours.Value + user.MaxMonthlyOvertimeHours
                    : user.ProductivityRequiredHours.Value;
                var capMinutes = (long)Math.Round(maxHours * 60);
                var weightedAssignments = new List<LinearExpr>();

                for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                {
                    var shift = _constraints.ShiftRequirements[shiftIndex];
                    var duration = shift.DurationMinutes > 0 ? shift.DurationMinutes : 480;
                    var isNight = shift.ShiftLabel == ShiftLabel.Night;

                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                        if (!variables.ContainsKey(key))
                        {
                            continue;
                        }

                        var isHoliday = _constraints.IsHolidayDayIndex(dateIndex);
                        var weightedDuration = (long)Math.Round(duration * ((isNight || isHoliday) ? nightHolidayMultiplier : 1.0));
                        weightedAssignments.Add(LinearExpr.Term(variables[key], weightedDuration));
                    }
                }

                if (weightedAssignments.Count > 0)
                {
                    model.Add(LinearExpr.Sum(weightedAssignments) <= capMinutes);
                }
            }
        }

        /// <summary>
        /// محدودیت نرم: تعادل جنسیتی
        /// </summary>
        private void AddGenderBalanceConstraints(CpModel model, Dictionary<string, IntVar> variables) // تعادل جنسیتی در هر شیفت/روز
        {
            for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
            {
                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    var maleKey = OrToolsVariableKeys.GetGenderBalanceKey(shiftIndex, dateIndex, 0);
                    var femaleKey = OrToolsVariableKeys.GetGenderBalanceKey(shiftIndex, dateIndex, 1);

                    var maleAssignments = new List<IntVar>();
                    var femaleAssignments = new List<IntVar>();

                    for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
                    {
                        var user = _constraints.UserConstraints[userIndex];
                        var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);

                        if (variables.ContainsKey(key))
                        {
                            if (user.Gender == UserGender.Male)
                            {
                                maleAssignments.Add(variables[key]);
                            }
                            else
                            {
                                femaleAssignments.Add(variables[key]);
                            }
                        }
                    }

                    if (maleAssignments.Count > 0)
                    {
                        model.Add(variables[maleKey] == LinearExpr.Sum(maleAssignments));
                    }

                    if (femaleAssignments.Count > 0)
                    {
                        model.Add(variables[femaleKey] == LinearExpr.Sum(femaleAssignments));
                    }
                }
            }
        }

        /// <summary>
        /// محدودیت نرم: حداکثر شیفت هفتگی
        /// </summary>
        private void AddWeeklyMaxShiftsConstraints(CpModel model, Dictionary<string, IntVar> variables) // سقف نرم شیفت‌های هفتگی
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                var numWeeks = (_constraints.NumDays + 6) / 7; // تعداد هفته‌ها

                for (int weekIndex = 0; weekIndex < numWeeks; weekIndex++)
                {
                    var weeklyAssignments = new List<IntVar>();
                    var startDay = weekIndex * 7;
                    var endDay = Math.Min(startDay + 7, _constraints.NumDays);

                    for (int dateIndex = startDay; dateIndex < endDay; dateIndex++)
                    {
                        for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                        {
                            var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                            if (variables.ContainsKey(key))
                            {
                                weeklyAssignments.Add(variables[key]);
                            }
                        }
                    }

                    if (weeklyAssignments.Count > 0)
                    {
                        // محدودیت نرم: جریمه برای تجاوز از حد مجاز
                        var excessVar = model.NewIntVar(0, _constraints.NumDays, $"weekly_excess_{userIndex}_{weekIndex}");
                        model.Add(excessVar >= LinearExpr.Sum(weeklyAssignments) - user.MaxShiftsPerWeek);
                    }
                }
            }
        }

        /// <summary>
        /// محدودیت نرم: حداکثر شیفت شب ماهانه
        /// </summary>
        private void AddMonthlyNightShiftsConstraints(CpModel model, Dictionary<string, IntVar> variables) // سقف نرم شیفت‌های شب ماهانه
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                var nightShifts = new List<IntVar>();
                var holidayNightShifts = new List<IntVar>();

                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                    {
                        var shift = _constraints.ShiftRequirements[shiftIndex];

                        if (shift.ShiftLabel == ShiftLabel.Night)
                        {
                            var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                            if (variables.ContainsKey(key))
                            {
                                nightShifts.Add(variables[key]);
                                if (_constraints.IsHolidayWeekendNightDayIndex(dateIndex))
                                {
                                    holidayNightShifts.Add(variables[key]);
                                }
                            }
                        }
                    }
                }

                if (nightShifts.Count == 0)
                {
                    continue;
                }

                if (user.ExactNightShiftCount.HasValue)
                {
                    model.Add(LinearExpr.Sum(nightShifts) >= user.ExactNightShiftCount.Value);
                }
                else if (_constraints.HardRules.EnforceNightShiftMonthlyCap)
                {
                    model.Add(LinearExpr.Sum(nightShifts) <= user.MaxNightShiftsPerMonth);
                }
                else
                {
                    var excessVar = model.NewIntVar(0, _constraints.NumDays, $"monthly_night_excess_{userIndex}");
                    model.Add(excessVar >= LinearExpr.Sum(nightShifts) - user.MaxNightShiftsPerMonth);
                }

                if (user.ExactHolidayWeekendNightShiftCount.HasValue && holidayNightShifts.Count > 0)
                {
                    model.Add(LinearExpr.Sum(holidayNightShifts) >= user.ExactHolidayWeekendNightShiftCount.Value);
                }

                // اعمال شب ماه قبل روی روز اول ماه جدید
                if (user.HadNightShiftOnPreviousDay && _constraints.NumDays > 0)
                {
                    var allowEvening = user.AllowEveningAfterNightShift ?? _constraints.HardRules.AllowEveningAfterNightShift;
                    var allowNight = user.AllowNightShiftAfterNightShift ?? _constraints.HardRules.AllowNightShiftAfterNightShift;
                    for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                    {
                        var shift = _constraints.ShiftRequirements[shiftIndex];
                        if (Application.Common.Utilities.AdjacentShiftRestRules.IsForbiddenBackToBack(
                                ShiftLabel.Night,
                                _constraints.StartDate.Date.AddDays(-1),
                                shift.ShiftLabel,
                                _constraints.StartDate.Date,
                                allowEvening,
                                allowNight))
                        {
                            var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, 0);
                            if (variables.TryGetValue(key, out var day0Var))
                            {
                                model.Add(day0Var == 0);
                            }
                        }
                    }
                }

                // فاصله بین شب‌ها
                if (user.MinDaysBetweenNightShifts > 0)
                {
                    var nightByDay = new Dictionary<int, List<IntVar>>();
                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                        {
                            var shift = _constraints.ShiftRequirements[shiftIndex];
                            if (shift.ShiftLabel != ShiftLabel.Night) continue;
                            var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                            if (!variables.ContainsKey(key)) continue;
                            if (!nightByDay.ContainsKey(dateIndex))
                            {
                                nightByDay[dateIndex] = new List<IntVar>();
                            }

                            nightByDay[dateIndex].Add(variables[key]);
                        }
                    }

                    var days = nightByDay.Keys.OrderBy(d => d).ToList();
                    var requiredNightDays = user.RequiredShiftSlots
                        .Where(s => s.Label == ShiftLabel.Night)
                        .Select(s => s.DateIndex)
                        .ToHashSet();
                    for (var i = 0; i < days.Count; i++)
                    {
                        for (var j = i + 1; j < days.Count; j++)
                        {
                            if (days[j] - days[i] > user.MinDaysBetweenNightShifts)
                            {
                                break;
                            }

                            if (requiredNightDays.Contains(days[i]) && requiredNightDays.Contains(days[j]))
                            {
                                continue;
                            }

                            // اگر فاصله <= MinDaysBetweenNightShifts باشد، هر دو همزمان نمی‌توانند ۱ باشند
                            foreach (var a in nightByDay[days[i]])
                            {
                                foreach (var b in nightByDay[days[j]])
                                {
                                    model.Add(a + b <= 1);
                                }
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// تعریف تابع هدف
        /// </summary>
        private LinearExpr DefineObjective(CpModel model, Dictionary<string, IntVar> variables) // تعریف تابع هدف برای بیشینه‌سازی پوشش و کمینه‌سازی جریمه‌ها
        {
            var objectiveTerms = new List<LinearExpr>();

            // هدف: حداکثر کردن پوشش انتساب‌ها (وزن بالا تا جریمه‌های نرم باعث کمبود پوشش نشوند)
            foreach (var variable in variables.Values)
            {
                if (variable.Name().StartsWith("assign_"))
                {
                    objectiveTerms.Add(LinearExpr.Term(variable, 100000));
                }
            }

            // جریمه برای محدودیت‌های نرم
            AddSoftConstraintPenalties(model, variables, objectiveTerms);

            return LinearExpr.Sum(objectiveTerms);
        }

        /// <summary>
        /// اضافه کردن جریمه‌های محدودیت‌های نرم
        /// </summary>
        private void AddSoftConstraintPenalties(CpModel model, Dictionary<string, IntVar> variables, List<LinearExpr> objectiveTerms) // افزودن جریمه‌های قیود نرم به هدف
        {
            // جریمه برای عدم تعادل جنسیتی
            if (_constraints.GlobalConstraints.RequireGenderBalance)
            {
                for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                {
                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        var maleKey = OrToolsVariableKeys.GetGenderBalanceKey(shiftIndex, dateIndex, 0);
                        var femaleKey = OrToolsVariableKeys.GetGenderBalanceKey(shiftIndex, dateIndex, 1);

                        if (variables.ContainsKey(maleKey) && variables.ContainsKey(femaleKey))
                        {
                            var balancePenalty = model.NewIntVar(0, _constraints.NumUsers, $"gender_penalty_{shiftIndex}_{dateIndex}");
                            model.Add(balancePenalty >= variables[maleKey] - variables[femaleKey]);
                            model.Add(balancePenalty >= variables[femaleKey] - variables[maleKey]);

                            objectiveTerms.Add(LinearExpr.Term(balancePenalty, (int)(-_parameters.GenderBalanceWeight)));
                        }
                    }
                }
            }

            // جریمه برای ترجیحات کاربران
            AddUserPreferencePenalties(model, variables, objectiveTerms);

            // جریمه برای عدم تعادل توزیع هفتگی شیفت‌های هر کاربر در طول ماه
            AddWeeklySpreadPenalties(model, variables, objectiveTerms);

            // جریمه نرم برای کسری مسئولیت‌های تخصصی (اتاق عمل و ...) در حالت مسئولیت‌محور/ترکیبی
            AddResponsibilityPenalties(model, variables, objectiveTerms);

            // جریمه نرم برای اضافه کار مازاد بر ساعات موظفی بهره‌وری (بجای سقف سخت که باعث Infeasible می‌شود)
            if (_constraints.HardRules.EnforceProductivityHours)
            {
                AddProductivityHourSoftPenalties(model, variables, objectiveTerms);
            }
        }

        private void AddResponsibilityPenalties(CpModel model, Dictionary<string, IntVar> variables, List<LinearExpr> objectiveTerms)
        {
            if (_constraints.StaffingMode == DepartmentStaffingMode.LevelBased)
            {
                return;
            }

            for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
            {
                var shift = _constraints.ShiftRequirements[shiftIndex];
                if (shift.ResponsibilityRequirements == null || shift.ResponsibilityRequirements.Count == 0)
                {
                    continue;
                }

                for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                {
                    var date = _constraints.StartDate.Date.AddDays(dateIndex);
                    var isHoliday = _constraints.IsHolidayDayIndex(dateIndex);

                    foreach (var req in shift.ResponsibilityRequirements)
                    {
                        if (req.IsOptional) continue;

                        var dayCounts = req.ForDate(date, isHoliday);
                        if (dayCounts.RequiredTotalCount <= 0) continue;

                        var totalTerms = new List<LinearExpr>();
                        var maleTerms = new List<LinearExpr>();
                        var femaleTerms = new List<LinearExpr>();

                        for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
                        {
                            var user = _constraints.UserConstraints[userIndex];
                            if (!user.IsActive) continue;
                            if (!req.IsDefault && !user.ResponsibilityIds.Contains(req.DepartmentResponsibilityId)) continue;
                            if (_constraints.StaffingMode != DepartmentStaffingMode.ResponsibilityBased
                                && req.SpecialtyId.HasValue
                                && req.SpecialtyId.Value > 0
                                && user.SpecialtyId > 0
                                && user.SpecialtyId != req.SpecialtyId.Value)
                            {
                                continue;
                            }

                            var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                            if (!variables.TryGetValue(key, out var assignVar)) continue;

                            var term = LinearExpr.Term(assignVar, 1);
                            totalTerms.Add(term);
                            if (user.Gender == UserGender.Male) maleTerms.Add(term);
                            else if (user.Gender == UserGender.Female) femaleTerms.Add(term);
                        }

                        var shortTotal = model.NewIntVar(0, dayCounts.RequiredTotalCount, $"resp_short_tot_{shiftIndex}_{dateIndex}_{req.DepartmentResponsibilityId}");
                        model.Add((totalTerms.Count > 0 ? LinearExpr.Sum(totalTerms) : LinearExpr.Constant(0)) + shortTotal >= dayCounts.RequiredTotalCount);
                        objectiveTerms.Add(LinearExpr.Term(shortTotal, -500000));

                        if (dayCounts.RequiredMaleCount > 0)
                        {
                            var shortMale = model.NewIntVar(0, dayCounts.RequiredMaleCount, $"resp_short_m_{shiftIndex}_{dateIndex}_{req.DepartmentResponsibilityId}");
                            model.Add((maleTerms.Count > 0 ? LinearExpr.Sum(maleTerms) : LinearExpr.Constant(0)) + shortMale >= dayCounts.RequiredMaleCount);
                            objectiveTerms.Add(LinearExpr.Term(shortMale, -400000));
                        }

                        if (dayCounts.RequiredFemaleCount > 0)
                        {
                            var shortFemale = model.NewIntVar(0, dayCounts.RequiredFemaleCount, $"resp_short_f_{shiftIndex}_{dateIndex}_{req.DepartmentResponsibilityId}");
                            model.Add((femaleTerms.Count > 0 ? LinearExpr.Sum(femaleTerms) : LinearExpr.Constant(0)) + shortFemale >= dayCounts.RequiredFemaleCount);
                            objectiveTerms.Add(LinearExpr.Term(shortFemale, -400000));
                        }
                    }
                }
            }
        }

        private void AddProductivityHourSoftPenalties(CpModel model, Dictionary<string, IntVar> variables, List<LinearExpr> objectiveTerms)
        {
            const double nightHolidayMultiplier = 1.5;

            var desireWeights = new Dictionary<int, double>();
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var u = _constraints.UserConstraints[userIndex];
                if (!u.ProductivityRequiredHours.HasValue) continue;
                var w = _constraints.EnableOvertimeDistributionBySeniority && _constraints.OvertimePreferenceType != 2
                    ? SimulatedAnnealing.ShiftSeniorityDistributionGuard.ResolveOvertimeWeight(
                        u.ExperienceYears,
                        _constraints.OvertimePreferenceType,
                        _constraints.OvertimeSeniorityDistributionSlope)
                    : 1.0;
                desireWeights[userIndex] = Math.Max(0.05, w);
            }

            if (desireWeights.Count == 0)
            {
                return;
            }

            var consentingWeights = desireWeights
                .Where(kv => _constraints.UserConstraints[kv.Key].OvertimeConsent)
                .Select(kv => kv.Value)
                .ToList();
            var avgConsentingWeight = consentingWeights.Count > 0 ? consentingWeights.Average() : 1.0;
            var maxConsentingWeight = consentingWeights.Count > 0 ? consentingWeights.Max() : 1.0;

            var maxPossible = _constraints.NumDays * 2 * 1440L;
            var maxWeightedOvertime = model.NewIntVar(0, maxPossible * 100L, "max_weighted_overtime");
            var maxRotatingShortfall = model.NewIntVar(0, maxPossible, "max_rotating_shortfall");
            var maxNonConsentOvertime = model.NewIntVar(0, maxPossible, "max_nonconsent_overtime");
            var hasConsentingUser = false;
            var hasRotatingUser = false;
            var hasNonConsentUser = false;

            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                if (!user.ProductivityRequiredHours.HasValue)
                {
                    continue;
                }

                var reqMinutes = (long)Math.Round(user.ProductivityRequiredHours.Value * 60);
                var weightedAssignments = new List<LinearExpr>();

                for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                {
                    var shift = _constraints.ShiftRequirements[shiftIndex];
                    var duration = shift.DurationMinutes > 0 ? shift.DurationMinutes : 480;
                    var isNight = shift.ShiftLabel == ShiftLabel.Night;

                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                        if (!variables.TryGetValue(key, out var assignVar))
                        {
                            continue;
                        }

                        var isHoliday = _constraints.IsHolidayDayIndex(dateIndex);
                        var mult = (user.IncludedInProductivityPlan && (isNight || isHoliday)) ? nightHolidayMultiplier : 1.0;
                        var weightedDuration = (long)Math.Round(duration * mult);
                        weightedAssignments.Add(LinearExpr.Term(assignVar, weightedDuration));
                    }
                }

                if (weightedAssignments.Count == 0)
                {
                    continue;
                }

                var totalWeightedExpr = LinearExpr.Sum(weightedAssignments);

                // جریمه کسری از ساعات موظفی + توزیع عادلانه کسر کار بین پرسنل گردشی
                var shortfallHours = model.NewIntVar(0, maxPossible, $"productivity_shortfall_{userIndex}");
                model.Add(shortfallHours * 60 >= reqMinutes - totalWeightedExpr);
                objectiveTerms.Add(LinearExpr.Term(shortfallHours, -500));

                if (user.ShiftType != ShiftTypes.FixedShift)
                {
                    hasRotatingUser = true;
                    model.Add(maxRotatingShortfall >= shortfallHours);

                    var shortfallOver6 = model.NewIntVar(0, maxPossible, $"shortfall_over6_{userIndex}");
                    model.Add(shortfallOver6 >= shortfallHours - 6);
                    objectiveTerms.Add(LinearExpr.Term(shortfallOver6, -400));

                    var shortfallOver12 = model.NewIntVar(0, maxPossible, $"shortfall_over12_{userIndex}");
                    model.Add(shortfallOver12 >= shortfallHours - 12);
                    objectiveTerms.Add(LinearExpr.Term(shortfallOver12, -800));
                }

                // جریمه اضافه کار بالای ساعات موظفی (متناسب با تنظیم سابقه/رضایت)
                var excessHours = model.NewIntVar(0, maxPossible, $"overtime_excess_{userIndex}");
                model.Add(excessHours * 60 >= totalWeightedExpr - reqMinutes);

                if (!user.OvertimeConsent)
                {
                    hasNonConsentUser = true;
                    objectiveTerms.Add(LinearExpr.Term(excessHours, -2000));
                    if (user.ShiftType != ShiftTypes.FixedShift)
                    {
                        model.Add(maxNonConsentOvertime >= excessHours);
                    }
                }
                else
                {
                    hasConsentingUser = true;
                    var desire = desireWeights[userIndex];
                    var linearPenalty = Math.Clamp((int)Math.Round(20.0 * avgConsentingWeight / desire), 5, 100);
                    objectiveTerms.Add(LinearExpr.Term(excessHours, -linearPenalty));

                    // مقیاس معکوس وزن تمایل برای توزیع متناسب (Minimax روی اضافه کار نرمال‌شده)
                    var inverseScale = Math.Clamp((int)Math.Round(100.0 * maxConsentingWeight / desire), 100, 1000);
                    model.Add(maxWeightedOvertime >= excessHours * inverseScale);

                    // جریمه سنگین برای عبور از سقف مجاز اضافه کار ماهانه
                    var maxCapMinutes = (long)Math.Round((user.ProductivityRequiredHours.Value + user.MaxMonthlyOvertimeHours) * 60);
                    var overMaxCap = model.NewIntVar(0, maxPossible, $"overtime_overcap_{userIndex}");
                    model.Add(overMaxCap * 60 >= totalWeightedExpr - maxCapMinutes);
                    objectiveTerms.Add(LinearExpr.Term(overMaxCap, -3000));
                }
            }

            if (hasConsentingUser)
            {
                objectiveTerms.Add(LinearExpr.Term(maxWeightedOvertime, -1));
            }
            if (hasRotatingUser)
            {
                objectiveTerms.Add(LinearExpr.Term(maxRotatingShortfall, -1500));
            }
            if (hasNonConsentUser)
            {
                objectiveTerms.Add(LinearExpr.Term(maxNonConsentOvertime, -2000));
            }
        }

        private void AddWeeklySpreadPenalties(CpModel model, Dictionary<string, IntVar> variables, List<LinearExpr> objectiveTerms)
        {
            if (_constraints.NumDays <= 7)
            {
                return;
            }

            var weekGroups = Enumerable.Range(0, _constraints.NumDays)
                .GroupBy(d => Application.Common.Utilities.WeeklyShiftSpreadRules.GetWeekStartSaturday(
                    _constraints.StartDate.Date.AddDays(d)))
                .OrderBy(g => g.Key)
                .Select(g => g.ToList())
                .ToList();

            if (weekGroups.Count <= 1)
            {
                return;
            }

            var numDays = _constraints.NumDays;
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];
                if (user.ShiftType == ShiftTypes.FixedShift)
                {
                    continue;
                }

                var allUserVars = new List<IntVar>();
                var weekVarsList = new List<(int WeekDayCount, List<IntVar> Vars)>();

                foreach (var weekDays in weekGroups)
                {
                    var weekVars = new List<IntVar>();
                    foreach (var dateIndex in weekDays)
                    {
                        for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                        {
                            var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);
                            if (variables.TryGetValue(key, out var assignVar))
                            {
                                weekVars.Add(assignVar);
                                allUserVars.Add(assignVar);
                            }
                        }
                    }

                    if (weekVars.Count > 0)
                    {
                        weekVarsList.Add((weekDays.Count, weekVars));
                    }
                }

                if (allUserVars.Count == 0 || weekVarsList.Count <= 1)
                {
                    continue;
                }

                var totalExpr = LinearExpr.Sum(allUserVars);
                var maxScaled = numDays * numDays * 2;

                for (int w = 0; w < weekVarsList.Count; w++)
                {
                    var (weekDayCount, weekVars) = weekVarsList[w];
                    var weekExpr = LinearExpr.Sum(weekVars);
                    var excessVar = model.NewIntVar(0, maxScaled, $"weekly_spread_excess_{userIndex}_{w}");

                    // excess >= |weekShifts * numDays - totalShifts * weekDayCount| - numDays (تحمل ±۱ شیفت گرد کردن)
                    model.Add(excessVar >= weekExpr * numDays - totalExpr * weekDayCount - numDays);
                    model.Add(excessVar >= totalExpr * weekDayCount - weekExpr * numDays - numDays);

                    objectiveTerms.Add(LinearExpr.Term(excessVar, -1));
                }
            }
        }

        /// <summary>
        /// اضافه کردن جریمه‌های ترجیحات کاربران
        /// </summary>
        private void AddUserPreferencePenalties(CpModel model, Dictionary<string, IntVar> variables, List<LinearExpr> objectiveTerms) // پاداش/جریمه ترجیحات کاربر
        {
            for (int userIndex = 0; userIndex < _constraints.NumUsers; userIndex++)
            {
                var user = _constraints.UserConstraints[userIndex];

                for (int shiftIndex = 0; shiftIndex < _constraints.NumShifts; shiftIndex++)
                {
                    var shift = _constraints.ShiftRequirements[shiftIndex];

                    for (int dateIndex = 0; dateIndex < _constraints.NumDays; dateIndex++)
                    {
                        var key = OrToolsVariableKeys.GetAssignmentKey(userIndex, shiftIndex, dateIndex);

                        if (variables.ContainsKey(key))
                        {
                            // پاداش برای شیفت‌های ترجیحی
                            if (user.PreferredShifts.Contains(shift.ShiftLabel))
                            {
                                objectiveTerms.Add(LinearExpr.Term(variables[key], (int)_parameters.UserPreferenceWeight));
                            }

                            // جریمه برای شیفت‌های ناخواسته
                            if (user.UnwantedShifts.Contains(shift.ShiftLabel))
                            {
                                objectiveTerms.Add(LinearExpr.Term(variables[key], (int)(-_parameters.UserPreferenceWeight * 2)));
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// پیکربندی حل‌کننده
        /// </summary>
        private void ConfigureSolver(CpSolver solver) // پیکربندی پارامترهای حل‌کننده CP-SAT
        {
            solver.StringParameters = $"max_time_in_seconds:{_parameters.MaxTimeInSeconds}," +
                                    $"num_search_workers:{_parameters.NumSearchWorkers}," +
                                    $"log_search_progress:{_parameters.LogSearchProgress.ToString().ToLower()}," +
                                    $"relative_gap_limit:{_parameters.RelativeGapLimit}";

            if (_parameters.LogSearchProgress)
            {
                solver.StringParameters += ",log_to_stdout:true";
            }
        }

        /// <summary>
        /// استخراج راه‌حل از حل‌کننده
        /// </summary>
        private OrToolsShiftSolution ExtractSolution(CpSolver solver, CpSolverStatus status, Dictionary<string, IntVar> variables, TimeSpan solveTime) // استخراج راه‌حل از مدل حل‌شده
        {
            var solution = new OrToolsShiftSolution
            {
                Status = ConvertSolverStatus(status),
                SolveTime = solveTime,
                ObjectiveValue = solver.ObjectiveValue,
                NumVariables = variables.Count,
                NumConstraints = _statistics.NumConstraints
            };

            if (status == CpSolverStatus.Optimal || status == CpSolverStatus.Feasible)
            {
                // استخراج انتساب‌ها
                foreach (var kvp in variables)
                {
                    if (kvp.Key.StartsWith("assign_") && solver.Value(kvp.Value) == 1)
                    {
                        var parts = kvp.Key.Split('_');
                        if (parts.Length >= 4)
                        {
                            var userIndex = int.Parse(parts[1]);
                            var shiftIndex = int.Parse(parts[2]);
                            var dateIndex = int.Parse(parts[3]);

                            var user = _constraints.UserConstraints[userIndex];
                            var shift = _constraints.ShiftRequirements[shiftIndex];
                            var date = _constraints.StartDate.AddDays(dateIndex);

                            solution.AddAssignment(user.UserId, shift.ShiftId, date, shift.ShiftLabel);
                        }
                    }
                }

                // استخراج آمارهای حل‌کننده
                _statistics.Status = solution.Status;
                _statistics.SolveTime = solveTime;
                _statistics.ObjectiveValue = solver.ObjectiveValue;
                _statistics.NumBranches = (int)solver.NumBranches();
                _statistics.NumConflicts = (int)solver.NumConflicts();
                //_statistics.NumRestarts = (int)solver.NumRestarts();
                // نسخه فعلی OR-Tools متد NumRestarts را اکسپوز نمی‌کند
            }
            else
            {
                solution.Violations.Add($"Solver status: {status}");
            }

            return solution;
        }

        /// <summary>
        /// تبدیل وضعیت حل‌کننده
        /// </summary>
        private OrToolsSolverStatus ConvertSolverStatus(CpSolverStatus status) // نگاشت وضعیت OR-Tools به enum داخلی
        {
            switch (status)
            {
                case CpSolverStatus.Optimal: return OrToolsSolverStatus.Optimal;
                case CpSolverStatus.Feasible: return OrToolsSolverStatus.Feasible;
                case CpSolverStatus.Infeasible: return OrToolsSolverStatus.Infeasible;
                default: return OrToolsSolverStatus.Unknown; // سایر حالات در نسخه فعلی پشتیبانی نمی‌شوند
            }
        }

        /// <summary>
        /// دریافت آمارهای الگوریتم
        /// </summary>
        public OrToolsStatistics GetStatistics() // دریافت آمار اجرای حل‌کننده
        {
            return _statistics;
        }
    }
}
