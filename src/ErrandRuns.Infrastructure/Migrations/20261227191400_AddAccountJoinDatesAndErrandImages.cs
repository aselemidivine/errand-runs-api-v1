using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErrandRuns.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountJoinDatesAndErrandImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "JoinedAt",
                schema: "identity",
                table: "Users",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "JoinedAtIsEstimated",
                schema: "identity",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // Older accounts have no signup timestamp. Use the earliest surviving evidence of an account.
            migrationBuilder.Sql("""
                WITH Activity AS (
                    SELECT [UserId], [CreatedAt] AS [OccurredAt] FROM [identity].[AccountSessions]
                    UNION ALL SELECT [UserId], [CreatedAt] FROM [identity].[LoginChallenges]
                    UNION ALL SELECT [UserId], [SentAt] FROM [identity].[PhoneVerificationChallenges]
                    UNION ALL SELECT [OwnerId], [CreatedAt] FROM [marketplace].[Vendors]
                    UNION ALL SELECT [RunnerId], [SubmittedAt] FROM [runners].[RunnerVerifications] WHERE [SubmittedAt] IS NOT NULL
                    UNION ALL SELECT [CustomerId], [CreatedAt] FROM [app].[Errands]
                ), FirstSeen AS (
                    SELECT [UserId], MIN([OccurredAt]) AS [OccurredAt]
                    FROM Activity GROUP BY [UserId]
                )
                UPDATE account SET [JoinedAt] = activity.[OccurredAt], [JoinedAtIsEstimated] = 1
                FROM [identity].[Users] AS account
                INNER JOIN FirstSeen AS activity ON account.[Id] = activity.[UserId]
                WHERE account.[JoinedAt] IS NULL;
                """);

            migrationBuilder.CreateTable(
                name: "ErrandImages",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ErrandId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Data = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ErrandImages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_ErrandImages_Errands_ErrandId",
                        column: x => x.ErrandId,
                        principalSchema: "app",
                        principalTable: "Errands",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Users_JoinedAt_Id",
                schema: "identity",
                table: "Users",
                columns: new[] { "JoinedAt", "Id" },
                descending: new[] { true, false });

            migrationBuilder.CreateIndex(
                name: "IX_ErrandImages_ErrandId_CreatedAt",
                schema: "app",
                table: "ErrandImages",
                columns: new[] { "ErrandId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ErrandImages",
                schema: "app");

            migrationBuilder.DropIndex(
                name: "IX_Users_JoinedAt_Id",
                schema: "identity",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "JoinedAt",
                schema: "identity",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "JoinedAtIsEstimated",
                schema: "identity",
                table: "Users");
        }
    }
}
