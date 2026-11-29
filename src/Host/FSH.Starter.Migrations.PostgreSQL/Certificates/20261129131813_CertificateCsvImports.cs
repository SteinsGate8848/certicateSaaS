using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class CertificateCsvImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "HasIssuedCertificates",
                schema: "certificates",
                table: "Batches",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "LockedOrderId",
                schema: "certificates",
                table: "Batches",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Imports",
                schema: "certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    JobId = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    FileAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                    ExpectedDataRevision = table.Column<int>(type: "integer", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    Status = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntilUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    RecordCount = table.Column<int>(type: "integer", nullable: false),
                    ErrorCode = table.Column<string>(type: "text", nullable: true),
                    RecordsJson = table.Column<string>(type: "jsonb", nullable: true),
                    ColumnsJson = table.Column<string>(type: "jsonb", nullable: true),
                    SamplesJson = table.Column<string>(type: "jsonb", nullable: true),
                    SourceLines = table.Column<int[]>(type: "integer[]", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Imports", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Imports_Batches_BatchId",
                        column: x => x.BatchId,
                        principalSchema: "certificates",
                        principalTable: "Batches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Imports_BatchId",
                schema: "certificates",
                table: "Imports",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Imports_JobId",
                schema: "certificates",
                table: "Imports",
                columns: new[] { "JobId", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Imports_TenantId_IdempotencyKey",
                schema: "certificates",
                table: "Imports",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Imports_TenantId_Status_LeaseUntilUtc",
                schema: "certificates",
                table: "Imports",
                columns: new[] { "TenantId", "Status", "LeaseUntilUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Imports",
                schema: "certificates");

            migrationBuilder.DropColumn(
                name: "HasIssuedCertificates",
                schema: "certificates",
                table: "Batches");

            migrationBuilder.DropColumn(
                name: "LockedOrderId",
                schema: "certificates",
                table: "Batches");
        }
    }
}
