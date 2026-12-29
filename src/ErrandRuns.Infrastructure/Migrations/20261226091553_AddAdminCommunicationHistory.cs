using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ErrandRuns.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddAdminCommunicationHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AdminDispatches",
                schema: "administration",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ActorId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Channel = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: true),
                    Body = table.Column<string>(type: "nvarchar(max)", maxLength: 5000, nullable: true),
                    RecipientUserIdsJson = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    RecipientCount = table.Column<int>(type: "int", nullable: true),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    UpdatedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AdminDispatches", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AdminDispatches_Channel_CreatedAt",
                schema: "administration",
                table: "AdminDispatches",
                columns: new[] { "Channel", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_AdminDispatches_CreatedAt",
                schema: "administration",
                table: "AdminDispatches",
                column: "CreatedAt");

            migrationBuilder.CreateIndex(
                name: "IX_Errands_RunnerId_Status",
                schema: "app",
                table: "Errands",
                columns: new[] { "RunnerId", "Status" });

            migrationBuilder.Sql("""
                INSERT INTO [administration].[AdminDispatches]
                    ([Id], [ActorId], [Channel], [Status], [RecipientCount], [CreatedAt], [UpdatedAt])
                SELECT started.[Id], started.[ActorId],
                    CASE WHEN started.[Action] = 'communication.email.requested' THEN 0 ELSE 1 END,
                    CASE WHEN started.[Action] = 'communication.announcement.sent' THEN 3
                         WHEN outcome.[Action] = 'communication.email.accepted' THEN 1
                         WHEN outcome.[Action] = 'communication.email.unconfirmed' THEN 2 ELSE 0 END,
                    TRY_CONVERT(int, REPLACE(REPLACE(started.[Summary], 'Recipients: ', ''), '.', '')),
                    started.[OccurredAt], COALESCE(outcome.[OccurredAt], started.[OccurredAt])
                FROM [administration].[AdminAuditEvents] AS started
                OUTER APPLY (
                    SELECT TOP (1) finished.[Action], finished.[OccurredAt]
                    FROM [administration].[AdminAuditEvents] AS finished
                    WHERE started.[Action] = 'communication.email.requested'
                        AND finished.[ResourceId] = started.[ResourceId]
                        AND finished.[ActorId] = started.[ActorId]
                        AND finished.[ResourceType] = 'communication'
                        AND finished.[Action] IN ('communication.email.accepted', 'communication.email.unconfirmed')
                    ORDER BY finished.[OccurredAt] DESC, finished.[Id] DESC
                ) AS outcome
                WHERE started.[ResourceType] = 'communication'
                    AND started.[Action] IN ('communication.email.requested', 'communication.announcement.sent');
                """);

            // Runner status values 3 and 5 are Available and Busy. Errand statuses 6–11
            // represent accepted work through confirmation. Status 14 is Disputed.
            migrationBuilder.Sql("""
                UPDATE runner SET [Status] = 3
                FROM [runners].[RunnerProfiles] AS runner
                WHERE runner.[Status] = 5
                    AND NOT EXISTS (
                        SELECT 1 FROM [app].[Errands] AS errand
                        WHERE errand.[RunnerId] = runner.[UserId]
                            AND (errand.[Status] IN (6, 7, 8, 9, 10, 11)
                                OR (errand.[Status] = 14 AND EXISTS (
                                    SELECT 1 FROM [support].[ErrandDisputes] AS dispute
                                    WHERE dispute.[ErrandId] = errand.[Id] AND dispute.[Status] = 0
                                        AND dispute.[PreviousErrandStatus] IN (6, 7, 8, 9, 10, 11)))))
                ;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Errands_RunnerId_Status",
                schema: "app",
                table: "Errands");
            migrationBuilder.DropTable(
                name: "AdminDispatches",
                schema: "administration");
        }
    }
}
