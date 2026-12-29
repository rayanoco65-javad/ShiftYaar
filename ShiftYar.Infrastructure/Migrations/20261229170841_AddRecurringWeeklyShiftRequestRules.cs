using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftYar.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRecurringWeeklyShiftRequestRules : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "EffectiveEndDate",
                table: "ShiftRequests",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "EffectiveStartDate",
                table: "ShiftRequests",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "EvenDayPattern",
                table: "ShiftRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsMandatoryRule",
                table: "ShiftRequests",
                type: "bit",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "OddDayPattern",
                table: "ShiftRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TargetPattern",
                table: "ShiftRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WeekdaysMask",
                table: "ShiftRequests",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "EffectiveEndDate",
                table: "ShiftRequests");

            migrationBuilder.DropColumn(
                name: "EffectiveStartDate",
                table: "ShiftRequests");

            migrationBuilder.DropColumn(
                name: "EvenDayPattern",
                table: "ShiftRequests");

            migrationBuilder.DropColumn(
                name: "IsMandatoryRule",
                table: "ShiftRequests");

            migrationBuilder.DropColumn(
                name: "OddDayPattern",
                table: "ShiftRequests");

            migrationBuilder.DropColumn(
                name: "TargetPattern",
                table: "ShiftRequests");

            migrationBuilder.DropColumn(
                name: "WeekdaysMask",
                table: "ShiftRequests");
        }
    }
}
