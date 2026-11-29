using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class InitialCertificates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "certificates");

            migrationBuilder.CreateTable(
                name: "Drafts",
                schema: "certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    Scene = table.Column<string>(type: "jsonb", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Drafts", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "EditJobs",
                schema: "certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DraftId = table.Column<Guid>(type: "uuid", nullable: false),
                    BaseRevision = table.Column<int>(type: "integer", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestHash = table.Column<string>(type: "text", nullable: false),
                    RequestJson = table.Column<string>(type: "text", nullable: false),
                    BaseScene = table.Column<string>(type: "jsonb", nullable: false),
                    Provider = table.Column<string>(type: "text", nullable: false),
                    ModelId = table.Column<string>(type: "text", nullable: false),
                    PromptVersion = table.Column<string>(type: "text", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CandidateId = table.Column<Guid>(type: "uuid", nullable: true),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: true),
                    ErrorJson = table.Column<string>(type: "text", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    PendingReply = table.Column<string>(type: "text", nullable: true),
                    ActualModel = table.Column<string>(type: "text", nullable: true),
                    ProviderRequestId = table.Column<string>(type: "text", nullable: true),
                    TokenUsage = table.Column<string>(type: "text", nullable: true),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EditJobs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EditJobs_Drafts_DraftId",
                        column: x => x.DraftId,
                        principalSchema: "certificates",
                        principalTable: "Drafts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EditJobs_CandidateId",
                schema: "certificates",
                table: "EditJobs",
                columns: new[] { "CandidateId", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EditJobs_DraftId",
                schema: "certificates",
                table: "EditJobs",
                column: "DraftId");

            migrationBuilder.CreateIndex(
                name: "IX_EditJobs_TenantId_CreatedUtc",
                schema: "certificates",
                table: "EditJobs",
                columns: new[] { "TenantId", "CreatedUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_EditJobs_TenantId_IdempotencyKey",
                schema: "certificates",
                table: "EditJobs",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EditJobs",
                schema: "certificates");

            migrationBuilder.DropTable(
                name: "Drafts",
                schema: "certificates");
        }
    }
}
