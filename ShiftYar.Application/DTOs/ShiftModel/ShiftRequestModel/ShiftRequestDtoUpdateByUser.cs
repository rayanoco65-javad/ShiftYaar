using ShiftYar.Domain.Enums.ShiftRequestModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Application.DTOs.ShiftModel.ShiftRequestModel
{
    public class ShiftRequestDtoUpdateByUser
    {
        public int Id { get; set; }
        public string? RequestPersianDate { get; set; }  //تاریخ شمسی مورد درخواست کاربر
        public RequestType? RequestType { get; set; }
        public ShiftLabel? ShiftLabel { get; set; }
        /// <summary>
        /// لیست شیفت‌های انتخاب‌شده برای درخواست تک‌روزه «شیفت مشخص» (مثلاً [Morning, Evening] یا [Morning, Night])
        /// </summary>
        public List<ShiftLabel>? ShiftLabels { get; set; }
        public RequestAction? RequestAction { get; set; }
        public string? Reason { get; set; }

        public string? StartPersianDate { get; set; }
        public string? EndPersianDate { get; set; }
        public int? PersianYear { get; set; }
        public int? PersianMonth { get; set; }
        public WeekdayMask? WeekdaysMask { get; set; }
        public List<DayOfWeek>? Weekdays { get; set; }
        public ShiftRequestPattern? TargetPattern { get; set; }
        public ShiftRequestPattern? OddDayPattern { get; set; }
        public ShiftRequestPattern? EvenDayPattern { get; set; }
        public bool? IsMandatoryRule { get; set; }
    }
}
