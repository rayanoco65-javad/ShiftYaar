using ShiftYar.Domain.Entities.DepartmentModel;
using ShiftYar.Domain.Entities.ShiftModel;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.DTOs.ShiftModel
{
    public class ShiftDtoGet
    {
        public int Id { get; set; }
        public int? DepartmentId { get; set; }
        public DepartmentInfoDto? Department { get; set; }
        public ShiftLabel? Label { get; set; }
        public TimeSpan? StartTime { get; set; }
        public TimeSpan? EndTime { get; set; }
        public double? WeekdayNonProductivityHours { get; set; }
        public double? HolidayNonProductivityHours { get; set; }
        public double? WeekdayProductivityPlanHours { get; set; }
        public double? HolidayProductivityPlanHours { get; set; }
        /// <summary>حداقل تعداد مسئول شیفت در این نوبت (روزهای غیرتعطیل)</summary>
        public int ManagerRequiredCount { get; set; }
        /// <summary>حداقل تعداد مسئول سطح ۱ در این نوبت (روزهای غیرتعطیل)</summary>
        public int ManagerMinLevel1Count { get; set; }
        /// <summary>حداقل تعداد مسئول شیفت در روزهای تعطیل جمعه</summary>
        public int? HolidayManagerRequiredCount { get; set; }
        /// <summary>حداقل تعداد مسئول سطح ۱ در روزهای تعطیل جمعه</summary>
        public int? HolidayManagerMinLevel1Count { get; set; }
        /// <summary>حداقل تعداد مسئول شیفت در روزهای تعطیل غیرجمعه</summary>
        public int? NonFridayHolidayManagerRequiredCount { get; set; }
        /// <summary>حداقل تعداد مسئول سطح ۱ در روزهای تعطیل غیرجمعه</summary>
        public int? NonFridayHolidayManagerMinLevel1Count { get; set; }
        public List<ShiftRequiredSpecialtyDto>? RequiredSpecialties { get; set; }
        public List<ShiftRequiredResponsibilityModel.ShiftRequiredResponsibilityDtoGet>? RequiredResponsibilities { get; set; }
    }

    public class DepartmentInfoDto
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? Description { get; set; }
        public bool? IsActive { get; set; }
        public HospitalInfoDto? Hospital { get; set; }
        public SupervisorInfoDto? Supervisor { get; set; }
    }

    public class HospitalInfoDto
    {
        public int Id { get; set; }
        public string? Name { get; set; }
        public string? SiamCode { get; set; }
        public string? Address { get; set; }
        public string? PhoneNumbers { get; set; }
    }

    public class SupervisorInfoDto
    {
        public int Id { get; set; }
        public string? FullName { get; set; }
        public string? PhoneNumberMembership { get; set; }
        public string? NationalCode { get; set; }
        public string? PersonnelCode { get; set; }
    }

    public class ShiftRequiredSpecialtyDto
    {
        public int Id { get; set; }
        public int? SpecialtyId { get; set; }
        public string? SpecialtyName { get; set; }

        public int? RequiredMaleCount { get; set; }
        public int? RequiredFemaleCount { get; set; }
        public int? RequiredTottalCount { get; set; }
        public int? OnCallMaleCount { get; set; }
        public int? OnCallFemaleCount { get; set; }
        public int? OnCallTottalCount { get; set; }

        public int? HolidayRequiredMaleCount { get; set; }
        public int? HolidayRequiredFemaleCount { get; set; }
        public int? HolidayRequiredTottalCount { get; set; }
        public int? HolidayOnCallMaleCount { get; set; }
        public int? HolidayOnCallFemaleCount { get; set; }
        public int? HolidayOnCallTottalCount { get; set; }

        public int? NonFridayHolidayRequiredMaleCount { get; set; }
        public int? NonFridayHolidayRequiredFemaleCount { get; set; }
        public int? NonFridayHolidayRequiredTottalCount { get; set; }
        public int? NonFridayHolidayOnCallMaleCount { get; set; }
        public int? NonFridayHolidayOnCallFemaleCount { get; set; }
        public int? NonFridayHolidayOnCallTottalCount { get; set; }
    }

    //public class ShiftDtoGet
    //{
    //    public int? Id { get; set; }

    //    public int? DepartmentId { get; set; }
    //    public Department? Department { get; set; }

    //    public ShiftLabel? Label { get; set; } // صبح، عصر، شب

    //    public TimeSpan? StartTime { get; set; }
    //    public TimeSpan? EndTime { get; set; }

    //    //public ICollection<ShiftRequiredSpecialty>? RequiredSpecialties { get; set; }
    //}
}
