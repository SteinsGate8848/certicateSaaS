using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class CertificateIssuance : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CompletedRows",
                schema: "certificates",
                table: "RosterOperations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Guid[]>(
                name: "PublishedFileIds",
                schema: "certificates",
                table: "RosterOperations",
                type: "uuid[]",
                nullable: false,
                defaultValue: Array.Empty<Guid>());

            migrationBuilder.AddColumn<string>(
                name: "ReceiptJson",
                schema: "certificates",
                table: "RosterOperations",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TotalRows",
                schema: "certificates",
                table: "RosterOperations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "Orders",
                schema: "certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    QuoteId = table.Column<Guid>(type: "uuid", nullable: false),
                    ValidationId = table.Column<Guid>(type: "uuid", nullable: false),
                    RequestedBy = table.Column<Guid>(type: "uuid", nullable: false),
                    Currency = table.Column<string>(type: "text", nullable: false),
                    UnitAmountMinor = table.Column<int>(type: "integer", nullable: false),
                    QuotedAmountMinor = table.Column<int>(type: "integer", nullable: false),
                    SettledAmountMinor = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<string>(type: "text", nullable: false),
                    DeadlineUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PaymentEventId = table.Column<Guid>(type: "uuid", nullable: true),
                    ProviderReceipt = table.Column<string>(type: "text", nullable: true),
                    LatestJobId = table.Column<Guid>(type: "uuid", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Orders", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Orders_Batches_BatchId",
                        column: x => x.BatchId,
                        principalSchema: "certificates",
                        principalTable: "Batches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_Orders_RosterOperations_QuoteId",
                        column: x => x.QuoteId,
                        principalSchema: "certificates",
                        principalTable: "RosterOperations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "OrderLines",
                schema: "certificates",
                columns: table => new
                {
                    OrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    Billable = table.Column<bool>(type: "boolean", nullable: false),
                    LastAttemptId = table.Column<Guid>(type: "uuid", nullable: true),
                    ReservedFileId = table.Column<Guid>(type: "uuid", nullable: true),
                    PdfFileId = table.Column<Guid>(type: "uuid", nullable: true),
                    ErrorCode = table.Column<string>(type: "text", nullable: true),
                    TenantId = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderLines", x => new { x.OrderId, x.Number });
                    table.ForeignKey(
                        name: "FK_OrderLines_Orders_OrderId",
                        column: x => x.OrderId,
                        principalSchema: "certificates",
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderLines_BatchId_Number",
                schema: "certificates",
                table: "OrderLines",
                columns: new[] { "BatchId", "Number", "TenantId" },
                unique: true,
                filter: "\"Billable\" AND \"PdfFileId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_BatchId",
                schema: "certificates",
                table: "Orders",
                column: "BatchId");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_QuoteId",
                schema: "certificates",
                table: "Orders",
                columns: new[] { "QuoteId", "TenantId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Orders_Status_DeadlineUtc",
                schema: "certificates",
                table: "Orders",
                columns: new[] { "Status", "DeadlineUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderLines",
                schema: "certificates");

            migrationBuilder.DropTable(
                name: "Orders",
                schema: "certificates");

            migrationBuilder.DropColumn(
                name: "CompletedRows",
                schema: "certificates",
                table: "RosterOperations");

            migrationBuilder.DropColumn(
                name: "PublishedFileIds",
                schema: "certificates",
                table: "RosterOperations");

            migrationBuilder.DropColumn(
                name: "ReceiptJson",
                schema: "certificates",
                table: "RosterOperations");

            migrationBuilder.DropColumn(
                name: "TotalRows",
                schema: "certificates",
                table: "RosterOperations");
        }
    }
}
