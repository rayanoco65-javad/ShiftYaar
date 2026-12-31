using AutoMapper;
using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.DTOs.ShiftModel.ShiftRequestModel;
using ShiftYar.Domain.Entities.ShiftRequestModel;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using System;
using System.Globalization;
using System.Linq;

namespace ShiftYar.Application.Common.Mappings
{
    public class ShiftRequestProfile : Profile
    {
        public ShiftRequestProfile()
        {
            var pc = new PersianCalendar();

            CreateMap<ShiftRequest, ShiftRequestDtoGet>()
                .ForMember(dest => dest.SupervisorFullName, opt => opt.MapFrom(src => src.Supervisor != null ? src.Supervisor.FullName : null))
                .ForMember(dest => dest.UserFullName, opt => opt.MapFrom(src => src.User != null ? src.User.FullName : null))
                .ForMember(dest => dest.DepartmentId, opt => opt.MapFrom(src => src.User != null ? src.User.DepartmentId : null))
                .ForMember(dest => dest.ShiftLabels, opt => opt.MapFrom(src => ShiftRequestEnumHelpers.GetEffectiveShiftLabels(src.RequestType, src.ShiftLabel, src.TargetPattern).ToList()))
                .ForMember(dest => dest.RequestPersianDate, opt => opt.MapFrom(src => src.RequestDate.HasValue ? DateConverter.ConvertToPersianDate(src.RequestDate.Value) : null))
                .ForMember(dest => dest.EffectiveStartPersianDate, opt => opt.MapFrom(src => src.EffectiveStartDate.HasValue ? DateConverter.ConvertToPersianDate(src.EffectiveStartDate.Value) : null))
                .ForMember(dest => dest.EffectiveEndPersianDate, opt => opt.MapFrom(src => src.EffectiveEndDate.HasValue ? DateConverter.ConvertToPersianDate(src.EffectiveEndDate.Value) : null))
                .ForMember(dest => dest.PersianYear, opt => opt.MapFrom(src => (src.RequestDate ?? src.EffectiveStartDate).HasValue ? pc.GetYear((src.RequestDate ?? src.EffectiveStartDate)!.Value.Date) : (int?)null))
                .ForMember(dest => dest.PersianMonth, opt => opt.MapFrom(src => (src.RequestDate ?? src.EffectiveStartDate).HasValue ? pc.GetMonth((src.RequestDate ?? src.EffectiveStartDate)!.Value.Date) : (int?)null))
                .ForMember(dest => dest.PersianDay, opt => opt.MapFrom(src => (src.RequestDate ?? src.EffectiveStartDate).HasValue ? pc.GetDayOfMonth((src.RequestDate ?? src.EffectiveStartDate)!.Value.Date) : (int?)null));

            CreateMap<ShiftRequestDtoAdd, ShiftRequest>();
        }
    }
}
