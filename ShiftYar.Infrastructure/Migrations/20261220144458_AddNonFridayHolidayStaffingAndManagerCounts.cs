using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftYar.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddNonFridayHolidayStaffingAndManagerCounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "HolidayManagerMinLevel1Count",
                table: "Shifts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "HolidayManagerRequiredCount",
                table: "Shifts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayManagerMinLevel1Count",
                table: "Shifts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayManagerRequiredCount",
                table: "Shifts",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayOnCallFemaleCount",
                table: "ShiftRequiredSpecialties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayOnCallMaleCount",
                table: "ShiftRequiredSpecialties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayOnCallTottalCount",
                table: "ShiftRequiredSpecialties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayRequiredFemaleCount",
                table: "ShiftRequiredSpecialties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayRequiredMaleCount",
                table: "ShiftRequiredSpecialties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayRequiredTottalCount",
                table: "ShiftRequiredSpecialties",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayRequiredFemaleCount",
                table: "ShiftRequiredResponsibilities",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayRequiredMaleCount",
                table: "ShiftRequiredResponsibilities",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "NonFridayHolidayRequiredTotalCount",
                table: "ShiftRequiredResponsibilities",
                type: "int",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HolidayManagerMinLevel1Count",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "HolidayManagerRequiredCount",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayManagerMinLevel1Count",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayManagerRequiredCount",
                table: "Shifts");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayOnCallFemaleCount",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayOnCallMaleCount",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayOnCallTottalCount",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayRequiredFemaleCount",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayRequiredMaleCount",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayRequiredTottalCount",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayRequiredFemaleCount",
                table: "ShiftRequiredResponsibilities");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayRequiredMaleCount",
                table: "ShiftRequiredResponsibilities");

            migrationBuilder.DropColumn(
                name: "NonFridayHolidayRequiredTotalCount",
                table: "ShiftRequiredResponsibilities");
        }
    }
}
