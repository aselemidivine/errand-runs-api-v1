using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErrandRuns.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddRunnerSpecialtiesAndDynamicPricing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PackageKind",
                schema: "app",
                table: "Errands",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<decimal>(
                name: "PackageWeightKg",
                schema: "app",
                table: "Errands",
                type: "decimal(8,2)",
                precision: 8,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateTable(
                name: "RunnerSpecializations",
                schema: "runners",
                columns: table => new
                {
                    RunnerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Specialty = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RunnerSpecializations", x => new { x.RunnerId, x.Specialty });
                    table.ForeignKey(
                        name: "FK_RunnerSpecializations_RunnerProfiles_RunnerId",
                        column: x => x.RunnerId,
                        principalSchema: "runners",
                        principalTable: "RunnerProfiles",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RunnerSpecializations_Specialty",
                schema: "runners",
                table: "RunnerSpecializations",
                column: "Specialty");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RunnerSpecializations",
                schema: "runners");

            migrationBuilder.DropColumn(
                name: "PackageKind",
                schema: "app",
                table: "Errands");

            migrationBuilder.DropColumn(
                name: "PackageWeightKg",
                schema: "app",
                table: "Errands");
        }
    }
}
