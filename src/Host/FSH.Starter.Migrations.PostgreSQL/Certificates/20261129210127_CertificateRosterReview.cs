using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class CertificateRosterReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "AcknowledgedWarnings",
                schema: "certificates",
                table: "Imports",
                type: "text[]",
                nullable: false,
                defaultValue: Array.Empty<string>());

            migrationBuilder.AddColumn<string>(
                name: "ConfirmedRulesJson",
                schema: "certificates",
                table: "Imports",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OverridesJson",
                schema: "certificates",
                table: "Imports",
                type: "jsonb",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "RosterOperations",
                schema: "certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ImportId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    Key = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestHash = table.Column<string>(type: "text", nullable: false),
                    RequestJson = table.Column<string>(type: "jsonb", nullable: false),
                    ExpectedRevision = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<string>(type: "text", nullable: false),
                    ResultRevision = table.Column<int>(type: "integer", nullable: true),
                    ResultJson = table.Column<string>(type: "jsonb", nullable: true),
                    ErrorCode = table.Column<string>(type: "text", nullable: true),
                    IssuesJson = table.Column<string>(type: "jsonb", nullable: true),
                    RowGroupsJson = table.Column<string>(type: "jsonb", nullable: true),
                    OverridesJson = table.Column<string>(type: "jsonb", nullable: true),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RosterOperations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_RosterOperations_Imports_ImportId",
                        column: x => x.ImportId,
                        principalSchema: "certificates",
                        principalTable: "Imports",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_RosterOperations_ImportId",
                schema: "certificates",
                table: "RosterOperations",
                column: "ImportId");

            migrationBuilder.CreateIndex(
                name: "IX_RosterOperations_TenantId_Key",
                schema: "certificates",
                table: "RosterOperations",
                columns: new[] { "TenantId", "Key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_RosterOperations_TenantId_Kind_Status",
                schema: "certificates",
                table: "RosterOperations",
                columns: new[] { "TenantId", "Kind", "Status" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "RosterOperations",
                schema: "certificates");

            migrationBuilder.DropColumn(
                name: "AcknowledgedWarnings",
                schema: "certificates",
                table: "Imports");

            migrationBuilder.DropColumn(
                name: "ConfirmedRulesJson",
                schema: "certificates",
                table: "Imports");

            migrationBuilder.DropColumn(
                name: "OverridesJson",
                schema: "certificates",
                table: "Imports");
        }
    }
}
