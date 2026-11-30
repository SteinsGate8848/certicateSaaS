using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class CertificateOrderTracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "HistoryJson",
                schema: "certificates",
                table: "Orders",
                type: "jsonb",
                nullable: false,
                defaultValue: "[]");

            migrationBuilder.AddColumn<DateTime>(
                name: "LastProviderCheckUtc",
                schema: "certificates",
                table: "Orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ProviderUnavailable",
                schema: "certificates",
                table: "Orders",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "HistoryJson",
                schema: "certificates",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LastProviderCheckUtc",
                schema: "certificates",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ProviderUnavailable",
                schema: "certificates",
                table: "Orders");
        }
    }
}
