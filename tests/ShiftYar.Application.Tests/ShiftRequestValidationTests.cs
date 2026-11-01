using System;
using System.Collections.Generic;
using System.Reflection;
using ShiftYar.Application.Common.Utilities;
using ShiftYar.Application.Features.ShiftRequestModel.Services;
using ShiftYar.Domain.Entities.ShiftModel;
using ShiftYar.Domain.Entities.ShiftRequestModel;
using ShiftYar.Domain.Entities.UserModel;
using ShiftYar.Domain.Enums.ShiftModel;
using ShiftYar.Domain.Enums.ShiftRequestModel;
using Xunit;

namespace ShiftYar.Application.Tests;

public class ShiftRequestValidationTests
{
    [Fact]
    public void FixedMorningUser_RequestingNight_IsAllowedWhenCapacityAllows()
    {
        // طبق قاعده سامانه، درخواست حضور تایید شده سوپروایزر یا ثبت درخواست حضور پرسنل،
        // بر وضعیت نوبت‌کاری ثابت (FixedShift) اولویت دارد.
        var user = new User
        {
            Id = 34,
            FullName = "سمانه نظری",
            ShiftType = ShiftEnums.ShiftTypes.FixedShift,
            ShiftSubType = ShiftEnums.ShiftSubTypes.FixedMorning
        };

        var method = typeof(ShiftRequestService).GetMethod(
            "ValidateShiftRequestUserEligibility",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var result = (string?)method.Invoke(null, new object?[]
        {
            user,
            RequestAction.RequestToBeOnShift,
            RequestType.SpecificShift,
            ShiftEnums.ShiftLabel.Night,
            new DateTime(2026, 11, 5),
            null
        });

        // نباید به دلیل فیکس بودن رد شود
        Assert.Null(result);
    }

    [Fact]
    public void UserWithoutNightPermission_RequestingNight_IsAllowedWhenCapacityAllows()
    {
        // پرسنل حتی بدون مجوز پیش‌فرض شب، در صورت ثبت یا تایید درخواست شیفت توسط سوپروایزر،
        // درخواستشان معتبر است و نباید رد شود.
        var user = new User
        {
            Id = 10,
            FullName = "علی رضایی",
            ShiftType = ShiftEnums.ShiftTypes.RotatingShift,
            ShiftSubType = ShiftEnums.ShiftSubTypes.TwoShifts,
            AllowedShiftPermissions = ShiftEnums.UserShiftPermission.Morning | ShiftEnums.UserShiftPermission.Evening
        };

        var method = typeof(ShiftRequestService).GetMethod(
            "ValidateShiftRequestUserEligibility",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var result = (string?)method.Invoke(null, new object?[]
        {
            user,
            RequestAction.RequestToBeOnShift,
            RequestType.SpecificShift,
            ShiftEnums.ShiftLabel.Night,
            new DateTime(2026, 11, 5),
            null
        });

        // نباید به دلیل مجوزهای پیش‌فرض رد شود
        Assert.Null(result);
    }

    [Fact]
    public void UserWithWeeklyAlternating_RequestingMismatchedShift_IsAllowedWhenCapacityAllows()
    {
        // ثبت درخواست اختصاصی برای یک شیفت در هفته مخالف تناوب مجاز است
        var user = new User
        {
            Id = 37,
            FullName = "مهناز رشنویی",
            ShiftType = ShiftEnums.ShiftTypes.RotatingShift,
            ShiftSubType = ShiftEnums.ShiftSubTypes.ThreeShifts,
            AllowedShiftPermissions = ShiftEnums.UserShiftPermission.Morning | ShiftEnums.UserShiftPermission.Evening | ShiftEnums.UserShiftPermission.Night
        };

        var requestDate = new DateTime(2026, 11, 5); // 1405/08/14 (Week 2 of Aban)
        (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift) alternatingInfo = (true, ShiftEnums.ShiftLabel.Morning);

        var method = typeof(ShiftRequestService).GetMethod(
            "ValidateShiftRequestUserEligibility",
            BindingFlags.NonPublic | BindingFlags.Static);
        Assert.NotNull(method);

        var result = (string?)method.Invoke(null, new object?[]
        {
            user,
            RequestAction.RequestToBeOnShift,
            RequestType.SpecificShift,
            ShiftEnums.ShiftLabel.Evening,
            requestDate,
            alternatingInfo
        });

        // نباید رد شود؛ درخواست شیفت به منزله درخواست خاص یا استثنا است
        Assert.Null(result);
    }

    [Fact]
    public void ValidateDailyShiftCoverage_DetectsMorningDeficitWhenUserLockedToNight()
    {
        var date = new DateTime(2026, 11, 5); // 1405/08/14
        var users = new List<User>();
        for (var i = 1; i <= 8; i++)
        {
            users.Add(new User
            {
                Id = i,
                FullName = $"کاربر {i}",
                IsActive = true,
                ShiftType = ShiftEnums.ShiftTypes.RotatingShift,
                ShiftSubType = ShiftEnums.ShiftSubTypes.ThreeShifts,
                AllowedShiftPermissions = ShiftEnums.UserShiftPermission.Morning | ShiftEnums.UserShiftPermission.Evening | ShiftEnums.UserShiftPermission.Night
            });
        }

        var leaves = new List<ShiftRequest>
        {
            new() { UserId = 1, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 2, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 3, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
        };

        var error = ApprovedLeaveCapacityValidator.ValidateDailyShiftCoverage(
            morningDemand: 6,
            eveningDemand: 5,
            nightDemand: 1,
            yesterdayNightDemand: 0,
            departmentUsers: users,
            requestDate: date,
            maxShiftsPerDay: 2,
            approvedRequestsOnDate: leaves);

        Assert.NotNull(error);
        Assert.Contains("شیفت صبح", error);
        Assert.Contains("۵ نفر", error);
        Assert.Contains("۶ نفر", error);
    }

    [Fact]
    public void ValidateDailyShiftCoverage_DetectsCombinedMorningEveningDeficit()
    {
        var date = new DateTime(2026, 11, 5); // 1405/08/14
        // 12 پرسنل، 3 مرخصی، 1 استراحت شب قبل، 1 کاربر قفل شب، 1 کاربر قفل عصر (بدون لانگ)، 6 کاربر باقیمانده که فقط 3 نفر مجوز لانگ دارند
        // مجموع اسلات‌های قابل پوشش صبح و عصر = 7 نفر + 3 لانگ = 10 شیفت
        // در حالی که نیاز صبح (6) + عصر (5) = 11 شیفت است -> کسری قطعی ۱ نفر
        var users = new List<User>();
        for (var i = 1; i <= 12; i++)
        {
            users.Add(new User
            {
                Id = i,
                FullName = $"کاربر {i}",
                IsActive = true,
                ShiftType = ShiftEnums.ShiftTypes.RotatingShift,
                ShiftSubType = ShiftEnums.ShiftSubTypes.ThreeShifts,
                AllowedShiftPermissions = (i == 4 || i == 5 || i == 6)
                    ? ShiftEnums.UserShiftPermission.Morning | ShiftEnums.UserShiftPermission.Evening | ShiftEnums.UserShiftPermission.MorningEveningSameDay
                    : ShiftEnums.UserShiftPermission.Morning | ShiftEnums.UserShiftPermission.Evening | ShiftEnums.UserShiftPermission.Night
            });
        }

        var approved = new List<ShiftRequest>
        {
            // 3 مرخصی کامل
            new() { UserId = 1, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 2, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 3, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            // 1 کاربر روی شب امروز
            new() { UserId = 7, RequestDate = date, RequestAction = RequestAction.RequestToBeOnShift, RequestType = RequestType.SpecificShift, ShiftLabel = ShiftEnums.ShiftLabel.Night, Status = RequestStatus.Approved },
            // 1 کاربر روی عصر امروز (تک‌شیفت)
            new() { UserId = 8, RequestDate = date, RequestAction = RequestAction.RequestToBeOnShift, RequestType = RequestType.SpecificShift, ShiftLabel = ShiftEnums.ShiftLabel.Evening, Status = RequestStatus.Approved },
        };

        var yesterdayNight = new List<ShiftRequest>
        {
            // 1 استراحت اجباری شب قبل
            new() { UserId = 9, RequestDate = date.AddDays(-1), RequestAction = RequestAction.RequestToBeOnShift, RequestType = RequestType.SpecificShift, ShiftLabel = ShiftEnums.ShiftLabel.Night, Status = RequestStatus.Approved }
        };

        var error = ApprovedLeaveCapacityValidator.ValidateDailyShiftCoverage(
            morningDemand: 6,
            eveningDemand: 5,
            nightDemand: 1,
            yesterdayNightDemand: 1,
            departmentUsers: users,
            requestDate: date,
            maxShiftsPerDay: 2,
            approvedRequestsOnDate: approved,
            approvedRequestsYesterday: yesterdayNight);

        Assert.NotNull(error);
        Assert.Contains("مجموع ظرفیت پوشش شیفت‌های صبح و عصر", error);
        Assert.Contains("۱۰ شیفت", error);
        Assert.Contains("۱۱ شیفت", error);
    }
    [Fact]
    public void ValidateDailyShiftCoverage_EnforcesWeeklyAlternating_BlocksApprovalWhenMismatchedUserCannotCoverShift()
    {
        var date = new DateTime(2026, 11, 5); // 1405/08/14 (Week 2 of Aban)
        // 12 پرسنل، 6 پرسنل در دسترس فیزیکی، اما ۱ نفر (کاربر 6) در هفته عصر قرار دارد و تناوب هفتگی دارد
        // در نتیجه تنها 5 نفر واجد شرایط صبح هستند که کمتر از نیاز 6 صبح است
        var users = new List<User>();
        for (var i = 1; i <= 12; i++)
        {
            users.Add(new User
            {
                Id = i,
                FullName = $"کاربر {i}",
                IsActive = true,
                ShiftType = ShiftEnums.ShiftTypes.RotatingShift,
                ShiftSubType = ShiftEnums.ShiftSubTypes.ThreeShifts,
                AllowedShiftPermissions = ShiftEnums.UserShiftPermission.Morning | ShiftEnums.UserShiftPermission.Evening | ShiftEnums.UserShiftPermission.Night
            });
        }

        var leaves = new List<ShiftRequest>
        {
            new() { UserId = 1, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 2, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 3, RequestDate = date, RequestAction = RequestAction.RequestToBeOffShift, RequestType = RequestType.FullDay, Status = RequestStatus.Approved },
            new() { UserId = 4, RequestDate = date, RequestAction = RequestAction.RequestToBeOnShift, RequestType = RequestType.SpecificShift, ShiftLabel = ShiftEnums.ShiftLabel.Night, Status = RequestStatus.Approved },
            new() { UserId = 5, RequestDate = date, RequestAction = RequestAction.RequestToBeOnShift, RequestType = RequestType.SpecificShift, ShiftLabel = ShiftEnums.ShiftLabel.Evening, Status = RequestStatus.Approved },
        };

        var yesterdayNight = new List<ShiftRequest>
        {
            new() { UserId = 12, RequestDate = date.AddDays(-1), RequestAction = RequestAction.RequestToBeOnShift, RequestType = RequestType.SpecificShift, ShiftLabel = ShiftEnums.ShiftLabel.Night, Status = RequestStatus.Approved }
        };

        // کاربر 6 دارای تناوب هفتگی است: هفته اول صبح بوده، پس هفته دوم عصر است
        var alternatingLookup = new Dictionary<int, (bool IsActive, ShiftEnums.ShiftLabel? FirstWeekShift)>
        {
            { 6, (true, ShiftEnums.ShiftLabel.Evening) }
        };

        var error = ApprovedLeaveCapacityValidator.ValidateDailyShiftCoverage(
            morningDemand: 6,
            eveningDemand: 5,
            nightDemand: 1,
            yesterdayNightDemand: 1,
            departmentUsers: users,
            requestDate: date,
            maxShiftsPerDay: 2,
            approvedRequestsOnDate: leaves,
            approvedRequestsYesterday: yesterdayNight,
            userWeeklyAlternatingLookup: alternatingLookup);

        Assert.NotNull(error);
        Assert.Contains("شیفت صبح", error);
        Assert.Contains("۵ نفر", error);
        Assert.Contains("۶ نفر", error);
    }
}
