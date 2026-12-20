using AutoMapper;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ShiftYar.Application.Common.Models.ResponseModel;
using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.DTOs.ShiftModel;
using ShiftYar.Application.Features.ShiftModel.Filters;
using ShiftYar.Application.Interfaces.Persistence;
using ShiftYar.Application.Interfaces.ShiftModel;
using ShiftYar.Domain.Entities.ShiftModel;
using System;
using System.Linq;
using System.Security.Claims;

namespace ShiftYar.Application.Features.ShiftModel.Services
{
    public class ShiftService : IShiftService
    {
        private readonly IEfRepository<Shift> _repository;
        private readonly IMapper _mapper;
        private readonly ILogger<ShiftService> _logger;
        private readonly IHttpContextAccessor _httpContextAccessor;

        public ShiftService(IEfRepository<Shift> repository, IMapper mapper, ILogger<ShiftService> logger, IHttpContextAccessor httpContextAccessor)
        {
            _repository = repository;
            _mapper = mapper;
            _logger = logger;
            _httpContextAccessor = httpContextAccessor;
        }

        public async Task<ApiResponse<PagedResponse<ShiftDtoGet>>> GetShifts(ShiftFilter filter)
        {
            try
            {
                _logger.LogInformation("Getting filtered shifts");

                var (items, totalCount) = await _repository.GetByFilterAsync(filter,
                    "Department",
                    "Department.Hospital",
                    "Department.Supervisor",
                    "RequiredSpecialties",
                    "RequiredSpecialties.Specialty",
                    "RequiredSpecialties.DepartmentResponsibility",
                    "RequiredResponsibilities",
                    "RequiredResponsibilities.DepartmentResponsibility");

                var shifts = items.Select(s => _mapper.Map<ShiftDtoGet>(s)).ToList();

                var pagedResponse = new PagedResponse<ShiftDtoGet>
                {
                    Items = shifts,
                    TotalCount = totalCount,
                    PageNumber = filter.PageNumber,
                    PageSize = filter.PageSize,
                    TotalPages = (int)Math.Ceiling(totalCount / (double)filter.PageSize)
                };

                return ApiResponse<PagedResponse<ShiftDtoGet>>.Success(pagedResponse, "لیست شیفت‌ها با موفقیت دریافت شد.");
            }
            catch (Exception ex)
            {
                throw new Exception("سرویس دریافت شیفت ها با خطا مواجه شد : " + ex.Message);
            }
        }

        public async Task<ApiResponse<ShiftDtoGet>> GetShift(int id)
        {
            try
            {
                _logger.LogInformation("Getting shift with ID: {Id}", id);

                var shift = await _repository.GetByIdAsync(id,
                    "Department",
                    "Department.Hospital",
                    "Department.Supervisor",
                    "RequiredSpecialties",
                    "RequiredSpecialties.Specialty",
                    "RequiredSpecialties.DepartmentResponsibility",
                    "RequiredResponsibilities",
                    "RequiredResponsibilities.DepartmentResponsibility");
                if (shift == null)
                {
                    _logger.LogWarning("Shift with ID {Id} not found", id);
                    return ApiResponse<ShiftDtoGet>.Fail("شیفت مورد نظر یافت نشد.");
                }

                var result = _mapper.Map<ShiftDtoGet>(shift);
                return ApiResponse<ShiftDtoGet>.Success(result, "شیفت با موفقیت دریافت شد.");
            }
            catch (Exception ex)
            {
                throw new Exception("سرویس دریافت شیفت با خطا مواجه شد : " + ex.Message);
            }
        }

        public async Task<ApiResponse<ShiftDtoGet>> CreateShift(ShiftDtoAdd dto)
        {
            try
            {
                _logger.LogInformation("Creating new shift");

                var managerError = ShiftManagerRules.ValidateShiftManagerCounts(
                    dto.ManagerRequiredCount,
                    dto.ManagerMinLevel1Count);
                if (managerError != null)
                {
                    return ApiResponse<ShiftDtoGet>.Fail(managerError);
                }

                if (dto.HolidayManagerRequiredCount.HasValue || dto.HolidayManagerMinLevel1Count.HasValue)
                {
                    var holReq = dto.HolidayManagerRequiredCount ?? dto.ManagerRequiredCount;
                    var holError = ShiftManagerRules.ValidateShiftManagerCounts(holReq, dto.HolidayManagerMinLevel1Count);
                    if (holError != null)
                    {
                        return ApiResponse<ShiftDtoGet>.Fail(holError);
                    }
                }

                if (dto.NonFridayHolidayManagerRequiredCount.HasValue || dto.NonFridayHolidayManagerMinLevel1Count.HasValue)
                {
                    var nonFriReq = dto.NonFridayHolidayManagerRequiredCount ?? dto.HolidayManagerRequiredCount ?? dto.ManagerRequiredCount;
                    var nonFriError = ShiftManagerRules.ValidateShiftManagerCounts(nonFriReq, dto.NonFridayHolidayManagerMinLevel1Count);
                    if (nonFriError != null)
                    {
                        return ApiResponse<ShiftDtoGet>.Fail(nonFriError);
                    }
                }

                ShiftManagerRules.NormalizeShiftDto(
                    dto.ManagerRequiredCount,
                    dto.ManagerMinLevel1Count,
                    out var required,
                    out var minL1);

                var shift = _mapper.Map<Shift>(dto);
                shift.ManagerRequiredCount = required;
                shift.ManagerMinLevel1Count = minL1;

                if (dto.HolidayManagerRequiredCount.HasValue || dto.HolidayManagerMinLevel1Count.HasValue)
                {
                    var holReq = dto.HolidayManagerRequiredCount ?? required;
                    ShiftManagerRules.NormalizeShiftDto(holReq, dto.HolidayManagerMinLevel1Count, out var hReq, out var hMinL1);
                    shift.HolidayManagerRequiredCount = dto.HolidayManagerRequiredCount.HasValue ? hReq : null;
                    shift.HolidayManagerMinLevel1Count = dto.HolidayManagerMinLevel1Count.HasValue ? hMinL1 : null;
                }

                if (dto.NonFridayHolidayManagerRequiredCount.HasValue || dto.NonFridayHolidayManagerMinLevel1Count.HasValue)
                {
                    var nonFriReq = dto.NonFridayHolidayManagerRequiredCount ?? shift.HolidayManagerRequiredCount ?? required;
                    ShiftManagerRules.NormalizeShiftDto(nonFriReq, dto.NonFridayHolidayManagerMinLevel1Count, out var nfReq, out var nfMinL1);
                    shift.NonFridayHolidayManagerRequiredCount = dto.NonFridayHolidayManagerRequiredCount.HasValue ? nfReq : null;
                    shift.NonFridayHolidayManagerMinLevel1Count = dto.NonFridayHolidayManagerMinLevel1Count.HasValue ? nfMinL1 : null;
                }
                shift.CreateDate = DateTime.Now;
                shift.TheUserId = Convert.ToInt16(_httpContextAccessor.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier));

                await _repository.AddAsync(shift);
                await _repository.SaveAsync();

                return await GetShift(shift.Id.Value);
            }
            catch (Exception ex)
            {
                throw new Exception("سرویس ایجاد شیفت با خطا مواجه شد : " + ex.Message);
            }
        }

        public async Task<ApiResponse<ShiftDtoGet>> UpdateShift(int id, ShiftDtoAdd dto)
        {
            try
            {
                _logger.LogInformation("Updating shift with ID: {Id}", id);

                var shift = await _repository.GetByIdAsync(id);
                if (shift == null)
                {
                    _logger.LogWarning("Shift update failed - Shift with ID {Id} not found", id);
                    return ApiResponse<ShiftDtoGet>.Fail("شیفت مورد نظر یافت نشد.");
                }

                var effectiveRequired = dto.ManagerRequiredCount ?? shift.ManagerRequiredCount;
                var effectiveMinL1 = dto.ManagerMinLevel1Count ?? shift.ManagerMinLevel1Count;
                var managerError = ShiftManagerRules.ValidateShiftManagerCounts(effectiveRequired, effectiveMinL1);
                if (managerError != null)
                {
                    return ApiResponse<ShiftDtoGet>.Fail(managerError);
                }

                var effectiveHolRequired = dto.HolidayManagerRequiredCount ?? shift.HolidayManagerRequiredCount;
                var effectiveHolMinL1 = dto.HolidayManagerMinLevel1Count ?? shift.HolidayManagerMinLevel1Count;
                if (effectiveHolRequired.HasValue || effectiveHolMinL1.HasValue)
                {
                    var holError = ShiftManagerRules.ValidateShiftManagerCounts(effectiveHolRequired ?? effectiveRequired, effectiveHolMinL1);
                    if (holError != null)
                    {
                        return ApiResponse<ShiftDtoGet>.Fail(holError);
                    }
                }

                var effectiveNonFriRequired = dto.NonFridayHolidayManagerRequiredCount ?? shift.NonFridayHolidayManagerRequiredCount;
                var effectiveNonFriMinL1 = dto.NonFridayHolidayManagerMinLevel1Count ?? shift.NonFridayHolidayManagerMinLevel1Count;
                if (effectiveNonFriRequired.HasValue || effectiveNonFriMinL1.HasValue)
                {
                    var nonFriError = ShiftManagerRules.ValidateShiftManagerCounts(effectiveNonFriRequired ?? effectiveHolRequired ?? effectiveRequired, effectiveNonFriMinL1);
                    if (nonFriError != null)
                    {
                        return ApiResponse<ShiftDtoGet>.Fail(nonFriError);
                    }
                }

                _mapper.Map(dto, shift);

                if (dto.ManagerRequiredCount.HasValue || dto.ManagerMinLevel1Count.HasValue)
                {
                    ShiftManagerRules.NormalizeShiftDto(effectiveRequired, effectiveMinL1, out var required, out var minL1);
                    shift.ManagerRequiredCount = required;
                    shift.ManagerMinLevel1Count = minL1;
                }

                if (dto.HolidayManagerRequiredCount.HasValue || dto.HolidayManagerMinLevel1Count.HasValue)
                {
                    ShiftManagerRules.NormalizeShiftDto(effectiveHolRequired ?? effectiveRequired, effectiveHolMinL1, out var hReq, out var hMinL1);
                    if (effectiveHolRequired.HasValue) shift.HolidayManagerRequiredCount = hReq;
                    if (effectiveHolMinL1.HasValue) shift.HolidayManagerMinLevel1Count = hMinL1;
                }

                if (dto.NonFridayHolidayManagerRequiredCount.HasValue || dto.NonFridayHolidayManagerMinLevel1Count.HasValue)
                {
                    ShiftManagerRules.NormalizeShiftDto(effectiveNonFriRequired ?? effectiveHolRequired ?? effectiveRequired, effectiveNonFriMinL1, out var nfReq, out var nfMinL1);
                    if (effectiveNonFriRequired.HasValue) shift.NonFridayHolidayManagerRequiredCount = nfReq;
                    if (effectiveNonFriMinL1.HasValue) shift.NonFridayHolidayManagerMinLevel1Count = nfMinL1;
                }

                shift.UpdateDate = DateTime.Now;
                shift.TheUserId = Convert.ToInt16(_httpContextAccessor.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier));

                _repository.Update(shift);
                await _repository.SaveAsync();

                return await GetShift(id);
            }
            catch (Exception ex)
            {
                throw new Exception("سرویس ویرایش شیفت با خطا مواجه شد : " + ex.Message);
            }
        }

        public async Task<ApiResponse<string>> DeleteShift(int id)
        {
            try
            {
                _logger.LogInformation("Deleting shift with ID: {Id}", id);

                var shift = await _repository.GetByIdAsync(id);
                if (shift == null)
                {
                    _logger.LogWarning("Shift deletion failed - Shift with ID {Id} not found", id);
                    return ApiResponse<string>.Fail("شیفت مورد نظر یافت نشد.");
                }

                _repository.Delete(shift);
                await _repository.SaveAsync();

                return ApiResponse<string>.Success("شیفت با موفقیت حذف شد.");
            }
            catch (Exception ex)
            {
                throw new Exception("سرویس حذف شیفت با خطا مواجه شد : " + ex.Message);
            }
        }
    }
}
