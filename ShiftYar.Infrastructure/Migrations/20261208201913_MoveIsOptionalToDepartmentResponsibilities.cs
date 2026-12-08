using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShiftYar.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class MoveIsOptionalToDepartmentResponsibilities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsOptional",
                table: "ShiftRequiredSpecialties");

            migrationBuilder.DropColumn(
                name: "IsOptional",
                table: "ShiftRequiredResponsibilities");

            migrationBuilder.AddColumn<bool>(
                name: "IsOptional",
                table: "DepartmentResponsibilities",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsOptional",
                table: "DepartmentResponsibilities");

            migrationBuilder.AddColumn<bool>(
                name: "IsOptional",
                table: "ShiftRequiredSpecialties",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "IsOptional",
                table: "ShiftRequiredResponsibilities",
                type: "bit",
                nullable: false,
                defaultValue: false);
        }
    }
}
