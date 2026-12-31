using ShiftYar.Domain.Entities.ShiftDateModel;
using ShiftYar.Domain.Entities.UserModel;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.DTOs.ShiftModel.ShiftRequestModel
{
    public class ShiftRequestDtoGet
    {
        public int? Id { get; set; }
        public int? UserId { get; set; }
        public User? User { get; set; }
        public DateTime? RequestDate { get; set; }  //تاریخ مورد درخواست
        public string? RequestPersianDate { get; set; }  //تاریخ شمسی مورد درخواست کاربر (مثلاً ۱۴۰۵/۰۸/۱۵)
        public int? PersianYear { get; set; }
        public int? PersianMonth { get; set; }
        public int? PersianDay { get; set; }
        public int? DepartmentId { get; set; }
        public string? UserFullName { get; set; }
        //public int? ShiftDateId { get; set; }
        //public ShiftDate? ShiftDate { get; set; }
        public RequestType? RequestType { get; set; }
        public ShiftLabel? ShiftLabel { get; set; }
        /// <summary>
        /// لیست مؤثر شیفت‌های درخواست «شیفت مشخص» (شامل تک‌شیفت یا ترکیب‌های صبح+عصر / صبح+شب)
        /// </summary>
        public List<ShiftLabel> ShiftLabels { get; set; } = new();
        public RequestAction? RequestAction { get; set; }
        public RequestStatus? Status { get; set; }
        public string? Reason { get; set; }
        public DateTime? EffectiveStartDate { get; set; }
        public DateTime? EffectiveEndDate { get; set; }
        public string? EffectiveStartPersianDate { get; set; }
        public string? EffectiveEndPersianDate { get; set; }
        public WeekdayMask? WeekdaysMask { get; set; }
        public ShiftRequestPattern? TargetPattern { get; set; }
        public ShiftRequestPattern? OddDayPattern { get; set; }
        public ShiftRequestPattern? EvenDayPattern { get; set; }
        public bool? IsMandatoryRule { get; set; }
        public int? SupervisorId { get; set; }
        public string? SupervisorFullName { get; set; }
        public string? SupervisorComment { get; set; }
        public DateTime? ApprovalDate { get; set; }
    }
}
