using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class CertificateCreemTestCheckout : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CreemCheckoutId",
                schema: "certificates",
                table: "Orders",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreemCheckoutUrl",
                schema: "certificates",
                table: "Orders",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreemProductId",
                schema: "certificates",
                table: "Orders",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CreemTransactionId",
                schema: "certificates",
                table: "Orders",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "NextProviderCheckUtc",
                schema: "certificates",
                table: "Orders",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CreemCheckoutId",
                schema: "certificates",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "CreemCheckoutUrl",
                schema: "certificates",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "CreemProductId",
                schema: "certificates",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "CreemTransactionId",
                schema: "certificates",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "NextProviderCheckUtc",
                schema: "certificates",
                table: "Orders");
        }
    }
}
