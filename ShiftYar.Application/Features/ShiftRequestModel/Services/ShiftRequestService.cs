using AutoMapper;
using Microsoft.Extensions.Logging;
using ShiftYar.Application.Common.Filters;
using ShiftYar.Application.Common.Models.ResponseModel;
using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.DTOs.ShiftModel;
using ShiftYar.Application.DTOs.ShiftModel.ShiftRequestModel;
using ShiftYar.Application.Features.DepartmentModel.Filters;
using ShiftYar.Application.Features.ShiftModel.Filters;
using ShiftYar.Application.Features.ShiftModel.Services;
using ShiftYar.Application.Features.ShiftRequestModel.Filters;
using ShiftYar.Application.Features.UserModel.Services;
using ShiftYar.Application.Interfaces.Persistence;
using ShiftYar.Application.Interfaces.ShiftRequestModel;
using ShiftYar.Domain.Entities.DepartmentModel;
using ShiftYar.Domain.Entities.ShiftModel;
using ShiftYar.Domain.Entities.ShiftRequestModel;
using ShiftYar.Domain.Entities.ShiftDateModel;
using ShiftYar.Domain.Entities.UserModel;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using ShiftYar.Domain.Enums.ShiftModel;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace ShiftYar.Application.Features.ShiftRequestModel.Services
{
    public class ShiftRequestService : IShiftRequestService
    {
        private readonly IEfRepository<ShiftRequest> _repository;
        private readonly IEfRepository<User> _repositoryUser;
        private readonly IEfRepository<Department> _repositorDepartment;
        private readonly IEfRepository<DepartmentSchedulingSettings> _deptSettingsRepository;
        private readonly IEfRepository<Shift> _shiftRepository;
        private readonly IEfRepository<UserMonthlyNightQuota> _monthlyNightQuotaRepository;
        private readonly IEfRepository<ShiftDate> _shiftDateRepository;
        private readonly IEfRepository<UserMonthlyDayShiftQuota>? _dayShiftQuotaRepository;
        private readonly IMapper _mapper;
        private readonly ILogger<ShiftRequestService> _logger;

        public ShiftRequestService(
            IEfRepository<ShiftRequest> repository,
            IEfRepository<User> repositoryUser,
            IEfRepository<Department> repositorDepartment,
            IEfRepository<DepartmentSchedulingSettings> deptSettingsRepository,
            IEfRepository<Shift> shiftRepository,
            IEfRepository<UserMonthlyNightQuota> monthlyNightQuotaRepository,
            IEfRepository<ShiftDate> shiftDateRepository,
            IMapper mapper,
            ILogger<ShiftRequestService> logger,
            IEfRepository<UserMonthlyDayShiftQuota>? dayShiftQuotaRepository = null)
        {
            _repository = repository;
            _repositoryUser = repositoryUser;
            _repositorDepartment = repositorDepartment;
            _deptSettingsRepository = deptSettingsRepository;
            _shiftRepository = shiftRepository;
            _monthlyNightQuotaRepository = monthlyNightQuotaRepository;
            _shiftDateRepository = shiftDateRepository;
            _mapper = mapper;
            _logger = logger;
            _dayShiftQuotaRepository = dayShiftQuotaRepository;
        }

        public async Task<ApiResponse<ShiftRequestDtoGet>> CreateShiftRequestAsync(ShiftRequestDtoAdd dto)
        {
            try
            {
                //استخراج دپارتمان کاربر، برای دسترسی به سوپروایزر دپارتمان
                var userDepatment = await _repositoryUser.GetByIdAsync(dto.UserId);
                var userDepatmentId = userDepatment?.DepartmentId;

                if(!userDepatmentId.HasValue)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("کاربر درخواست دهنده، متعلق به هیچ دپارتمانی نیست.");

                //استخراج شناسه سوپروایزر
                var department = await _repositorDepartment.GetByIdAsync(userDepatmentId.Value);
                var supervisorId = department?.SupervisorId;

                if(!supervisorId.HasValue)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("fبرای دپارتمان کاربر درخواست دهنده، سوپروایزر تعیین نشده است.");

                var entity = _mapper.Map<ShiftRequest>(dto);
                entity.SupervisorId = supervisorId;
                entity.Status = RequestStatus.Pending;

                if (ShiftRequestEnumHelpers.IsRecurringRuleType(entity.RequestType))
                {
                    var recurringError = await PrepareAndValidateRecurringRuleAsync(
                        entity, dto, userDepatment, excludeRequestId: null, checkAgainstApprovedOnly: false);
                    if (recurringError != null)
                    {
                        return ApiResponse<ShiftRequestDtoGet>.Fail(recurringError);
                    }

                    await _repository.AddAsync(entity);
                    await _repository.SaveAsync();
                    entity.User = userDepatment;
                    var recurringResult = _mapper.Map<ShiftRequestDtoGet>(entity);
                    return ApiResponse<ShiftRequestDtoGet>.Success(recurringResult, "درخواست با موفقیت ثبت شد.");
                }

                if (string.IsNullOrWhiteSpace(dto.RequestPersianDate))
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail("تاریخ مورد درخواست الزامی است.");
                }

                entity.RequestDate = DateConverter.ConvertToGregorianDate(dto.RequestPersianDate);

                var normalizeError = await NormalizeSpecificShiftSelectionAsync(entity, dto, userDepatmentId);
                if (normalizeError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(normalizeError);
                }

                var isFixed = userDepatment?.ShiftType == ShiftEnums.ShiftTypes.FixedShift;
                var typeError = ValidateOnShiftRequestType(
                    entity.RequestAction, entity.RequestType, entity.ShiftLabel, isFixed, entity.TargetPattern);
                if (typeError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(typeError);
                }

                if (isFixed && !entity.ShiftLabel.HasValue && !entity.TargetPattern.HasValue && entity.RequestAction == RequestAction.RequestToBeOnShift)
                {
                    entity.ShiftLabel = userDepatment?.ShiftSubType == ShiftEnums.ShiftSubTypes.FixedNight
                        ? ShiftEnums.ShiftLabel.Night
                        : (userDepatment?.ShiftSubType == ShiftEnums.ShiftSubTypes.FixedEvening
                            ? ShiftEnums.ShiftLabel.Evening
                            : ShiftEnums.ShiftLabel.Morning);
                }

                (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)? alternatingInfo = null;
                if (_dayShiftQuotaRepository != null && entity.RequestDate.HasValue && entity.UserId.HasValue)
                {
                    var pc = new PersianCalendar();
                    var pYear = pc.GetYear(entity.RequestDate.Value);
                    var pMonth = pc.GetMonth(entity.RequestDate.Value);
                    var (quotas, _) = await _dayShiftQuotaRepository.GetByFilterAsync(
                        new SimpleFilter<UserMonthlyDayShiftQuota>(q =>
                            q.UserId == entity.UserId.Value && q.PersianYear == pYear && q.PersianMonth == pMonth));
                    var q = quotas.FirstOrDefault();
                    if (q != null)
                    {
                        alternatingInfo = (q.IsWeeklyAlternatingActive, q.FirstWeekShiftLabel);
                    }
                }

                var eligibilityError = ValidateShiftRequestEligibility(
                    userDepatment, entity.RequestAction, entity.RequestType, entity.ShiftLabel, entity.TargetPattern, entity.RequestDate, alternatingInfo);
                if (eligibilityError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(eligibilityError);
                }

                var nightQuotaError = await ValidateNightOnRequestAgainstMonthlyQuotaAsync(entity);
                if (nightQuotaError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(nightQuotaError);
                }

                await _repository.AddAsync(entity);
                await _repository.SaveAsync();
                entity.User = userDepatment;
                var result = _mapper.Map<ShiftRequestDtoGet>(entity);
                return ApiResponse<ShiftRequestDtoGet>.Success(result, "درخواست با موفقیت ثبت شد.");
            }
            catch (Exception ex)
            {
                return ApiResponse<ShiftRequestDtoGet>.Fail($"خطا در ثبت درخواست: {ex.Message}");
            }
        }

        public async Task<ApiResponse<ShiftRequestDtoGet>> CreateShiftRequestForLeaveAsync(ShiftRequestForLeaveDtoAdd dto)
        {
            try
            {
                //استخراج دپارتمان کاربر، برای دسترسی به سوپروایزر دپارتمان
                var userDepatment = await _repositoryUser.GetByIdAsync(dto.UserId);
                var userDepatmentId = userDepatment?.DepartmentId;

                if (!userDepatmentId.HasValue)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("کاربر درخواست دهنده، متعلق به هیچ دپارتمانی نیست.");

                //استخراج شناسه سوپروایزر
                var department = await _repositorDepartment.GetByIdAsync(userDepatmentId.Value);
                var supervisorId = department?.SupervisorId;

                if (!supervisorId.HasValue)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("برای دپارتمان کاربر درخواست دهنده، سوپروایزر تعیین نشده است.");

                var startDate = DateConverter.ConvertToGregorianDate(dto.StartPersianDate);
                var endDate = DateConverter.ConvertToGregorianDate(dto.EndPersianDate);

                if (endDate < startDate)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("تاریخ پایان نمی‌تواند قبل از تاریخ شروع باشد.");

                int createdCount = 0;
                ShiftRequest? lastCreated = null;

                for (DateTime date = startDate; date <= endDate; date = date.AddDays(1))
                {
                    // جلوگیری از ثبت درخواست تکراری در همان تاریخ برای همان کاربر
                    bool exists = await _repository.ExistsAsync(x =>
                        x.UserId == dto.UserId &&
                        x.RequestDate == date &&
                        x.RequestType == RequestType.FullDay &&
                        x.RequestAction == RequestAction.RequestToBeOffShift);

                    if (exists)
                        continue;

                    var entity = new ShiftRequest
                    {
                        UserId = dto.UserId,
                        RequestDate = date,
                        RequestType = RequestType.FullDay,
                        RequestAction = RequestAction.RequestToBeOffShift,
                        Status = RequestStatus.Pending,
                        Reason = dto.Reason,
                        SupervisorId = supervisorId
                    };

                    await _repository.AddAsync(entity);
                    createdCount++;
                    lastCreated = entity;
                }

                if (createdCount > 0)
                    await _repository.SaveAsync();

                if (lastCreated != null)
                {
                    lastCreated.User = userDepatment;
                }
                var result = lastCreated != null ? _mapper.Map<ShiftRequestDtoGet>(lastCreated) : null;
                var message = createdCount > 0
                    ? $"درخواست مرخصی برای {createdCount} روز با موفقیت ثبت شد."
                    : "در این بازه زمانی درخواست جدیدی ثبت نشد.";
                return ApiResponse<ShiftRequestDtoGet>.Success(result, message);
            }
            catch (Exception ex)
            {
                return ApiResponse<ShiftRequestDtoGet>.Fail($"خطا در ثبت درخواست: {ex.Message}");
            }
        }

        public async Task<ApiResponse<ShiftRequestDtoGet>> UpdateShiftRequestByUserAsync(int id, ShiftRequestDtoAdd dto)
        {
            try
            {
                var entity = await _repository.GetByIdAsync(id, "User", "Supervisor");
                if (entity == null)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("درخواست مورد نظر یافت نشد.");
                if (entity.Status != RequestStatus.Pending)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("امکان ویرایش این درخواست وجود ندارد.");

                var targetType = dto.RequestType ?? entity.RequestType;
                if (ShiftRequestEnumHelpers.IsRecurringRuleType(targetType))
                {
                    _mapper.Map(dto, entity);
                    entity.RequestDate = null;
                    var recurringError = await PrepareAndValidateRecurringRuleAsync(
                        entity, dto, entity.User, excludeRequestId: entity.Id, checkAgainstApprovedOnly: false);
                    if (recurringError != null)
                    {
                        return ApiResponse<ShiftRequestDtoGet>.Fail(recurringError);
                    }

                    await _repository.SaveAsync();
                    var recurringResult = _mapper.Map<ShiftRequestDtoGet>(entity);
                    return ApiResponse<ShiftRequestDtoGet>.Success(recurringResult, "درخواست با موفقیت ویرایش شد.");
                }

                if (string.IsNullOrWhiteSpace(dto.RequestPersianDate))
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail("تاریخ مورد درخواست الزامی است.");
                }

                entity.RequestDate = DateConverter.ConvertToGregorianDate(dto.RequestPersianDate);
                entity.EffectiveStartDate = null;
                entity.EffectiveEndDate = null;
                entity.WeekdaysMask = null;
                entity.TargetPattern = null;
                entity.OddDayPattern = null;
                entity.EvenDayPattern = null;
                entity.IsMandatoryRule = null;

                _mapper.Map(dto, entity);

                var normalizeError = await NormalizeSpecificShiftSelectionAsync(entity, dto, entity.User?.DepartmentId);
                if (normalizeError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(normalizeError);
                }

                var isFixed = entity.User?.ShiftType == ShiftEnums.ShiftTypes.FixedShift;
                var typeError = ValidateOnShiftRequestType(
                    entity.RequestAction, entity.RequestType, entity.ShiftLabel, isFixed, entity.TargetPattern);
                if (typeError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(typeError);
                }

                if (isFixed && !entity.ShiftLabel.HasValue && !entity.TargetPattern.HasValue && entity.RequestAction == RequestAction.RequestToBeOnShift)
                {
                    entity.ShiftLabel = entity.User?.ShiftSubType == ShiftEnums.ShiftSubTypes.FixedNight
                        ? ShiftEnums.ShiftLabel.Night
                        : (entity.User?.ShiftSubType == ShiftEnums.ShiftSubTypes.FixedEvening
                            ? ShiftEnums.ShiftLabel.Evening
                            : ShiftEnums.ShiftLabel.Morning);
                }

                (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)? alternatingInfo = null;
                if (_dayShiftQuotaRepository != null && entity.RequestDate.HasValue && entity.UserId.HasValue)
                {
                    var pc = new PersianCalendar();
                    var pYear = pc.GetYear(entity.RequestDate.Value);
                    var pMonth = pc.GetMonth(entity.RequestDate.Value);
                    var (quotas, _) = await _dayShiftQuotaRepository.GetByFilterAsync(
                        new SimpleFilter<UserMonthlyDayShiftQuota>(q =>
                            q.UserId == entity.UserId.Value && q.PersianYear == pYear && q.PersianMonth == pMonth));
                    var q = quotas.FirstOrDefault();
                    if (q != null)
                    {
                        alternatingInfo = (q.IsWeeklyAlternatingActive, q.FirstWeekShiftLabel);
                    }
                }

                var eligibilityError = ValidateShiftRequestEligibility(
                    entity.User, entity.RequestAction, entity.RequestType, entity.ShiftLabel, entity.TargetPattern, entity.RequestDate, alternatingInfo);
                if (eligibilityError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(eligibilityError);
                }

                var nightQuotaError = await ValidateNightOnRequestAgainstMonthlyQuotaAsync(entity);
                if (nightQuotaError != null)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(nightQuotaError);
                }

                await _repository.SaveAsync();
                var result = _mapper.Map<ShiftRequestDtoGet>(entity);
                return ApiResponse<ShiftRequestDtoGet>.Success(result, "درخواست با موفقیت ویرایش شد.");
            }
            catch (Exception ex)
            {
                return ApiResponse<ShiftRequestDtoGet>.Fail($"خطا در ویرایش درخواست: {ex.Message}");
            }
        }

        public async Task<ApiResponse<ShiftRequestDtoGet>> UpdateShiftRequestBySupervisorAsync(int id, ShiftRequestDtoUpdateBySupervisor dto)
        {
            try
            {
                var entity = await _repository.GetByIdAsync(id,
                    "User",
                    "Supervisor",
                    "User.Specialty",
                    "User.UserResponsibilities",
                    "User.UserResponsibilities.DepartmentResponsibility");
                if (entity == null)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("درخواست مورد نظر یافت نشد.");

                if (dto.Status != RequestStatus.Approved && dto.Status != RequestStatus.Rejected)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(
                        "وضعیت ارسالی نامعتبر است. فقط تأیید (Approved) یا رد (Rejected) مجاز است.");
                }

                if (entity.Status == RequestStatus.Rejected)
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail(
                        "این درخواست قبلاً رد شده است. در صورت نیاز آن را حذف و درخواست جدید ثبت کنید.");
                }

                if (entity.Status == RequestStatus.Approved)
                {
                    // لغو تأیید اشتباه: فقط تبدیل به رد مجاز است
                    if (dto.Status != RequestStatus.Rejected)
                    {
                        return ApiResponse<ShiftRequestDtoGet>.Fail(
                            "برای درخواست تأییدشده فقط امکان رد (لغو تأیید) وجود دارد.");
                    }
                }
                else if (entity.Status == RequestStatus.Pending)
                {
                    if (dto.Status == RequestStatus.Approved)
                    {
                        var validationError = await ValidateApprovalAsync(entity);
                        if (validationError != null)
                        {
                            return ApiResponse<ShiftRequestDtoGet>.Fail(validationError);
                        }
                    }
                }
                else
                {
                    return ApiResponse<ShiftRequestDtoGet>.Fail("وضعیت فعلی درخواست قابل بررسی نیست.");
                }

                entity.Status = dto.Status;
                entity.SupervisorComment = dto.SupervisorComment;
                entity.ApprovalDate = DateTime.Now;

                await _repository.SaveAsync();
                var result = _mapper.Map<ShiftRequestDtoGet>(entity);
                return ApiResponse<ShiftRequestDtoGet>.Success(
                    result,
                    dto.Status == RequestStatus.Rejected
                        ? "درخواست با موفقیت رد شد."
                        : "درخواست با موفقیت تأیید شد.");
            }
            catch (Exception ex)
            {
                return ApiResponse<ShiftRequestDtoGet>.Fail($"خطا در بررسی درخواست: {ex.Message}");
            }
        }

        public async Task<ApiResponse<string>> DeleteShiftRequestAsync(int id)
        {
            try
            {
                var entity = await _repository.GetByIdAsync(id);
                if (entity == null)
                    return ApiResponse<string>.Fail("درخواست مورد نظر یافت نشد.");
                if (entity.Status != RequestStatus.Pending && entity.Status != RequestStatus.Rejected)
                {
                    return ApiResponse<string>.Fail(
                        "فقط درخواست‌های در انتظار بررسی یا ردشده قابل حذف هستند. برای حذف درخواست تأییدشده، ابتدا آن را رد کنید.");
                }

                _repository.Delete(entity);
                await _repository.SaveAsync();
                return ApiResponse<string>.Success("درخواست با موفقیت حذف شد.");
            }
            catch (Exception ex)
            {
                return ApiResponse<string>.Fail($"خطا در حذف درخواست: {ex.Message}");
            }
        }

        public async Task<ApiResponse<ShiftRequestDtoGet>> GetShiftRequestAsync(int id)
        {
            try
            {
                var entity = await _repository.GetByIdAsync(id, "User", "Supervisor");
                if (entity == null)
                    return ApiResponse<ShiftRequestDtoGet>.Fail("درخواست مورد نظر یافت نشد.");
                var result = _mapper.Map<ShiftRequestDtoGet>(entity);
                return ApiResponse<ShiftRequestDtoGet>.Success(result);
            }
            catch (Exception ex)
            {
                return ApiResponse<ShiftRequestDtoGet>.Fail($"خطا در دریافت درخواست: {ex.Message}");
            }
        }

        public async Task<ApiResponse<List<ShiftRequestDtoGet>>> GetUserShiftRequestsAsync(int userId)
        {
            try
            {
                ShiftRequestFilter filter = new ShiftRequestFilter { UserId = userId };
                (List<ShiftRequest> items, int _) = await _repository.GetByFilterAsync(filter, "User", "Supervisor");
                var result = items.Select(x => _mapper.Map<ShiftRequestDtoGet>(x)).ToList();
                return ApiResponse<List<ShiftRequestDtoGet>>.Success(result);
            }
            catch (Exception ex)
            {
                return ApiResponse<List<ShiftRequestDtoGet>>.Fail($"خطا در دریافت لیست درخواست‌ها: {ex.Message}");
            }
        }

        public async Task<ApiResponse<List<ShiftRequestDtoGet>>> GetAllShiftRequestsAsync()
        {
            try
            {
                ShiftRequestFilter filter = new ShiftRequestFilter();
                (List<ShiftRequest> items, int _) = await _repository.GetByFilterAsync(filter, "User", "Supervisor");
                var result = items.Select(x => _mapper.Map<ShiftRequestDtoGet>(x)).ToList();
                return ApiResponse<List<ShiftRequestDtoGet>>.Success(result);
            }
            catch (Exception ex)
            {
                return ApiResponse<List<ShiftRequestDtoGet>>.Fail($"خطا در دریافت لیست درخواست‌ها: {ex.Message}");
            }
        }

        public async Task<ApiResponse<PagedResponse<ShiftRequestDtoGet>>> GetShiftRequestsAsync(ShiftRequestFilter filter)
        {
            try
            {
                _logger.LogInformation("Getting filtered shiftRequests");

                var (items, totalCount) = await _repository.GetByFilterAsync(filter,
                    "User",
                    "Supervisor");

                var shiftRequests = items.Select(s => _mapper.Map<ShiftRequestDtoGet>(s)).ToList();

                var pagedResponse = new PagedResponse<ShiftRequestDtoGet>
                {
                    Items = shiftRequests,
                    TotalCount = totalCount,
                    PageNumber = filter.PageNumber,
                    PageSize = filter.PageSize,
                    TotalPages = (int)Math.Ceiling(totalCount / (double)filter.PageSize)
                };

                return ApiResponse<PagedResponse<ShiftRequestDtoGet>>.Success(pagedResponse, "لیست درخواست های شیفت‌ با موفقیت دریافت شد.");
            }
            catch (Exception ex)
            {
                throw new Exception("سرویس دریافت درخواست های شیفت با خطا مواجه شد : " + ex.Message);
            }
        }


        private static string? ValidateShiftRequestUserEligibility(
            User? user,
            RequestAction? action,
            RequestType? type,
            ShiftEnums.ShiftLabel? shiftLabel,
            DateTime? requestDate = null,
            (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)? alternatingInfo = null) =>
            ValidateShiftRequestEligibility(user, action, type, shiftLabel, targetPattern: null, requestDate, alternatingInfo);

        private static string? ValidateShiftRequestEligibility(
            User? user,
            RequestAction? action,
            RequestType? type,
            ShiftEnums.ShiftLabel? shiftLabel,
            ShiftRequestPattern? targetPattern = null,
            DateTime? requestDate = null,
            (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)? alternatingInfo = null)
        {
            if (user == null || action != RequestAction.RequestToBeOnShift)
            {
                return null;
            }

            var isFixed = user.ShiftType == ShiftEnums.ShiftTypes.FixedShift;
            return ValidateOnShiftRequestType(action, type, shiftLabel, isFixed, targetPattern);
        }

        private static string? ValidateOnShiftRequestType(
            RequestAction? action,
            RequestType? type,
            ShiftEnums.ShiftLabel? shiftLabel,
            bool isFixedShiftUser = false,
            ShiftRequestPattern? targetPattern = null)
        {
            if (action != RequestAction.RequestToBeOnShift)
            {
                return null;
            }

            // برای پرسنل فیکس، حضور کل‌روز معادل شیفت فیکس آنها است و مجاز است
            if (type == RequestType.FullDay)
            {
                if (isFixedShiftUser)
                {
                    return null;
                }

                return
                    "درخواست حضور کل‌روز مجاز نیست. ترکیب‌های مجاز در یک روز: صبح+عصر یا صبح+شب؛ " +
                    "برای حضور باید نوع درخواست «شیفت مشخص» باشد و یکی از شیفت‌های صبح، عصر یا شب یا ترکیب‌های مجاز انتخاب شود.";
            }

            if (type == RequestType.SpecificShift)
            {
                if (targetPattern.HasValue &&
                    ShiftRequestEnumHelpers.GetPatternLabels(targetPattern.Value).Count == 0)
                {
                    return "الگوی شیفت انتخاب‌شده برای درخواست «شیفت مشخص» نامعتبر است.";
                }

                if (!shiftLabel.HasValue && !targetPattern.HasValue && !isFixedShiftUser)
                {
                    return "برای درخواست حضور در شیفت مشخص، انتخاب حداقل یک شیفت (صبح/عصر/شب یا ترکیب‌های صبح+عصر / صبح+شب) الزامی است.";
                }
            }

            return null;
        }

        private async Task<string?> NormalizeSpecificShiftSelectionAsync(
            ShiftRequest entity,
            ShiftRequestDtoAdd dto,
            int? departmentId)
        {
            if (entity.RequestType == RequestType.FullDay)
            {
                entity.ShiftLabel = null;
                entity.TargetPattern = null;
                return null;
            }

            if (entity.RequestType != RequestType.SpecificShift)
            {
                return null;
            }

            IReadOnlyList<Shift>? departmentShifts = null;
            async Task<IReadOnlyList<Shift>> GetDepartmentShiftsAsync()
            {
                if (departmentShifts != null)
                {
                    return departmentShifts;
                }

                if (!departmentId.HasValue)
                {
                    departmentShifts = Array.Empty<Shift>();
                    return departmentShifts;
                }

                var (shifts, _) = await _shiftRepository.GetByFilterAsync(
                    new ShiftFilter
                    {
                        DepartmentId = departmentId.Value,
                        PageNumber = 1,
                        PageSize = 100
                    });
                departmentShifts = shifts.ToList();
                return departmentShifts;
            }

            async Task<(bool Success, ShiftEnums.ShiftLabel Label, string? Error)> ResolveLabelAsync(ShiftEnums.ShiftLabel candidate)
            {
                var raw = (int)candidate;
                if (Enum.IsDefined(typeof(ShiftEnums.ShiftLabel), raw))
                {
                    return (true, candidate, null);
                }

                var shifts = await GetDepartmentShiftsAsync();
                var (resolved, _) = ShiftLabelResolver.Resolve(raw, shifts);
                if (!Enum.IsDefined(typeof(ShiftEnums.ShiftLabel), (int)resolved))
                {
                    return (false, default, $"مقدار ShiftLabel نامعتبر است ({raw}). باید Morning=0، Evening=1 یا Night=2 باشد.");
                }

                _logger.LogWarning(
                    "ShiftRequest: remapping ShiftLabel raw={Raw} → {Label} (interpreted as ShiftId) for UserId={UserId}",
                    raw, resolved, entity.UserId ?? dto.UserId);
                return (true, resolved, null);
            }

            if (dto.ShiftLabels != null && dto.ShiftLabels.Count > 0)
            {
                var normalizedLabels = new List<ShiftEnums.ShiftLabel>(dto.ShiftLabels.Count);
                foreach (var rawLabel in dto.ShiftLabels)
                {
                    var (ok, resolved, error) = await ResolveLabelAsync(rawLabel);
                    if (!ok)
                    {
                        return error;
                    }
                    normalizedLabels.Add(resolved);
                }

                if (!ShiftRequestEnumHelpers.TryResolvePatternFromLabels(
                        normalizedLabels, out var singleLabel, out var targetPattern, out var comboError))
                {
                    return comboError;
                }

                entity.ShiftLabel = singleLabel;
                entity.TargetPattern = targetPattern;
                return null;
            }

            if (dto.TargetPattern.HasValue)
            {
                if (!Enum.IsDefined(typeof(ShiftRequestPattern), dto.TargetPattern.Value))
                {
                    return "الگوی شیفت انتخاب‌شده (TargetPattern) نامعتبر است.";
                }

                var patternLabels = ShiftRequestEnumHelpers.GetPatternLabels(dto.TargetPattern.Value);
                if (patternLabels.Count == 1)
                {
                    entity.ShiftLabel = patternLabels[0];
                    entity.TargetPattern = null;
                }
                else
                {
                    entity.ShiftLabel = null;
                    entity.TargetPattern = dto.TargetPattern.Value;
                }
                return null;
            }

            if (entity.ShiftLabel.HasValue)
            {
                var (ok, resolved, error) = await ResolveLabelAsync(entity.ShiftLabel.Value);
                if (!ok)
                {
                    return error;
                }
                entity.ShiftLabel = resolved;
            }

            entity.TargetPattern = null;
            return null;
        }

        private async Task<string?> ValidateApprovalAsync(ShiftRequest entity)
        {
            if (ShiftRequestEnumHelpers.IsRecurringRuleType(entity.RequestType))
            {
                return await ValidateRecurringRuleEntityAsync(
                    entity, entity.User, excludeRequestId: entity.Id, checkAgainstApprovedOnly: true);
            }

            var isFixed = entity.User?.ShiftType == ShiftEnums.ShiftTypes.FixedShift;
            var typeError = ValidateOnShiftRequestType(
                entity.RequestAction, entity.RequestType, entity.ShiftLabel, isFixed, entity.TargetPattern);
            if (typeError != null)
            {
                return typeError;
            }

            (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)? alternatingInfo = null;
            if (_dayShiftQuotaRepository != null && entity.RequestDate.HasValue && entity.UserId.HasValue)
            {
                var pc = new PersianCalendar();
                var pYear = pc.GetYear(entity.RequestDate.Value);
                var pMonth = pc.GetMonth(entity.RequestDate.Value);
                var (quotas, _) = await _dayShiftQuotaRepository.GetByFilterAsync(
                    new SimpleFilter<UserMonthlyDayShiftQuota>(q =>
                        q.UserId == entity.UserId.Value && q.PersianYear == pYear && q.PersianMonth == pMonth));
                var q = quotas.FirstOrDefault();
                if (q != null)
                {
                    alternatingInfo = (q.IsWeeklyAlternatingActive, q.FirstWeekShiftLabel);
                }
            }

            var eligibilityError = ValidateShiftRequestEligibility(
                entity.User, entity.RequestAction, entity.RequestType, entity.ShiftLabel, entity.TargetPattern, entity.RequestDate, alternatingInfo);
            if (eligibilityError != null)
            {
                return eligibilityError;
            }

            var capacityError = await ValidateOnShiftCapacityAsync(entity);
            if (capacityError != null)
            {
                return capacityError;
            }

            var nightQuotaError = await ValidateNightOnRequestAgainstMonthlyQuotaAsync(entity);
            if (nightQuotaError != null)
            {
                return nightQuotaError;
            }


            var leaveCapacityError = await ValidateDailyLeaveCapacityAsync(entity);
            if (leaveCapacityError != null)
            {
                return leaveCapacityError;
            }

            var effectiveLabels = ShiftRequestEnumHelpers.GetEffectiveShiftLabels(
                entity.RequestType, entity.ShiftLabel, entity.TargetPattern);

            if (entity.RequestAction != RequestAction.RequestToBeOnShift ||
                entity.RequestType != RequestType.SpecificShift ||
                effectiveLabels.Count == 0 ||
                entity.User == null)
            {
                return null;
            }

            if (ShiftManagerRules.NormalizeLevel(entity.User.ShiftManagerLevel).HasValue
                || entity.User.CanBeShiftManager == true)
            {
                return null;
            }

            if (!entity.User.DepartmentId.HasValue)
            {
                return null;
            }

            var (shifts, _) = await _shiftRepository.GetByFilterAsync(
                new ShiftFilter
                {
                    DepartmentId = entity.User.DepartmentId.Value,
                    PageNumber = 1,
                    PageSize = 100
                },
                "RequiredSpecialties");

            var matchingShifts = shifts
                .Where(s => s.Label.HasValue && effectiveLabels.Contains(s.Label.Value))
                .ToList();
            var anyShiftRequiresManager = matchingShifts.Any(s =>
                s.ManagerRequiredCount > 0 ||
                (s.HolidayManagerRequiredCount ?? 0) > 0 ||
                (s.NonFridayHolidayManagerRequiredCount ?? 0) > 0);

            if (!anyShiftRequiresManager || !entity.User.SpecialtyId.HasValue)
            {
                return null;
            }

            foreach (var shift in matchingShifts)
            {
                var specialtyRequirement = shift.RequiredSpecialties?
                    .FirstOrDefault(rs => rs.SpecialtyId == entity.User.SpecialtyId);

                if (specialtyRequirement != null && (specialtyRequirement.RequiredTottalCount ?? 0) == 1)
                {
                    return "این شیفت تک‌نفره است و طبق تعریف شیفت باید توسط فردی با صلاحیت مدیریت شیفت پوشش داده شود. لطفاً درخواست را رد کنید یا ابتدا صلاحیت «مدیر شیفت» را برای این کاربر فعال کنید.";
                }
            }

            return null;
        }

        /// <summary>
        /// سوپروایزر نباید درخواست حضور (ON) بیش از ظرفیت شیفت/تخصص در همان روز تأیید کند.
        /// در حالت‌های مسئولیت‌محور (اتاق عمل و ...) ظرفیت کل شیفت و انطباق نقش‌های پرسنل بررسی می‌شود.
        /// </summary>
        private async Task<string?> ValidateOnShiftCapacityAsync(ShiftRequest entity)
        {
            var effectiveLabels = ShiftRequestEnumHelpers.GetEffectiveShiftLabels(
                entity.RequestType, entity.ShiftLabel, entity.TargetPattern);

            if (entity.RequestAction != RequestAction.RequestToBeOnShift ||
                entity.RequestType != RequestType.SpecificShift ||
                effectiveLabels.Count == 0 ||
                !entity.RequestDate.HasValue ||
                entity.User == null ||
                !entity.User.DepartmentId.HasValue)
            {
                return null;
            }

            var departmentId = entity.User.DepartmentId.Value;
            var requestDate = entity.RequestDate.Value.Date;
            var isHoliday = await IsHolidayDateAsync(requestDate);

            // استخراج تنظیمات چیدمان دپارتمان جهت تعیین حالت (سطح‌بندی vs مسئولیت‌محور)
            var (deptSettingsList, _) = await _deptSettingsRepository.GetByFilterAsync(
                new SimpleFilter<DepartmentSchedulingSettings>(s => s.DepartmentId == departmentId));
            var staffingMode = deptSettingsList.FirstOrDefault()?.StaffingMode;

            var (shifts, _) = await _shiftRepository.GetByFilterAsync(
                new ShiftFilter
                {
                    DepartmentId = departmentId,
                    PageNumber = 1,
                    PageSize = 100
                },
                "RequiredSpecialties",
                "RequiredSpecialties.DepartmentResponsibility",
                "RequiredResponsibilities",
                "RequiredResponsibilities.DepartmentResponsibility");

            var deptRecord = await _repositorDepartment.GetByIdAsync(departmentId, "Responsibilities");
            var departmentResponsibilities = deptRecord?.Responsibilities?.ToList() ?? new List<DepartmentResponsibility>();

            // در صورتی که دپارتمان مسئولیت‌محور (اتاق عمل و ...) باشد
            if (ApprovedResponsibilityCapacityValidator.IsResponsibilityBased(staffingMode, shifts, departmentResponsibilities))
            {
                var (departmentUsers, _) = await _repositoryUser.GetByFilterAsync(
                    new SimpleFilter<User>(u =>
                        u.DepartmentId == departmentId &&
                        (u.IsActive == null || u.IsActive == true)),
                    "UserResponsibilities", "UserResponsibilities.DepartmentResponsibility");

                var departmentUserIds = departmentUsers
                    .Where(u => u.Id.HasValue)
                    .Select(u => u.Id!.Value)
                    .ToHashSet();

                if (departmentUserIds.Count == 0)
                {
                    return null;
                }

                var (approvedRequests, _) = await _repository.GetByFilterAsync(
                    new SimpleFilter<ShiftRequest>(r =>
                        r.Id != entity.Id &&
                        r.Status == RequestStatus.Approved &&
                        r.RequestAction == RequestAction.RequestToBeOnShift &&
                        r.RequestType == RequestType.SpecificShift &&
                        (r.ShiftLabel != null || r.TargetPattern != null) &&
                        r.RequestDate != null &&
                        r.RequestDate.Value.Date == requestDate &&
                        r.UserId != null &&
                        departmentUserIds.Contains(r.UserId.Value)),
                    "User", "User.UserResponsibilities", "User.UserResponsibilities.DepartmentResponsibility");

                var requestingUser = entity.User;
                if (requestingUser.UserResponsibilities == null && requestingUser.Id.HasValue)
                {
                    requestingUser = departmentUsers.FirstOrDefault(u => u.Id == requestingUser.Id.Value) ?? requestingUser;
                }

                foreach (var shiftLabel in effectiveLabels)
                {
                    var approvedForLabel = approvedRequests
                        .Where(r => ShiftRequestEnumHelpers.HasEffectiveShiftLabel(
                            r.RequestType, r.ShiftLabel, r.TargetPattern, shiftLabel))
                        .ToList();

                    var capacityError = ApprovedResponsibilityCapacityValidator.ValidateOnShiftCapacity(
                        shifts,
                        shiftLabel,
                        requestDate,
                        isHoliday,
                        requestingUser,
                        departmentResponsibilities,
                        approvedForLabel,
                        departmentUsers);
                    if (capacityError != null)
                    {
                        return capacityError;
                    }
                }

                return null;
            }

            // حالت سطح‌بندی (LevelBased) یا ساده (Simple)
            if (!entity.User.SpecialtyId.HasValue)
            {
                return null;
            }

            var specialtyId = entity.User.SpecialtyId.Value;
            var dayType = ShiftEnums.ResolveDayStaffingType(requestDate, isHoliday);

            var (deptUsersForSpecialty, _) = await _repositoryUser.GetByFilterAsync(
                new SimpleFilter<User>(u =>
                    u.DepartmentId == departmentId &&
                    u.SpecialtyId == specialtyId));
            var specialtyUserIds = deptUsersForSpecialty
                .Where(u => u.Id.HasValue)
                .Select(u => u.Id!.Value)
                .ToHashSet();
            if (specialtyUserIds.Count == 0)
            {
                return null;
            }

            var (approvedSpecialtyRequests, _) = await _repository.GetByFilterAsync(
                new SimpleFilter<ShiftRequest>(r =>
                    r.Id != entity.Id &&
                    r.Status == RequestStatus.Approved &&
                    r.RequestAction == RequestAction.RequestToBeOnShift &&
                    r.RequestType == RequestType.SpecificShift &&
                    (r.ShiftLabel != null || r.TargetPattern != null) &&
                    r.RequestDate != null &&
                    r.RequestDate.Value.Date == requestDate &&
                    r.UserId != null &&
                    specialtyUserIds.Contains(r.UserId.Value)),
                "User");

            foreach (var shiftLabel in effectiveLabels)
            {
                var capacity = ApprovedOnShiftCapacityValidator.ResolveCapacityForSpecialty(
                    shifts, shiftLabel, specialtyId, dayType);
                if (capacity <= 0)
                {
                    continue;
                }

                var approvedForLabel = approvedSpecialtyRequests
                    .Where(r => ShiftRequestEnumHelpers.HasEffectiveShiftLabel(
                        r.RequestType, r.ShiftLabel, r.TargetPattern, shiftLabel))
                    .ToList();

                var approvedNames = approvedForLabel
                    .Select(r => FormatUserDisplayName(r.User))
                    .ToList();

                var capacityError = ApprovedOnShiftCapacityValidator.BuildExceededCapacityMessage(
                    approvedForLabel.Count,
                    capacity,
                    shiftLabel,
                    requestDate,
                    approvedNames);
                if (capacityError != null)
                {
                    return capacityError;
                }
            }

            return null;
        }

        /// <summary>
        /// سوپروایزر نباید درخواست مرخصی بیش از سقف مجاز روزانه را تأیید کند.
        /// سقف مجاز = کل پرسنل فعال - (مجموع شیفت‌های امروز + شیفت شب روز قبل)
        /// در حالت‌های مسئولیت‌محور، علاوه بر سقف کل دپارتمان، سقف مجاز تک‌تک نقش‌های تخصصی کاربر نیز بررسی می‌شود تا کسر نیرو رخ ندهد.
        /// </summary>
        private async Task<string?> ValidateDailyLeaveCapacityAsync(ShiftRequest entity)
        {
            if (!entity.RequestDate.HasValue ||
                entity.User == null ||
                !entity.User.DepartmentId.HasValue)
            {
                return null;
            }

            var departmentId = entity.User.DepartmentId.Value;
            var requestDate = entity.RequestDate.Value.Date;
            var prevDate = requestDate.AddDays(-1);

            var isHolidayToday = await IsHolidayDateAsync(requestDate);
            var isHolidayYesterday = await IsHolidayDateAsync(prevDate);

            // استخراج تنظیمات چیدمان دپارتمان جهت تعیین حالت (سطح‌بندی vs مسئولیت‌محور) و سقف شیفت در روز
            var (deptSettingsList, _) = await _deptSettingsRepository.GetByFilterAsync(
                new SimpleFilter<DepartmentSchedulingSettings>(s => s.DepartmentId == departmentId));
            var deptSettings = deptSettingsList.FirstOrDefault();
            var staffingMode = deptSettings?.StaffingMode;
            var maxShiftsPerDay = deptSettings?.MaxShiftsPerDay ?? 1;

            var (shifts, _) = await _shiftRepository.GetByFilterAsync(
                new ShiftFilter
                {
                    DepartmentId = departmentId,
                    PageNumber = 1,
                    PageSize = 100
                },
                "RequiredSpecialties",
                "RequiredSpecialties.DepartmentResponsibility",
                "RequiredResponsibilities",
                "RequiredResponsibilities.DepartmentResponsibility");

            var deptRecord = await _repositorDepartment.GetByIdAsync(departmentId, "Responsibilities");
            var departmentResponsibilities = deptRecord?.Responsibilities?.ToList() ?? new List<DepartmentResponsibility>();

            // استخراج درخواست‌های شیفت شب تأییدشده روز قبل جهت احتساب استراحت اجباری
            var (yesterdayNightRequests, _) = await _repository.GetByFilterAsync(
                new SimpleFilter<ShiftRequest>(r =>
                    r.Status == RequestStatus.Approved &&
                    r.RequestAction == RequestAction.RequestToBeOnShift &&
                    (r.ShiftLabel == ShiftEnums.ShiftLabel.Night ||
                     r.TargetPattern == ShiftRequestPattern.MorningNight ||
                     r.TargetPattern == ShiftRequestPattern.Night) &&
                    r.RequestDate != null &&
                    r.RequestDate.Value.Date == prevDate));

            Dictionary<int, (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)>? weeklyAlternatingLookup = null;
            if (_dayShiftQuotaRepository != null)
            {
                var pc = new PersianCalendar();
                var pYear = pc.GetYear(requestDate);
                var pMonth = pc.GetMonth(requestDate);
                var (quotas, _) = await _dayShiftQuotaRepository.GetByFilterAsync(
                    new SimpleFilter<UserMonthlyDayShiftQuota>(q =>
                        q.PersianYear == pYear && q.PersianMonth == pMonth));
                weeklyAlternatingLookup = quotas.ToDictionary(
                    q => q.UserId,
                    q => (q.IsWeeklyAlternatingActive, q.FirstWeekShiftLabel));
            }

            // در صورتی که دپارتمان مسئولیت‌محور (اتاق عمل و ...) باشد
            if (ApprovedResponsibilityCapacityValidator.IsResponsibilityBased(staffingMode, shifts, departmentResponsibilities))
            {
                var (departmentUsers, _) = await _repositoryUser.GetByFilterAsync(
                    new SimpleFilter<User>(u =>
                        u.DepartmentId == departmentId &&
                        (u.IsActive == null || u.IsActive == true)),
                    "UserResponsibilities", "UserResponsibilities.DepartmentResponsibility");

                var departmentUserIds = departmentUsers
                    .Where(u => u.Id.HasValue)
                    .Select(u => u.Id!.Value)
                    .ToHashSet();

                if (departmentUserIds.Count == 0)
                {
                    return null;
                }

                var (approvedRequests, _) = await _repository.GetByFilterAsync(
                    new SimpleFilter<ShiftRequest>(r =>
                        r.Id != entity.Id &&
                        r.Status == RequestStatus.Approved &&
                        r.RequestDate != null &&
                        r.RequestDate.Value.Date == requestDate &&
                        r.UserId != null &&
                        departmentUserIds.Contains(r.UserId.Value)),
                    "User", "User.UserResponsibilities", "User.UserResponsibilities.DepartmentResponsibility");

                var requestingUser = entity.User;
                if (requestingUser.UserResponsibilities == null && requestingUser.Id.HasValue)
                {
                    requestingUser = departmentUsers.FirstOrDefault(u => u.Id == requestingUser.Id.Value) ?? requestingUser;
                }

                var deptYesterdayNight = yesterdayNightRequests
                    .Where(r => r.UserId.HasValue && departmentUserIds.Contains(r.UserId.Value))
                    .ToList();

                return ApprovedResponsibilityCapacityValidator.ValidateDailyLeaveCapacity(
                    shifts,
                    requestDate,
                    isHolidayToday,
                    isHolidayYesterday,
                    requestingUser,
                    departmentResponsibilities,
                    approvedRequests,
                    departmentUsers,
                    maxShiftsPerDay,
                    deptYesterdayNight,
                    entity,
                    weeklyAlternatingLookup);
            }

            // حالت سطح‌بندی (LevelBased) یا ساده (Simple)
            if (!entity.User.SpecialtyId.HasValue)
            {
                return null;
            }

            var specialtyId = entity.User.SpecialtyId.Value;

            var (deptUsersForSpecialty, _) = await _repositoryUser.GetByFilterAsync(
                new SimpleFilter<User>(u =>
                    u.DepartmentId == departmentId &&
                    u.SpecialtyId == specialtyId &&
                    (u.IsActive == null || u.IsActive == true)));

            var specialtyUserIds = deptUsersForSpecialty
                .Where(u => u.Id.HasValue)
                .Select(u => u.Id!.Value)
                .ToHashSet();

            if (specialtyUserIds.Count == 0)
            {
                return null;
            }

            var todayDayType = ShiftEnums.ResolveDayStaffingType(requestDate, isHolidayToday);
            var yesterdayDayType = ShiftEnums.ResolveDayStaffingType(requestDate.AddDays(-1), isHolidayYesterday);

            var todayShiftDemand = ApprovedLeaveCapacityValidator.CalculateDailyShiftDemandForSpecialty(
                shifts, specialtyId, todayDayType);
            var yesterdayNightDemand = ApprovedLeaveCapacityValidator.CalculateNightShiftDemandForSpecialty(
                shifts, specialtyId, yesterdayDayType);

            var (specM, specE, specN, _) = ApprovedLeaveCapacityValidator.CalculateShiftDemandsByLabelForSpecialty(
                shifts, specialtyId, todayDayType);

            var (approvedSpecialtyRequests, _) = await _repository.GetByFilterAsync(
                new SimpleFilter<ShiftRequest>(r =>
                    r.Id != entity.Id &&
                    r.Status == RequestStatus.Approved &&
                    r.RequestDate != null &&
                    r.RequestDate.Value.Date == requestDate &&
                    r.UserId != null &&
                    specialtyUserIds.Contains(r.UserId.Value)),
                "User");

            var specYesterdayNight = yesterdayNightRequests
                .Where(r => r.UserId.HasValue && specialtyUserIds.Contains(r.UserId.Value))
                .ToList();

            var maxLongShifts = ApprovedLeaveCapacityValidator.CalculateMaxLongShifts(
                specM, specE, specN, deptUsersForSpecialty, maxShiftsPerDay,
                approvedSpecialtyRequests, specYesterdayNight, entity);

            var totalActivePersonnel = deptUsersForSpecialty.Count;
            var maxCapacity = ApprovedLeaveCapacityValidator.CalculateMaxDailyLeaveCapacity(
                totalActivePersonnel, todayShiftDemand, yesterdayNightDemand, maxLongShifts);

            var approvedFullDayUserIds = approvedSpecialtyRequests
                .Where(r => r.RequestAction == RequestAction.RequestToBeOffShift &&
                            r.RequestType == RequestType.FullDay &&
                            r.UserId.HasValue)
                .Select(r => r.UserId!.Value)
                .Distinct()
                .ToHashSet();

            var approvedNames = approvedSpecialtyRequests
                .Where(r => r.UserId.HasValue && approvedFullDayUserIds.Contains(r.UserId.Value))
                .GroupBy(r => r.UserId)
                .Select(g => FormatUserDisplayName(g.First().User))
                .ToList();

            var specialtyName = entity.User.Specialty?.SpecialtyName;

            var isFullDayPending = entity.RequestAction == RequestAction.RequestToBeOffShift &&
                                   entity.RequestType == RequestType.FullDay;

            if (isFullDayPending)
            {
                var exceededMessage = ApprovedLeaveCapacityValidator.BuildExceededCapacityMessage(
                    approvedFullDayUserIds.Count,
                    maxCapacity,
                    totalActivePersonnel,
                    todayShiftDemand,
                    yesterdayNightDemand,
                    requestDate,
                    specialtyName,
                    approvedNames,
                    maxLongShifts);

                if (exceededMessage != null)
                {
                    return exceededMessage;
                }
            }

            // اعتبارسنجی جامع پوشش شیفت‌های روز
            var shiftCoverageError = ApprovedLeaveCapacityValidator.ValidateDailyShiftCoverage(
                specM, specE, specN, yesterdayNightDemand,
                deptUsersForSpecialty, requestDate, maxShiftsPerDay,
                approvedSpecialtyRequests, specYesterdayNight, entity,
                weeklyAlternatingLookup);
            if (shiftCoverageError != null)
            {
                return shiftCoverageError;
            }

            // بررسی توان پوشش فیزیکی نیروهای باقیمانده تخصص با احتساب شیفت لانگ
            var leavesOnDate = new HashSet<int>(approvedFullDayUserIds);
            if (isFullDayPending && entity.UserId.HasValue)
            {
                leavesOnDate.Add(entity.UserId.Value);
            }

            var availableUsers = deptUsersForSpecialty
                .Where(u => u.Id.HasValue && !leavesOnDate.Contains(u.Id.Value))
                .ToList();
            var availableLongShifts = ApprovedLeaveCapacityValidator.CalculateMaxLongShifts(
                specM, specE, specN, availableUsers, maxShiftsPerDay,
                approvedSpecialtyRequests, specYesterdayNight, entity);

            return ApprovedLeaveCapacityValidator.ValidateAvailablePersonnelCoverage(
                availableUsers.Count,
                availableLongShifts,
                todayShiftDemand,
                requestDate,
                specialtyName,
                maxShiftsPerDay,
                yesterdayNightDemand);
        }

        private async Task<bool> IsHolidayDateAsync(DateTime requestDate)
        {
            var (shiftDates, _) = await _shiftDateRepository.GetByFilterAsync(
                new SimpleFilter<ShiftDate>(d => d.Date != null && d.Date.Value.Date == requestDate.Date));
            return shiftDates.Any(d => d.IsHoliday == true);
        }

        private static string FormatUserDisplayName(User? user)
        {
            if (user == null)
            {
                return "کاربر نامشخص";
            }

            if (!string.IsNullOrWhiteSpace(user.FullName))
            {
                return user.FullName.Trim();
            }

            return user.Id.HasValue ? $"کاربر {user.Id.Value}" : "کاربر نامشخص";
        }

        /// <summary>
        /// درخواست حضور در شیفت شب باید داخل سهمیه ماهانه کاربر بماند.
        /// </summary>
        private async Task<string?> ValidateNightOnRequestAgainstMonthlyQuotaAsync(ShiftRequest entity)
        {
            if (!NightQuotaRequestLinker.IsNightOnRequest(entity) ||
                !entity.UserId.HasValue ||
                !entity.RequestDate.HasValue)
            {
                return null;
            }

            var (year, month) = NightQuotaRequestLinker.GetPersianYearMonth(entity.RequestDate.Value);
            var (monthStart, monthEnd, _) = PersianMonthNightCalendar.GetMonthBounds(year, month);

            var (quotas, _) = await _monthlyNightQuotaRepository.GetByFilterAsync(
                new SimpleFilter<UserMonthlyNightQuota>(q =>
                    q.UserId == entity.UserId.Value &&
                    q.PersianYear == year &&
                    q.PersianMonth == month));
            var quota = quotas.FirstOrDefault();

            var (approvedRequests, _) = await _repository.GetByFilterAsync(
                new SimpleFilter<ShiftRequest>(r =>
                    r.UserId == entity.UserId.Value &&
                    r.Status == RequestStatus.Approved &&
                    r.RequestAction == RequestAction.RequestToBeOnShift &&
                    r.RequestType == RequestType.SpecificShift &&
                    (r.ShiftLabel == ShiftEnums.ShiftLabel.Night ||
                     r.TargetPattern == ShiftRequestPattern.MorningNight ||
                     r.TargetPattern == ShiftRequestPattern.Night) &&
                    r.RequestDate != null &&
                    r.RequestDate >= monthStart &&
                    r.RequestDate <= monthEnd));

            // هنگام تأیید، خود این درخواست هنوز Approved نیست؛ هنگام ویرایش Pending هم شمرده نمی‌شود
            var approvedNightCount = NightQuotaRequestLinker.CountApprovedNightOnRequestsInMonth(
                approvedRequests, entity.UserId.Value, year, month, excludeRequestId: entity.Id);

            var nightError = NightQuotaRequestLinker.ValidateNightOnAgainstQuota(
                approvedNightCount, quota?.ExactNightShiftCount, year, month);
            if (nightError != null)
            {
                return nightError;
            }

            var (shiftDates, _) = await _shiftDateRepository.GetByFilterAsync(
                new SimpleFilter<ShiftDate>(d =>
                    d.Date != null &&
                    d.Date >= monthStart &&
                    d.Date <= monthEnd.AddDays(1)));
            var holidays = shiftDates
                .Where(d => d.IsHoliday == true && d.Date.HasValue)
                .Select(d => d.Date!.Value.Date)
                .ToHashSet();

            var departmentId = entity.User?.DepartmentId;
            if (!departmentId.HasValue)
            {
                var requestUser = await _repositoryUser.GetByIdAsync(entity.UserId.Value);
                departmentId = requestUser?.DepartmentId;
            }

            var includeNightBeforeNonFridayHoliday = true;
            if (departmentId.HasValue && departmentId.Value > 0)
            {
                var (deptSettings, _) = await _deptSettingsRepository.GetByFilterAsync(
                    new DepartmentSchedulingSettingsFilter
                    {
                        DepartmentId = departmentId.Value,
                        PageNumber = 1,
                        PageSize = 1
                    },
                    includes: Array.Empty<string>());
                includeNightBeforeNonFridayHoliday =
                    deptSettings.FirstOrDefault()?.IncludeNightBeforeNonFridayHoliday ?? true;
            }

            bool IsHolidayNight(DateTime date) =>
                HolidayWeekendNightRules.IsHolidayWeekendNight(
                    date,
                    holidays,
                    includeNightBeforeNonFridayHoliday);

            var isHolidayNight = IsHolidayNight(entity.RequestDate.Value.Date);
            if (!isHolidayNight)
            {
                var approvedNonHolidayCount = NightQuotaRequestLinker.CountApprovedNonHolidayNightOnRequestsInMonth(
                    approvedRequests,
                    entity.UserId.Value,
                    year,
                    month,
                    IsHolidayNight,
                    excludeRequestId: entity.Id);

                return NightQuotaRequestLinker.ValidateNonHolidayOnLeavesRoomForHoliday(
                    approvedNonHolidayCount,
                    quota?.ExactNightShiftCount,
                    quota?.ExactHolidayWeekendNightShiftCount,
                    year,
                    month);
            }

            // شب تعطیل/آخرهفته: ExactHoliday فقط حداقل شیفت‌بندی است، نه سقف تأیید درخواست
            return null;
        }

        private async Task<string?> PrepareAndValidateRecurringRuleAsync(
            ShiftRequest entity,
            ShiftRequestDtoAdd dto,
            User? user,
            int? excludeRequestId,
            bool checkAgainstApprovedOnly)
        {
            entity.RequestDate = null;
            entity.ShiftLabel = null;

            if (entity.RequestType == RequestType.NightAllowedWeekdays)
            {
                entity.RequestAction ??= RequestAction.RequestToBeOnShift;
            }
            else
            {
                entity.RequestAction ??= RequestAction.RequestToBeOnShift;
            }

            // تعیین بازه اثر: از ماه/سال شمسی یا تاریخ شروع/پایان شمسی
            if (dto.PersianYear.HasValue && dto.PersianMonth.HasValue)
            {
                if (dto.PersianMonth.Value < 1 || dto.PersianMonth.Value > 12)
                {
                    return "ماه شمسی باید بین ۱ تا ۱۲ باشد.";
                }

                var (monthStart, monthEnd, _) = PersianMonthDayCalendar.GetMonthBounds(
                    dto.PersianYear.Value, dto.PersianMonth.Value);
                entity.EffectiveStartDate = DateTime.SpecifyKind(monthStart, DateTimeKind.Unspecified);
                entity.EffectiveEndDate = DateTime.SpecifyKind(monthEnd, DateTimeKind.Unspecified);
            }
            else if (!string.IsNullOrWhiteSpace(dto.StartPersianDate) || !string.IsNullOrWhiteSpace(dto.EndPersianDate))
            {
                if (string.IsNullOrWhiteSpace(dto.StartPersianDate) || string.IsNullOrWhiteSpace(dto.EndPersianDate))
                {
                    return "برای درخواست‌های دوره‌ای باید هر دو تاریخ شروع و پایان شمسی (یا سال و ماه شمسی) مشخص شود.";
                }

                entity.EffectiveStartDate = DateConverter.ConvertToGregorianDate(dto.StartPersianDate);
                entity.EffectiveEndDate = DateConverter.ConvertToGregorianDate(dto.EndPersianDate);
            }
            else if (!string.IsNullOrWhiteSpace(dto.RequestPersianDate))
            {
                var refDate = DateConverter.ConvertToGregorianDate(dto.RequestPersianDate);
                var pc = new PersianCalendar();
                var (monthStart, monthEnd, _) = PersianMonthDayCalendar.GetMonthBounds(
                    pc.GetYear(refDate), pc.GetMonth(refDate));
                entity.EffectiveStartDate = DateTime.SpecifyKind(monthStart, DateTimeKind.Unspecified);
                entity.EffectiveEndDate = DateTime.SpecifyKind(monthEnd, DateTimeKind.Unspecified);
            }

            if (dto.Weekdays != null && dto.Weekdays.Count > 0)
            {
                var mask = WeekdayMask.None;
                foreach (var day in dto.Weekdays)
                {
                    mask |= ShiftRequestEnumHelpers.ToWeekdayMask(day);
                }
                entity.WeekdaysMask = mask;
            }
            else if (dto.WeekdaysMask.HasValue)
            {
                entity.WeekdaysMask = dto.WeekdaysMask.Value;
            }

            if (entity.RequestType == RequestType.WeeklyDayPattern)
            {
                entity.OddDayPattern = null;
                entity.EvenDayPattern = null;
                entity.IsMandatoryRule = dto.IsMandatoryRule ?? entity.IsMandatoryRule ?? false;
            }
            else if (entity.RequestType == RequestType.NightAllowedWeekdays)
            {
                entity.TargetPattern = null;
                entity.OddDayPattern = null;
                entity.EvenDayPattern = null;
                entity.IsMandatoryRule = null;
            }
            else if (entity.RequestType == RequestType.OddEvenWeekdayPattern)
            {
                entity.WeekdaysMask = null;
                entity.TargetPattern = null;
                entity.IsMandatoryRule = null;
            }

            return await ValidateRecurringRuleEntityAsync(entity, user, excludeRequestId, checkAgainstApprovedOnly);
        }

        private async Task<string?> ValidateRecurringRuleEntityAsync(
            ShiftRequest entity,
            User? user,
            int? excludeRequestId,
            bool checkAgainstApprovedOnly)
        {
            if (!entity.UserId.HasValue)
            {
                return "شناسه کاربر الزامی است.";
            }

            if (!entity.EffectiveStartDate.HasValue || !entity.EffectiveEndDate.HasValue)
            {
                return "بازه زمانی (تاریخ شروع و پایان یا سال و ماه شمسی) برای این نوع درخواست الزامی است.";
            }

            var start = entity.EffectiveStartDate.Value.Date;
            var end = entity.EffectiveEndDate.Value.Date;
            if (end < start)
            {
                return "تاریخ پایان بازه نمی‌تواند قبل از تاریخ شروع باشد.";
            }

            if (entity.RequestType == RequestType.WeeklyDayPattern)
            {
                if (!entity.WeekdaysMask.HasValue || entity.WeekdaysMask.Value == WeekdayMask.None)
                {
                    return "برای درخواست الگوی روزهای خاص هفته، انتخاب حداقل یک روز هفته الزامی است.";
                }

                if (!entity.TargetPattern.HasValue || !Enum.IsDefined(typeof(ShiftRequestPattern), entity.TargetPattern.Value))
                {
                    return "برای درخواست الگوی روزهای خاص هفته، انتخاب الگوی شیفت (صبح، عصر، شب، صبح+عصر یا صبح+شب) الزامی است.";
                }
            }
            else if (entity.RequestType == RequestType.NightAllowedWeekdays)
            {
                if (!entity.WeekdaysMask.HasValue || entity.WeekdaysMask.Value == WeekdayMask.None)
                {
                    return "برای درخواست محدودیت روزهای شب، انتخاب حداقل یک روز مجاز هفته الزامی است.";
                }
            }
            else if (entity.RequestType == RequestType.OddEvenWeekdayPattern)
            {
                if (!entity.OddDayPattern.HasValue || !Enum.IsDefined(typeof(ShiftRequestPattern), entity.OddDayPattern.Value) ||
                    !entity.EvenDayPattern.HasValue || !Enum.IsDefined(typeof(ShiftRequestPattern), entity.EvenDayPattern.Value))
                {
                    return "برای درخواست الگوی روزهای زوج و فرد، تعیین الگوی هر دو حالت (روزهای فرد و روزهای زوج) الزامی است.";
                }
            }

            // بررسی تداخل با سایر درخواست‌های دوره‌ای کاربر در بازه هم‌پوشان
            var (existingRequests, _) = await _repository.GetByFilterAsync(
                new SimpleFilter<ShiftRequest>(r =>
                    r.UserId == entity.UserId.Value &&
                    r.EffectiveStartDate != null &&
                    r.EffectiveEndDate != null &&
                    r.EffectiveStartDate <= end &&
                    r.EffectiveEndDate >= start &&
                    (checkAgainstApprovedOnly
                        ? r.Status == RequestStatus.Approved
                        : (r.Status == RequestStatus.Approved || r.Status == RequestStatus.Pending))));

            foreach (var other in existingRequests)
            {
                if (excludeRequestId.HasValue && other.Id == excludeRequestId.Value)
                {
                    continue;
                }

                if (!ShiftRequestEnumHelpers.IsRecurringRuleType(other.RequestType))
                {
                    continue;
                }

                var conflictMsg = CheckRecurringRuleConflict(entity, other);
                if (conflictMsg != null)
                {
                    return conflictMsg;
                }
            }

            // بررسی تداخل با تناوب هفتگی ماهانه (IsWeeklyAlternatingActive)
            if (_dayShiftQuotaRepository != null &&
                (entity.RequestType == RequestType.OddEvenWeekdayPattern ||
                 (entity.RequestType == RequestType.WeeklyDayPattern &&
                  entity.TargetPattern.HasValue &&
                  UserWeeklyPatternRules.PatternIncludesDayShift(entity.TargetPattern.Value))))
            {
                var pc = new PersianCalendar();
                var months = new HashSet<(int Year, int Month)>();
                for (var d = start; d <= end; d = d.AddDays(1))
                {
                    months.Add((pc.GetYear(d), pc.GetMonth(d)));
                }

                foreach (var (y, m) in months)
                {
                    var (quotas, _) = await _dayShiftQuotaRepository.GetByFilterAsync(
                        new SimpleFilter<UserMonthlyDayShiftQuota>(q =>
                            q.UserId == entity.UserId.Value &&
                            q.PersianYear == y &&
                            q.PersianMonth == m &&
                            q.IsWeeklyAlternatingActive));
                    if (quotas.Any())
                    {
                        return
                            $"این درخواست با تنظیم «تناوب هفتگی صبح/عصر» فعال برای کاربر در ماه {y}/{m:00} تداخل دارد. ابتدا تناوب هفتگی را غیرفعال کنید.";
                    }
                }
            }

            // بررسی امکان‌پذیری سهمیه شب ماهانه هنگام ثبت/تأیید محدودیت روزهای شب
            if (entity.RequestType == RequestType.NightAllowedWeekdays && entity.WeekdaysMask.HasValue)
            {
                var allowNightAfterNight = user?.AllowNightShiftAfterNightShift ?? false;
                if (user?.DepartmentId != null)
                {
                    var (settings, _) = await _deptSettingsRepository.GetByFilterAsync(
                        new DepartmentSchedulingSettingsFilter { DepartmentId = user.DepartmentId.Value, PageNumber = 1, PageSize = 1 },
                        includes: Array.Empty<string>());
                    allowNightAfterNight = user.AllowNightShiftAfterNightShift ?? settings.FirstOrDefault()?.AllowNightShiftAfterNightShift ?? false;
                }

                var pc = new PersianCalendar();
                var months = new HashSet<(int Year, int Month)>();
                for (var d = start; d <= end; d = d.AddDays(1))
                {
                    months.Add((pc.GetYear(d), pc.GetMonth(d)));
                }

                foreach (var (y, m) in months)
                {
                    var (quotas, _) = await _monthlyNightQuotaRepository.GetByFilterAsync(
                        new SimpleFilter<UserMonthlyNightQuota>(q =>
                            q.UserId == entity.UserId.Value &&
                            q.PersianYear == y &&
                            q.PersianMonth == m));
                    var quota = quotas.FirstOrDefault();
                    if (quota?.ExactNightShiftCount is > 0)
                    {
                        var (mStart, mEnd, _) = PersianMonthDayCalendar.GetMonthBounds(y, m);
                        var effStart = mStart > start ? mStart : start;
                        var effEnd = mEnd < end ? mEnd : end;

                        var allowedDates = new List<DateTime>();
                        for (var d = effStart; d <= effEnd; d = d.AddDays(1))
                        {
                            var mask = ShiftRequestEnumHelpers.ToWeekdayMask(d.DayOfWeek);
                            if ((entity.WeekdaysMask.Value & mask) != 0)
                            {
                                allowedDates.Add(d);
                            }
                        }

                        var maxFeasible = allowedDates.Count;
                        if (!allowNightAfterNight && allowedDates.Count > 1)
                        {
                            maxFeasible = 0;
                            DateTime? last = null;
                            foreach (var ad in allowedDates)
                            {
                                if (!last.HasValue || (ad - last.Value).TotalDays > 1)
                                {
                                    maxFeasible++;
                                    last = ad;
                                }
                            }
                        }

                        if (quota.ExactNightShiftCount.Value > maxFeasible)
                        {
                            return
                                $"با روزهای انتخاب‌شده در ماه {y}/{m:00} حداکثر {maxFeasible} شیفت شب قابل تخصیص است، " +
                                $"در حالی که سهمیه شب کاربر {quota.ExactNightShiftCount.Value} ثبت شده است. لطفاً روزهای بیشتری انتخاب کنید یا سهمیه شب را کاهش دهید.";
                        }
                    }
                }
            }

            return null;
        }

        private static string? CheckRecurringRuleConflict(ShiftRequest candidate, ShiftRequest existing)
        {
            if (candidate.RequestType == RequestType.OddEvenWeekdayPattern &&
                existing.RequestType == RequestType.OddEvenWeekdayPattern)
            {
                return "برای این کاربر در این بازه زمانی قبلاً یک درخواست الگوی روزهای زوج و فرد ثبت شده است و امکان ثبت همزمان دو الگوی زوج/فرد وجود ندارد.";
            }

            if (candidate.RequestType == RequestType.NightAllowedWeekdays &&
                existing.RequestType == RequestType.NightAllowedWeekdays)
            {
                return "برای این کاربر در این بازه زمانی قبلاً یک درخواست محدودیت روزهای شب ثبت شده است. در صورت نیاز آن را ویرایش یا رد کنید.";
            }

            if (candidate.RequestType == RequestType.WeeklyDayPattern &&
                existing.RequestType == RequestType.WeeklyDayPattern)
            {
                var cMask = candidate.WeekdaysMask ?? WeekdayMask.None;
                var eMask = existing.WeekdaysMask ?? WeekdayMask.None;
                if ((cMask & eMask) != WeekdayMask.None)
                {
                    return "در این بازه زمانی برای برخی از روزهای هفته انتخاب‌شده قبلاً الگوی هفتگی دیگری ثبت شده است و با این درخواست تداخل دارد.";
                }
            }

            if ((candidate.RequestType == RequestType.WeeklyDayPattern && existing.RequestType == RequestType.OddEvenWeekdayPattern) ||
                (candidate.RequestType == RequestType.OddEvenWeekdayPattern && existing.RequestType == RequestType.WeeklyDayPattern))
            {
                var weekly = candidate.RequestType == RequestType.WeeklyDayPattern ? candidate : existing;
                var oddEven = candidate.RequestType == RequestType.OddEvenWeekdayPattern ? candidate : existing;
                var mask = weekly.WeekdaysMask ?? WeekdayMask.None;
                var nonFridayMask = mask & ~WeekdayMask.Friday;

                if (nonFridayMask != WeekdayMask.None &&
                    weekly.TargetPattern.HasValue &&
                    UserWeeklyPatternRules.PatternIncludesDayShift(weekly.TargetPattern.Value))
                {
                    // بررسی اینکه آیا در هیچ‌یک از روزهای انتخابیِ غیراستثنا الگوی متفاوتی با زوج/فرد وجود دارد یا خیر
                    var allWeekdays = new[]
                    {
                        DayOfWeek.Saturday, DayOfWeek.Sunday, DayOfWeek.Monday,
                        DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday
                    };

                    foreach (var dow in allWeekdays)
                    {
                        if ((nonFridayMask & ShiftRequestEnumHelpers.ToWeekdayMask(dow)) == 0)
                        {
                            continue;
                        }

                        var expected = ShiftRequestEnumHelpers.IsEvenPersianWeekday(dow)
                            ? oddEven.EvenDayPattern
                            : oddEven.OddDayPattern;

                        if (expected != weekly.TargetPattern || weekly.IsMandatoryRule == true)
                        {
                            return "این درخواست با درخواست الگوی روزهای زوج و فرد کاربر در همان بازه زمانی تداخل دارد. برای روزهای خاص می‌توانید درخواست شیفت یا مرخصی تکی ثبت کنید.";
                        }
                    }
                }
            }

            return null;
        }
    }
}
