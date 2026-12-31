using AutoMapper;
using Microsoft.Extensions.Logging.Abstractions;
using ShiftYar.Application.Common.Filters;
using ShiftYar.Application.Common.Mappings;
using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.DTOs.ShiftModel.ShiftRequestModel;
using ShiftYar.Application.Features.ShiftModel.OrTools;
using ShiftYar.Application.Features.ShiftModel.OrTools.Models;
using ShiftYar.Application.Features.ShiftModel.SimulatedAnnealing.Models;
using ShiftYar.Application.Features.ShiftRequestModel.Services;
using ShiftYar.Application.Interfaces.Persistence;
using ShiftYar.Domain.Entities.DepartmentModel;
using ShiftYar.Domain.Entities.ShiftDateModel;
using ShiftYar.Domain.Entities.ShiftModel;
using ShiftYar.Domain.Entities.ShiftRequestModel;
using ShiftYar.Domain.Entities.UserModel;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;
using static ShiftYar.Domain.Enums.UserModel.UserEnums;

namespace ShiftYar.Application.Tests;

public class ShiftRequestComboTests
{
    private sealed class InMemoryRepository<T> : IEfRepository<T> where T : class
    {
        public List<T> Items { get; } = new();
        private int _nextId = 1;

        public Task AddAsync(T entity)
        {
            var idProp = typeof(T).GetProperty("Id");
            if (idProp != null && idProp.CanWrite)
            {
                var current = idProp.GetValue(entity);
                var currentInt = current is int i ? i : 0;
                if (currentInt <= 0)
                {
                    if (idProp.PropertyType == typeof(int?))
                    {
                        idProp.SetValue(entity, (int?)_nextId++);
                    }
                    else if (idProp.PropertyType == typeof(int))
                    {
                        idProp.SetValue(entity, _nextId++);
                    }
                }
            }

            Items.Add(entity);
            return Task.CompletedTask;
        }

        public void Delete(T entity) => Items.Remove(entity);

        public Task<bool> ExistsAsync(Expression<Func<T, bool>> predicate)
        {
            var compiled = predicate.Compile();
            return Task.FromResult(Items.Any(compiled));
        }

        public Task<(List<T> Items, int TotalCount)> GetByFilterAsync(IFilter<T> filter = null, params string[] includes)
        {
            IEnumerable<T> query = Items;
            if (filter != null)
            {
                var expr = filter.GetExpression();
                if (expr != null)
                {
                    query = query.Where(expr.Compile());
                }
            }

            var list = query.ToList();
            return Task.FromResult((list, list.Count));
        }

        public Task<T> GetByIdAsync(object id, params string[] includes)
        {
            var idProp = typeof(T).GetProperty("Id", BindingFlags.Public | BindingFlags.Instance);
            if (idProp == null)
            {
                return Task.FromResult<T>(null);
            }

            var found = Items.FirstOrDefault(item => Equals(idProp.GetValue(item), id) ||
                                                   string.Equals(idProp.GetValue(item)?.ToString(), id?.ToString(), StringComparison.Ordinal));
            return Task.FromResult(found);
        }

        public Task SaveAsync() => Task.CompletedTask;

        public void Update(T entity)
        {
        }
    }

    private sealed class ServiceHarness
    {
        public InMemoryRepository<ShiftRequest> Requests { get; } = new();
        public InMemoryRepository<User> Users { get; } = new();
        public InMemoryRepository<Department> Departments { get; } = new();
        public InMemoryRepository<DepartmentSchedulingSettings> DeptSettings { get; } = new();
        public InMemoryRepository<Shift> Shifts { get; } = new();
        public InMemoryRepository<UserMonthlyNightQuota> NightQuotas { get; } = new();
        public InMemoryRepository<ShiftDate> ShiftDates { get; } = new();
        public ShiftRequestService Service { get; }

        public ServiceHarness()
        {
            var mapper = new MapperConfiguration(cfg => cfg.AddProfile<ShiftRequestProfile>()).CreateMapper();
            Service = new ShiftRequestService(
                Requests,
                Users,
                Departments,
                DeptSettings,
                Shifts,
                NightQuotas,
                ShiftDates,
                mapper,
                NullLogger<ShiftRequestService>.Instance);
        }
    }

    [Fact]
    public void TryResolvePatternFromLabels_HandlesValidAndInvalidCombinations()
    {
        Assert.True(ShiftRequestEnumHelpers.TryResolvePatternFromLabels(
            new[] { ShiftLabel.Morning, ShiftLabel.Evening },
            out var singleMe, out var patternMe, out var errorMe));
        Assert.Null(singleMe);
        Assert.Equal(ShiftRequestPattern.MorningEvening, patternMe);
        Assert.Null(errorMe);

        Assert.True(ShiftRequestEnumHelpers.TryResolvePatternFromLabels(
            new[] { ShiftLabel.Night, ShiftLabel.Morning },
            out var singleMn, out var patternMn, out var errorMn));
        Assert.Null(singleMn);
        Assert.Equal(ShiftRequestPattern.MorningNight, patternMn);
        Assert.Null(errorMn);

        Assert.True(ShiftRequestEnumHelpers.TryResolvePatternFromLabels(
            new[] { ShiftLabel.Evening },
            out var singleE, out var patternE, out var errorE));
        Assert.Equal(ShiftLabel.Evening, singleE);
        Assert.Null(patternE);
        Assert.Null(errorE);

        Assert.False(ShiftRequestEnumHelpers.TryResolvePatternFromLabels(
            new[] { ShiftLabel.Evening, ShiftLabel.Night },
            out _, out _, out var errorEn));
        Assert.NotNull(errorEn);
        Assert.Contains("عصر و شب", errorEn);

        Assert.False(ShiftRequestEnumHelpers.TryResolvePatternFromLabels(
            new[] { ShiftLabel.Morning, ShiftLabel.Evening, ShiftLabel.Night },
            out _, out _, out var errorThree));
        Assert.NotNull(errorThree);
        Assert.Contains("بیش از دو شیفت", errorThree);
    }

    [Fact]
    public async Task CreateAndUpdateShiftRequest_WithMorningEveningShiftLabels_PersistsSingleAtomicComboRequest()
    {
        var harness = new ServiceHarness();
        harness.Departments.Items.Add(new Department { Id = 3, SupervisorId = 100 });
        harness.Users.Items.Add(new User
        {
            Id = 10,
            DepartmentId = 3,
            FullName = "فاطمه رضایی",
            SpecialtyId = 1,
            ShiftType = ShiftTypes.RotatingShift
        });
        harness.NightQuotas.Items.Add(new UserMonthlyNightQuota
        {
            Id = 1,
            UserId = 10,
            PersianYear = 1405,
            PersianMonth = 8,
            ExactNightShiftCount = 2
        });

        var createRes = await harness.Service.CreateShiftRequestAsync(new ShiftRequestDtoAdd
        {
            UserId = 10,
            RequestPersianDate = "1405/08/14",
            RequestType = RequestType.SpecificShift,
            RequestAction = RequestAction.RequestToBeOnShift,
            ShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Evening }
        });

        Assert.True(createRes.IsSuccess, createRes.Message);
        Assert.Single(harness.Requests.Items);
        var stored = harness.Requests.Items[0];
        Assert.Null(stored.ShiftLabel);
        Assert.Equal(ShiftRequestPattern.MorningEvening, stored.TargetPattern);
        Assert.Equal(new[] { ShiftLabel.Morning, ShiftLabel.Evening }, createRes.Data.ShiftLabels);

        // ویرایش درخواست از صبح+عصر به تک‌شیفت عصر
        stored.User = harness.Users.Items[0];
        var updateRes = await harness.Service.UpdateShiftRequestByUserAsync(stored.Id!.Value, new ShiftRequestDtoAdd
        {
            UserId = 10,
            RequestPersianDate = "1405/08/14",
            RequestType = RequestType.SpecificShift,
            RequestAction = RequestAction.RequestToBeOnShift,
            ShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening }
        });

        Assert.True(updateRes.IsSuccess, updateRes.Message);
        Assert.Equal(ShiftLabel.Evening, stored.ShiftLabel);
        Assert.Null(stored.TargetPattern);
        Assert.Equal(new[] { ShiftLabel.Evening }, updateRes.Data.ShiftLabels);

        // و برگشت به ترکیب صبح+شب
        var updateComboRes = await harness.Service.UpdateShiftRequestByUserAsync(stored.Id!.Value, new ShiftRequestDtoAdd
        {
            UserId = 10,
            RequestPersianDate = "1405/08/14",
            RequestType = RequestType.SpecificShift,
            RequestAction = RequestAction.RequestToBeOnShift,
            ShiftLabels = new List<ShiftLabel> { ShiftLabel.Night, ShiftLabel.Morning }
        });

        Assert.True(updateComboRes.IsSuccess, updateComboRes.Message);
        Assert.Null(stored.ShiftLabel);
        Assert.Equal(ShiftRequestPattern.MorningNight, stored.TargetPattern);
        Assert.Equal(new[] { ShiftLabel.Morning, ShiftLabel.Night }, updateComboRes.Data.ShiftLabels);

        // ترکیب نامعتبر عصر+شب باید رد شود
        var invalidRes = await harness.Service.CreateShiftRequestAsync(new ShiftRequestDtoAdd
        {
            UserId = 10,
            RequestPersianDate = "1405/08/15",
            RequestType = RequestType.SpecificShift,
            RequestAction = RequestAction.RequestToBeOnShift,
            ShiftLabels = new List<ShiftLabel> { ShiftLabel.Evening, ShiftLabel.Night }
        });
        Assert.False(invalidRes.IsSuccess);
        Assert.Contains("عصر و شب", invalidRes.Message);
    }

    [Fact]
    public async Task CreateShiftRequest_WithMorningNight_RespectsMonthlyNightQuota()
    {
        var harness = new ServiceHarness();
        harness.Departments.Items.Add(new Department { Id = 3, SupervisorId = 100 });
        var user = new User
        {
            Id = 10,
            DepartmentId = 3,
            FullName = "علی کریمی",
            SpecialtyId = 1,
            ShiftType = ShiftTypes.RotatingShift
        };
        harness.Users.Items.Add(user);
        harness.NightQuotas.Items.Add(new UserMonthlyNightQuota
        {
            Id = 1,
            UserId = 10,
            PersianYear = 1405,
            PersianMonth = 8,
            ExactNightShiftCount = 1
        });

        var existingApproved = new ShiftRequest
        {
            Id = 1,
            UserId = 10,
            User = user,
            RequestDate = DateConverter.ConvertToGregorianDate("1405/08/10"),
            RequestAction = RequestAction.RequestToBeOnShift,
            RequestType = RequestType.SpecificShift,
            TargetPattern = ShiftRequestPattern.MorningNight,
            Status = RequestStatus.Approved
        };
        harness.Requests.Items.Add(existingApproved);

        var secondMn = await harness.Service.CreateShiftRequestAsync(new ShiftRequestDtoAdd
        {
            UserId = 10,
            RequestPersianDate = "1405/08/15",
            RequestType = RequestType.SpecificShift,
            RequestAction = RequestAction.RequestToBeOnShift,
            ShiftLabels = new List<ShiftLabel> { ShiftLabel.Morning, ShiftLabel.Night }
        });

        Assert.False(secondMn.IsSuccess);
        Assert.Contains("سهمیه", secondMn.Message);
    }

    [Fact]
    public async Task ApproveComboRequest_ChecksCapacityForEverySelectedShift()
    {
        var harness = new ServiceHarness();
        harness.Departments.Items.Add(new Department { Id = 1, SupervisorId = 100 });
        var user1 = new User { Id = 10, DepartmentId = 1, SpecialtyId = 5, FullName = "کاربر اول", ShiftType = ShiftTypes.RotatingShift };
        var user2 = new User { Id = 11, DepartmentId = 1, SpecialtyId = 5, FullName = "کاربر دوم", ShiftType = ShiftTypes.RotatingShift };
        var user3 = new User { Id = 12, DepartmentId = 1, SpecialtyId = 5, FullName = "کاربر سوم", ShiftType = ShiftTypes.RotatingShift };
        harness.Users.Items.AddRange(new[] { user1, user2, user3 });

        harness.Shifts.Items.Add(new Shift
        {
            Id = 1,
            DepartmentId = 1,
            Label = ShiftLabel.Morning,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new() { SpecialtyId = 5, RequiredTottalCount = 2 }
            }
        });
        harness.Shifts.Items.Add(new Shift
        {
            Id = 2,
            DepartmentId = 1,
            Label = ShiftLabel.Evening,
            RequiredSpecialties = new List<ShiftRequiredSpecialty>
            {
                new() { SpecialtyId = 5, RequiredTottalCount = 1 }
            }
        });

        var targetDate = DateConverter.ConvertToGregorianDate("1405/08/14");
        // ظرفیت عصر (۱ نفر) از قبل توسط کاربر دوم با تک‌شیفت عصر پر شده است
        harness.Requests.Items.Add(new ShiftRequest
        {
            Id = 50,
            UserId = 11,
            User = user2,
            RequestDate = targetDate,
            RequestAction = RequestAction.RequestToBeOnShift,
            RequestType = RequestType.SpecificShift,
            ShiftLabel = ShiftLabel.Evening,
            Status = RequestStatus.Approved
        });

        var pendingCombo = new ShiftRequest
        {
            Id = 51,
            UserId = 10,
            User = user1,
            RequestDate = targetDate,
            RequestAction = RequestAction.RequestToBeOnShift,
            RequestType = RequestType.SpecificShift,
            TargetPattern = ShiftRequestPattern.MorningEvening,
            Status = RequestStatus.Pending
        };
        harness.Requests.Items.Add(pendingCombo);

        var blockedRes = await harness.Service.UpdateShiftRequestBySupervisorAsync(51, new ShiftRequestDtoUpdateBySupervisor
        {
            Status = RequestStatus.Approved
        });

        Assert.False(blockedRes.IsSuccess);
        Assert.Contains("عصر", blockedRes.Message);

        // با آزاد شدن ظرفیت عصر و تأیید ترکیب صبح+عصر برای کاربر ۱، درخواست صبح+عصر جدید کاربر ۳ هم نباید در ظرفیت عصر جا بگیرد
        harness.Requests.Items.RemoveAll(r => r.Id == 50);
        var approveRes = await harness.Service.UpdateShiftRequestBySupervisorAsync(51, new ShiftRequestDtoUpdateBySupervisor
        {
            Status = RequestStatus.Approved
        });
        Assert.True(approveRes.IsSuccess, approveRes.Message);

        var secondComboSameDay = new ShiftRequest
        {
            Id = 52,
            UserId = 12,
            User = user3,
            RequestDate = targetDate,
            RequestAction = RequestAction.RequestToBeOnShift,
            RequestType = RequestType.SpecificShift,
            TargetPattern = ShiftRequestPattern.MorningEvening,
            Status = RequestStatus.Pending
        };
        harness.Requests.Items.Add(secondComboSameDay);

        var secondRes = await harness.Service.UpdateShiftRequestBySupervisorAsync(52, new ShiftRequestDtoUpdateBySupervisor
        {
            Status = RequestStatus.Approved
        });
        Assert.False(secondRes.IsSuccess);
        Assert.Contains("عصر", secondRes.Message);
    }

    [Fact]
    public void ApprovedLeaveCapacityValidator_RecognizesComboSpecificShiftRequests()
    {
        var date = new DateTime(2026, 11, 5);
        var users = new[]
        {
            new User
            {
                Id = 1,
                FullName = "نفر اول",
                ShiftType = ShiftTypes.RotatingShift,
                ShiftSubType = ShiftSubTypes.ThreeShifts,
                AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night
            },
            new User
            {
                Id = 2,
                FullName = "نفر دوم",
                ShiftType = ShiftTypes.RotatingShift,
                ShiftSubType = ShiftSubTypes.ThreeShifts,
                AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening | UserShiftPermission.Night
            }
        };

        // دیروز نفر اول درخواست ترکیبی صبح+شب داشته -> امروز به خاطر استراحت شب نباید برای صبح در دسترس حساب شود
        var yesterdayRequests = new List<ShiftRequest>
        {
            new()
            {
                UserId = 1,
                RequestDate = date.AddDays(-1),
                RequestAction = RequestAction.RequestToBeOnShift,
                RequestType = RequestType.SpecificShift,
                TargetPattern = ShiftRequestPattern.MorningNight,
                Status = RequestStatus.Approved
            }
        };

        // نفر دوم برای امروز ترکیب صبح+عصر تاییدشده دارد -> با وجود MaxShiftsPerDay=1 باید بتواند هم صبح و هم عصر را پوشش دهد
        var todayRequests = new List<ShiftRequest>
        {
            new()
            {
                UserId = 2,
                RequestDate = date,
                RequestAction = RequestAction.RequestToBeOnShift,
                RequestType = RequestType.SpecificShift,
                TargetPattern = ShiftRequestPattern.MorningEvening,
                Status = RequestStatus.Approved
            }
        };

        var error = ApprovedLeaveCapacityValidator.ValidateDailyShiftCoverage(
            morningDemand: 1,
            eveningDemand: 1,
            nightDemand: 0,
            yesterdayNightDemand: 1,
            departmentUsers: users,
            requestDate: date,
            maxShiftsPerDay: 1,
            approvedRequestsOnDate: todayRequests,
            approvedRequestsYesterday: yesterdayRequests);

        Assert.Null(error);
    }

    [Fact]
    public void Scheduler_HonorsApprovedMorningEveningSlots_EvenWhenMaxShiftsPerDayIsOne()
    {
        var uc = new UserConstraint
        {
            UserId = 10,
            RequiredShiftSlots = new List<ShiftSlotConstraint>
            {
                new() { Date = new DateTime(2026, 12, 24), ShiftLabel = ShiftLabel.Morning, ShiftId = 1 },
                new() { Date = new DateTime(2026, 12, 24), ShiftLabel = ShiftLabel.Evening, ShiftId = 2 }
            }
        };

        Assert.True(uc.CanBypassMaxShiftsPerDay(
            new[] { ShiftLabel.Morning, ShiftLabel.Evening },
            new DateTime(2026, 12, 24)));

        var startDate = new DateTime(2026, 12, 22);
        var constraints = new OrToolsConstraints
        {
            DepartmentId = 1,
            StartDate = startDate,
            EndDate = startDate.AddDays(4),
            GlobalConstraints = new OrToolsGlobalConstraints { MaxShiftsPerDay = 1 },
            HardRules = new OrToolsHardRules
            {
                ForbidDuplicateDailyAssignments = true,
                EnforceMaxShiftsPerDay = true,
                EnforceSpecialtyCapacity = true
            },
            ShiftRequirements = new List<OrToolsShiftRequirement>
            {
                new()
                {
                    ShiftId = 1,
                    ShiftIndex = 0,
                    ShiftLabel = ShiftLabel.Morning,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1 }
                    }
                },
                new()
                {
                    ShiftId = 2,
                    ShiftIndex = 1,
                    ShiftLabel = ShiftLabel.Evening,
                    DurationMinutes = 360,
                    SpecialtyRequirements = new List<OrToolsSpecialtyRequirement>
                    {
                        new() { SpecialtyId = 1, RequiredTotalCount = 1 }
                    }
                }
            },
            UserConstraints = Enumerable.Range(1, 3).Select(id => new OrToolsUserConstraint
            {
                UserId = id,
                UserIndex = id - 1,
                UserName = $"User {id}",
                IsActive = true,
                SpecialtyId = 1,
                ShiftType = ShiftTypes.RotatingShift,
                ShiftSubType = ShiftSubTypes.TwoShifts,
                AllowedShiftPermissions = UserShiftPermission.Morning | UserShiftPermission.Evening,
                MaxConsecutiveShifts = 5,
                MaxShiftsPerWeek = 7,
                RequiredShiftSlots = id == 1
                    ? new List<(int, ShiftLabel)> { (2, ShiftLabel.Morning), (2, ShiftLabel.Evening) }
                    : new List<(int, ShiftLabel)>()
            }).ToList()
        };

        var scheduler = new OrToolsCPSatScheduler(constraints, new OrToolsParameters
        {
            MaxTimeInSeconds = 5,
            NumSearchWorkers = 1
        });

        var solution = scheduler.Optimize();

        Assert.True(
            solution.Status == OrToolsSolverStatus.Optimal || solution.Status == OrToolsSolverStatus.Feasible,
            $"Expected Optimal/Feasible, got {solution.Status}: {string.Join("; ", solution.Violations)}");

        var day2User1Shifts = solution.Assignments.Values
            .Where(a => a.UserId == 1 && a.Date.Date == startDate.AddDays(2))
            .Select(a => a.ShiftLabel)
            .OrderBy(l => (int)l)
            .ToList();

        Assert.Equal(new[] { ShiftLabel.Morning, ShiftLabel.Evening }, day2User1Shifts);
    }
}
