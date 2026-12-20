using ShiftYar.Domain.Entities.BaseModel;
using ShiftYar.Domain.Entities.DepartmentModel;
using ShiftYar.Domain.Entities.HospitalModel;
using ShiftYar.Domain.Entities.UserModel;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static ShiftYar.Domain.Enums.ShiftModel.ShiftEnums;

namespace ShiftYar.Domain.Entities.ShiftModel
{
    public class Shift : BaseEntity
    {
        [Key]
        public int? Id { get; set; }

        [ForeignKey("Department")]
        public int? DepartmentId { get; set; }
        public Department? Department { get; set; }

        public ShiftLabel? Label { get; set; } // صبح، عصر، شب

        public TimeSpan? StartTime { get; set; }
        public TimeSpan? EndTime { get; set; }

        /// <summary>ساعات محاسبه‌شدهٔ عملکرد در روز عادی برای کاربر خارج از طرح بهره‌وری.</summary>
        public double? WeekdayNonProductivityHours { get; set; }

        /// <summary>ساعات محاسبه‌شدهٔ عملکرد در روز تعطیل برای کاربر خارج از طرح بهره‌وری.</summary>
        public double? HolidayNonProductivityHours { get; set; }

        /// <summary>ساعات محاسبه‌شدهٔ عملکرد در روز عادی برای کاربر داخل طرح بهره‌وری.</summary>
        public double? WeekdayProductivityPlanHours { get; set; }

        /// <summary>ساعات محاسبه‌شدهٔ عملکرد در روز تعطیل برای کاربر داخل طرح بهره‌وری.</summary>
        public double? HolidayProductivityPlanHours { get; set; }

        /// <summary>حداقل تعداد مسئول شیفت در این نوبت — روزهای غیرتعطیل (۰ = بدون الزام).</summary>
        public int ManagerRequiredCount { get; set; }

        /// <summary>حداقل تعداد مسئول سطح ۱ در این نوبت — روزهای غیرتعطیل (نباید از ManagerRequiredCount بیشتر باشد).</summary>
        public int ManagerMinLevel1Count { get; set; }

        /// <summary>حداقل تعداد مسئول شیفت در روزهای تعطیل جمعه (اختیاری؛ null = همان روز غیرتعطیل).</summary>
        public int? HolidayManagerRequiredCount { get; set; }

        /// <summary>حداقل تعداد مسئول سطح ۱ در روزهای تعطیل جمعه (اختیاری؛ null = همان روز غیرتعطیل).</summary>
        public int? HolidayManagerMinLevel1Count { get; set; }

        /// <summary>حداقل تعداد مسئول شیفت در روزهای تعطیل غیرجمعه (اختیاری؛ null = fallback به تعطیل جمعه و سپس غیرتعطیل).</summary>
        public int? NonFridayHolidayManagerRequiredCount { get; set; }

        /// <summary>حداقل تعداد مسئول سطح ۱ در روزهای تعطیل غیرجمعه (اختیاری؛ null = fallback به تعطیل جمعه و سپس غیرتعطیل).</summary>
        public int? NonFridayHolidayManagerMinLevel1Count { get; set; }

        public ICollection<ShiftRequiredSpecialty>? RequiredSpecialties { get; set; }
        public ICollection<ShiftRequiredResponsibility>? RequiredResponsibilities { get; set; }
    }
}
