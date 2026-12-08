# راهنمای تنظیمات پیشرفته شیفت‌بندی دپارتمان

## مقدمه

این راهنما توضیح می‌دهد که چگونه سوپروایزرها می‌توانند تنظیمات پیشرفته شیفت‌بندی را برای دپارتمان خود پیکربندی کنند تا الگوریتم شیفت‌بندی بتواند نیازهای خاص هر دپارتمان را در نظر بگیرد.

## تنظیمات ایجاد/حذف شیفت‌بندی ماهانه

این دو فلگ برای کنترل گیت‌های ماهانه در `optimize-and-save` و `DeleteMonthlySchedule` هستند:

| فیلد | پیش‌فرض | توضیح |
|------|---------|--------|
| `AllowCurrentMonthScheduling` | خاموش | اجازه شیفت‌بندی/حذف برای **ماه شمسی جاری** حتی پس از شروع ماه — فقط توسعه و تست |
| `AllowMonthlyRescheduleWithAutoDelete` | خاموش | هنگام Optimize جدید، برنامه قبلی همان ماه خودکار حذف و با برنامه جدید جایگزین می‌شود |

**ترکیب تست ماه جاری:** هر دو را روشن کنید.

## تنظیمات حداقل شیفت برای پرسنل گردشی

### فعال‌سازی
- `EnforceMinimumShiftsForRotatingStaff`: فعال/غیرفعال کردن اعمال حداقل شیفت برای پرسنل گردشی

### برای شیفت گردشی سه نوبت کاری
- `MinMorningShiftsForThreeShiftRotation`: حداقل تعداد شیفت صبح مورد نیاز
- `MinEveningShiftsForThreeShiftRotation`: حداقل تعداد شیفت عصر مورد نیاز  
- `MinNightShiftsForThreeShiftRotation`: حداقل تعداد شیفت شب مورد نیاز

### برای شیفت گردشی دو نوبت کاری
- `MinFirstShiftForTwoShiftRotation`: حداقل تعداد شیفت اول مورد نیاز
- `MinSecondShiftForTwoShiftRotation`: حداقل تعداد شیفت دوم مورد نیاز

**نکته**: شیفت اول و دوم بر اساس الگوی چرخش کاربر تعیین می‌شود:
- صبح/عصر: اول=صبح، دوم=عصر
- صبح/شب: اول=صبح، دوم=شب  
- عصر/شب: اول=عصر، دوم=شب

## تنظیمات شب‌دوست/شب‌گریز

### فعال‌سازی
- `EnableNightShiftPreference`: فعال/غیرفعال کردن تنظیمات شب‌دوست/شب‌گریز

### نوع تنظیمات
- `NightShiftPreferenceType`: نوع تنظیمات شب
  - `0`: شب‌دوست - باقیمانده شیفت‌های شب به پرسنل با سابقه بیشتر اختصاص می‌یابد
  - `1`: شب‌گریز - باقیمانده شیفت‌های شب به پرسنل با سابقه کمتر اختصاص می‌یابد
  - `2`: خنثی - بدون ترجیح خاص

### وزن تنظیمات
- `NightShiftPreferenceWeight`: وزن تنظیمات شب‌دوست/شب‌گریز در الگوریتم
## تنظیمات تمایل به اضافه کار و توزیع بر اساس سابقه

### فعال‌سازی
- `EnableOvertimeDistributionBySeniority`: فعال/غیرفعال کردن توزیع اضافه کار بر اساس سابقه (در صورت انتخاب مقدار ۰ یا ۱ در `OvertimePreferenceType`، این گزینه به صورت خودکار فعال (`true`) می‌شود).

### نوع تنظیمات اضافه کار
- `OvertimePreferenceType`: نوع ترجیح اضافه کار در دپارتمان
  - `0`: **علاقه‌مند به اضافه کار** - شیفت‌های مازاد بر موظفی به نسبت سابقه بین پرسنل متقاضی توزیع می‌شود (پرسنل با سابقه بیشتر اضافه کار بیشتری دریافت می‌کنند).
  - `1`: **گریزان از اضافه کار** - شیفت‌های مازاد بر موظفی به پرسنل با سابقه کمتر اختصاص می‌یابد تا پرسنل با سابقه بالاتر در حد موظفی (اضافه کار نزدیک به صفر) محافظت شوند.
  - `2`: **خنثی / توزیع برابر** - اضافه کار به طور مساوی بین پرسنل متقاضی تقسیم می‌شود.

### وزن و شیب تنظیمات
- `OvertimeDistributionWeight`: وزن اعمال ترجیح اضافه کار در الگوریتم بهینه‌سازی
- `OvertimeSeniorityDistributionSlope`: شیب اختصاصی تقسیم اضافه کار بر اساس سنوات ($0.1 \le \text{Slope} \le 10.0$ با پیش‌فرض $1.0$).
  - **نقش شیب:** تنظیم شدت اثر سابقه بر سهم اضافه کار.
    - مقادیر ملایم (مانند $0.5$): تفاوت سهم پرسنل با سوابق مختلف ملایم و با شیب کم تغییر می‌کند.
    - مقدار پیش‌فرض ($1.0$): رفتار خطی و متناسب استاندارد.
    - مقادیر تند (مانند $1.5$ تا $2.5$): ایجاد تفاوت شدید و حداکثری بین پرسنل باسابقه و کم‌سابقه.
  - در صورت خالی بودن (`null`)، از مقدار `SeniorityDistributionSlope` دپارتمان یا پیش‌فرض $1.0$ استفاده می‌شود.

> **نکته مهم در تعامل با رضایت کاربر:** این تنظیم با فیلد `OvertimeConsent` در پروفایل کاربر هماهنگ است. پرسنلی که `OvertimeConsent = false` دارند از اضافه‌کار معاف هستند، و توزیع بر اساس سابقه فقط میان پرسنل متقاضی (`OvertimeConsent = true`) انجام می‌شود.

## تنظیمات توزیع شیفت‌های روزهای تعطیل (جمعه‌ها و تعطیلات رسمی)

### فعال‌سازی و مود توزیع
- `EnableHolidayShiftDistribution`: فعال‌سازی توزیع هوشمند شیفت‌های روزهای تعطیل (پیش‌فرض: `true`).
- `HolidayShiftDistributionType`: نحوه توزیع شیفت‌های روزهای تعطیل بین پرسنل هم‌تخصص و واجد شرایط:
  - `0`: **توزیع مساوی (Equal)** - تقسیم مساوی شیفت‌های تعطیل میان تمامی پرسنل گردشی.
  - `1`: **براساس سابقه نزولی** - شیفت‌های تعطیل بیشتر به پرسنل با سابقه بیشتر اختصاص می‌یابد.
  - `2`: **براساس سابقه صعودی** - شیفت‌های تعطیل کمتر به پرسنل با سابقه بیشتر اختصاص می‌یابد و روزهای تعطیل و استراحت بیشتری برای آنان در نظر گرفته می‌شود.

### وزن و شیب تنظیمات تعطیلات
- `HolidayShiftDistributionWeight`: وزن جریمه نرم انحراف از سهمیه عادلانه تعطیلات (پیش‌فرض: `8.0`).
- `HolidaySeniorityDistributionSlope`: شیب حساسیت به سنوات پرسنل در توزیع شیفت‌های تعطیل ($0.1 \le \text{Slope} \le 10.0$ با پیش‌فرض $1.0$).

> [!IMPORTANT]
> **قوانین و سلسله‌مراتب تقدم در روزهای تعطیل:**
> 1. **اولویت مطلق درخواست‌های تأییدشده پرسنل (Approved Requests Absolute Priority):**
>    - درخواست‌های **مرخصی و عدم‌حضور تأییدشده** پرسنل در روزهای تعطیل تحت هیچ شرایطی نقض نشده و شیفت تعطیل به پرسنل دارای مرخصی داده نمی‌شود.
>    - درخواست‌های **حضور تأییدشده** پرسنل در روزهای تعطیل قطعی بوده و هرگز به فرد دیگری واگذار نمی‌گردند.
> 2. **تقدم سهمیه انفرادی سوپروایزر:** سهمیه‌های معین‌شده برای هر کاربر در جدول سهمیه ماهانه (`exactHolidayMorningShiftCount`, `exactHolidayEveningShiftCount`, `exactHolidayWeekendNightShiftCount`) به عنوان کف الزامی حفظ می‌شوند و مابقی تعطیلات دپارتمان طبق مود انتخابی تقسیم می‌گردد.

## تنظیمات مدیریت شیفت شب

### الزام حضور مدیر با سابقه
- `RequireExperiencedManagerForNightShift`: الزام حضور مدیر با سابقه در شیفت شب
- `MinExperienceYearsForNightShiftManager`: حداقل سال سابقه برای مدیر شیفت شب
- `NightShiftManagerRequirementWeight`: وزن الزام مدیر با سابقه در شیفت شب

## تنظیمات اولویت‌بندی تخصص

### فعال‌سازی
- `EnableSpecialtyPriorityInShifts`: فعال/غیرفعال کردن اولویت‌بندی تخصص در شیفت‌ها
- `SpecialtyPriorityWeight`: وزن اولویت‌بندی تخصص

## تنظیمات تعادل جنسیتی برای هر نوع شیفت

### فعال‌سازی
- `EnableGenderBalancePerShiftType`: فعال/غیرفعال کردن تعادل جنسیتی برای هر نوع شیفت
- `GenderBalancePerShiftWeight`: وزن تعادل جنسیتی برای هر نوع شیفت

## تنظیمات حداقل/حداکثر شیفت برای هر نوع شیفت

### فعال‌سازی
- `EnforceShiftTypeLimits`: اعمال محدودیت‌های نوع شیفت

### محدودیت‌های شیفت صبح
- `MinMorningShiftsPerMonth`: حداقل شیفت صبح ماهانه
- `MaxMorningShiftsPerMonth`: حداکثر شیفت صبح ماهانه

### محدودیت‌های شیفت عصر
- `MinEveningShiftsPerMonth`: حداقل شیفت عصر ماهانه
- `MaxEveningShiftsPerMonth`: حداکثر شیفت عصر ماهانه

### محدودیت‌های شیفت شب
- `MinNightShiftsPerMonth`: حداقل شیفت شب ماهانه
- `MaxNightShiftsPerMonth`: حداکثر شیفت شب ماهانه

## تنظیمات مسئول شیفت برای هر نوع شیفت

### الزام حضور مسئول
- `RequireManagerForMorningShift`: الزام حضور مسئول در شیفت صبح
- `RequireManagerForEveningShift`: الزام حضور مسئول در شیفت عصر
- `RequireManagerForNightShift`: الزام حضور مسئول در شیفت شب
- `ShiftManagerRequirementWeight`: وزن الزام حضور مسئول در شیفت‌ها

**نکته مهم**: این تنظیمات از فیلد `CanBeShiftManager` در مدل `User` استفاده می‌کند. اگر این فیلد برای کاربری `true` باشد، آن کاربر می‌تواند مسئول شیفت باشد.

### نحوه عملکرد
- اگر برای شیفتی الزام مسئول فعال باشد، الگوریتم اطمینان حاصل می‌کند که حداقل یک کاربر با `CanBeShiftManager = true` در آن شیفت حضور داشته باشد
- اگر الزام مسئول برای شیفتی فعال نباشد، همه کاربران می‌توانند در آن شیفت حضور داشته باشند
- کاربران مسئول اولویت بالاتری برای انتساب به شیفت‌های مورد نیاز دارند

## مثال‌های کاربردی

### مثال 1: دپارتمان شب‌دوست
```json
{
  "EnforceMinimumShiftsForRotatingStaff": true,
  "MinNightShiftsForThreeShiftRotation": 4,
  "EnableNightShiftPreference": true,
  "NightShiftPreferenceType": 0,
  "NightShiftPreferenceWeight": 2.5,
  "RequireExperiencedManagerForNightShift": true,
  "MinExperienceYearsForNightShiftManager": 3,
  "NightShiftManagerRequirementWeight": 3.0,
  "AllowCurrentMonthScheduling": false,
  "AllowMonthlyRescheduleWithAutoDelete": false
}
```

### مثال 2: دپارتمان شب‌گریز
```json
{
  "EnforceMinimumShiftsForRotatingStaff": true,
  "MinNightShiftsForThreeShiftRotation": 2,
  "EnableNightShiftPreference": true,
  "NightShiftPreferenceType": 1,
  "NightShiftPreferenceWeight": 2.0,
  "MaxNightShiftsPerMonth": 6
}
```

### مثال 3: دپارتمان با اولویت تخصص
```json
{
  "EnableSpecialtyPriorityInShifts": true,
  "SpecialtyPriorityWeight": 1.5,
  "EnableGenderBalancePerShiftType": true,
  "GenderBalancePerShiftWeight": 1.0
}
```

### مثال 4: دپارتمان با الزام مسئول در همه شیفت‌ها
```json
{
  "RequireManagerForMorningShift": true,
  "RequireManagerForEveningShift": true,
  "RequireManagerForNightShift": true,
  "ShiftManagerRequirementWeight": 2.0
}
```

### مثال 5: دپارتمان با الزام مسئول فقط در شیفت شب
```json
{
  "RequireManagerForNightShift": true,
  "ShiftManagerRequirementWeight": 1.5,
  "RequireExperiencedManagerForNightShift": true,
  "MinExperienceYearsForNightShiftManager": 2,
  "NightShiftManagerRequirementWeight": 2.5
}
```

### مثال 6: دپارتمان گریزان از اضافه کار با شیب تند
```json
{
  "EnableOvertimeDistributionBySeniority": true,
  "OvertimePreferenceType": 1,
  "OvertimeSeniorityDistributionSlope": 2.0,
  "OvertimeDistributionWeight": 2.5
}
```

## نکات مهم

1. **اولویت تنظیمات**: تنظیمات دپارتمان بر تنظیمات سراسری اولویت دارد
2. **اعتبارسنجی**: سیستم به طور خودکار اعتبارسنجی می‌کند که حداقل شیفت بیشتر از حداکثر نباشد
3. **وزن‌ها**: تمام وزن‌ها باید نامنفی باشند
4. **سازگاری**: تنظیمات جدید با الگوریتم‌های موجود سازگار است
5. **مسئول شیفت**: فیلد `CanBeShiftManager` در مدل `User` تعیین می‌کند که کدام کاربران می‌توانند مسئول شیفت باشند
6. **الزام مسئول**: اگر برای شیفتی الزام مسئول فعال باشد، حداقل یک کاربر با `CanBeShiftManager = true` باید در آن شیفت حضور داشته باشد

## وضعیت چیدمان پرسنل دپارتمان (StaffingMode)

فیلد `StaffingMode` نحوه تخصیص و نیازمندی‌های نیروی انسانی در دپارتمان را تعیین می‌کند:

| مقدار عددی | عنوان | توضیح و کاربرد |
|:---:|:---:|---|
| `0` | **Simple (ساده)** | حالت پایه بدون قید سطح یا نقش اختصاصی |
| `1` | **LevelBased (سطح‌بندی)** | سیستم سطح‌بندی پرسنل (مانند اورژانس اطفال با سطوح ۱ و ۲) |
| `2` | **ResponsibilityBased (مسئولیت‌محور)** | سیستم چندنقشی بخش‌ها (مانند اتاق عمل با نقش‌های اسکراب، سیرکولر و ...) |
| `3` | **Hybrid (ترکیبی)** | ترکیب هم‌زمان سطح‌بندی و مسئولیت‌های تخصصی |

### مدیریت نقش‌های بخش و ماتریس پرسنل (DepartmentResponsibility)

- ایجاد نقش جدید: `POST /api/DepartmentResponsibility` (پشتیبانی از `isDefault`، `priority` و `isOptional` برای نقش‌هایی که در صورت نبود نیروی واجد شرایط اختیاری هستند)
- ایجاد سریع ۵ نقش استاندارد اتاق عمل (سیرکولر، اسکراب ۱، اسکراب ۲، اد، وینیست):  
  `POST /api/DepartmentResponsibility/seed-operating-room/{departmentId}`
- دریافت لیست نقش‌های بخش: `GET /api/DepartmentResponsibility/by-department/{departmentId}`
- دریافت ماتریس پرسنل-نقش‌ها: `GET /api/DepartmentResponsibility/staff-matrix/{departmentId}`
- انتساب دسته‌جمعی پرسنل به نقش‌ها: `POST /api/DepartmentResponsibility/batch-assign`

### تنظیم نیازمندی شیفت بر اساس نقش (ShiftRequiredResponsibility)

- ثبت نیازمندی نقش برای شیفت (پشتیبانی از تفکیک زن/مرد، کل و روزهای تعطیل):  
  `POST /api/ShiftRequiredResponsibility`  
  *(نکته: رکوردهای ثبت‌شده به صورت خودکار و مستقیم در جدول مرجع `ShiftRequiredSpecialties` ذخیره می‌شوند و مجموع ظرفیت این نقش‌ها ظرفیت رسمی شیفت را تشکیل می‌دهد. برای نقش‌هایی که در `DepartmentResponsibility` با `isOptional = true` تعریف شده‌اند، در روزهای نبود نیروی واجد شرایط، ظرفیت همان روز به‌صورت خودکار کاهش می‌یابد و به‌جای خطای توقف، هشدار غیربحرانی ثبت می‌شود).*
- دریافت نیازمندی‌های نقش یک شیفت:  
  `GET /api/ShiftRequiredResponsibility/by-shift/{shiftId}`

## API Endpoints

### دریافت تنظیمات
```
GET /api/DepartmentSchedulingSettings
```

### ایجاد تنظیمات جدید
```
POST /api/DepartmentSchedulingSettings
```

### ویرایش تنظیمات
```
PUT /api/DepartmentSchedulingSettings/{id}
```

### حذف تنظیمات
```
DELETE /api/DepartmentSchedulingSettings/{id}
```

## پشتیبانی

برای سوالات و پشتیبانی، با تیم توسعه تماس بگیرید.
