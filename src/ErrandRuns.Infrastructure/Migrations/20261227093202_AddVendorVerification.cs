using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErrandRuns.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddVendorVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Legacy announcements did not store a dispatch ID on notification copies. Only
            // recover an isolated batch whose count, recipients, and content all agree.
            migrationBuilder.Sql("""
                UPDATE dispatch
                SET [Title] = copies.[Title], [Body] = copies.[Body],
                    [RecipientUserIdsJson] = CONCAT('[', copies.[Recipients], ']')
                FROM [administration].[AdminDispatches] AS dispatch
                CROSS APPLY (
                    SELECT COUNT(*) AS [Count], COUNT(DISTINCT n.[RecipientId]) AS [DistinctRecipients],
                        MIN(n.[Title] COLLATE Latin1_General_100_BIN2) AS [Title],
                        MAX(n.[Title] COLLATE Latin1_General_100_BIN2) AS [MaxTitle],
                        MIN(n.[Body] COLLATE Latin1_General_100_BIN2) AS [Body],
                        MAX(n.[Body] COLLATE Latin1_General_100_BIN2) AS [MaxBody],
                        STRING_AGG(CONVERT(nvarchar(max), CONCAT('"', n.[RecipientId], '"')), ',')
                            WITHIN GROUP (ORDER BY n.[RecipientId]) AS [Recipients]
                    FROM [notifications].[Notifications] AS n
                    WHERE n.[Type] = 6 AND n.[ErrandId] IS NULL
                        AND n.[CreatedAt] BETWEEN dispatch.[CreatedAt] AND DATEADD(second, 1, dispatch.[CreatedAt])
                ) AS copies
                WHERE dispatch.[Channel] = 1 AND dispatch.[Status] = 3
                    AND dispatch.[Title] IS NULL AND dispatch.[Body] IS NULL AND dispatch.[RecipientUserIdsJson] IS NULL
                    AND dispatch.[RecipientCount] BETWEEN 1 AND 50
                    AND copies.[Count] = dispatch.[RecipientCount] AND copies.[DistinctRecipients] = copies.[Count]
                    AND copies.[Title] = copies.[MaxTitle] AND copies.[Body] = copies.[MaxBody]
                    AND NOT EXISTS (
                        SELECT 1 FROM [administration].[AdminDispatches] AS other
                        WHERE other.[Id] <> dispatch.[Id] AND other.[Channel] = 1
                            AND other.[CreatedAt] BETWEEN DATEADD(second, -1, dispatch.[CreatedAt])
                                AND DATEADD(second, 1, dispatch.[CreatedAt])
                    );
                """);

            migrationBuilder.CreateTable(
                name: "VendorVerifications",
                schema: "marketplace",
                columns: table => new
                {
                    VendorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubmissionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    LegalBusinessName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    RegistrationNumber = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Document = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    DocumentContentType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    SubmittedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ReviewedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ReviewReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    Revision = table.Column<Guid>(type: "uniqueidentifier", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorVerifications", x => x.VendorId);
                    table.ForeignKey(
                        name: "FK_VendorVerifications_Vendors_VendorId",
                        column: x => x.VendorId,
                        principalSchema: "marketplace",
                        principalTable: "Vendors",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorVerifications_Status_SubmittedAt",
                schema: "marketplace",
                table: "VendorVerifications",
                columns: new[] { "Status", "SubmittedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorVerifications",
                schema: "marketplace");
        }
    }
}
