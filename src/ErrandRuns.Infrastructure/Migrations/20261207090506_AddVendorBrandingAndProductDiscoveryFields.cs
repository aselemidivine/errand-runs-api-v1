using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErrandRuns.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVendorBrandingAndProductDiscoveryFields : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BannerContentType",
                schema: "marketplace",
                table: "Vendors",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "BannerData",
                schema: "marketplace",
                table: "Vendors",
                type: "varbinary(max)",
                maxLength: 5242880,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LogoContentType",
                schema: "marketplace",
                table: "Vendors",
                type: "nvarchar(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "LogoData",
                schema: "marketplace",
                table: "Vendors",
                type: "varbinary(max)",
                maxLength: 5242880,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Department",
                schema: "marketplace",
                table: "VendorProducts",
                type: "nvarchar(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "Other");

            migrationBuilder.AddColumn<int>(
                name: "EtaMaxMinutes",
                schema: "marketplace",
                table: "VendorProducts",
                type: "int",
                nullable: false,
                defaultValue: 45);

            migrationBuilder.AddColumn<int>(
                name: "EtaMinMinutes",
                schema: "marketplace",
                table: "VendorProducts",
                type: "int",
                nullable: false,
                defaultValue: 15);

            migrationBuilder.AddColumn<string>(
                name: "PackageDescription",
                schema: "marketplace",
                table: "VendorProducts",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorProducts_Department_IsAvailable",
                schema: "marketplace",
                table: "VendorProducts",
                columns: new[] { "Department", "IsAvailable" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_VendorProducts_Department_IsAvailable",
                schema: "marketplace",
                table: "VendorProducts");

            migrationBuilder.DropColumn(
                name: "BannerContentType",
                schema: "marketplace",
                table: "Vendors");

            migrationBuilder.DropColumn(
                name: "BannerData",
                schema: "marketplace",
                table: "Vendors");

            migrationBuilder.DropColumn(
                name: "LogoContentType",
                schema: "marketplace",
                table: "Vendors");

            migrationBuilder.DropColumn(
                name: "LogoData",
                schema: "marketplace",
                table: "Vendors");

            migrationBuilder.DropColumn(
                name: "Department",
                schema: "marketplace",
                table: "VendorProducts");

            migrationBuilder.DropColumn(
                name: "EtaMaxMinutes",
                schema: "marketplace",
                table: "VendorProducts");

            migrationBuilder.DropColumn(
                name: "EtaMinMinutes",
                schema: "marketplace",
                table: "VendorProducts");

            migrationBuilder.DropColumn(
                name: "PackageDescription",
                schema: "marketplace",
                table: "VendorProducts");
        }
    }
}
