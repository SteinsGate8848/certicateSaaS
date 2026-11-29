using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace FSH.Starter.Migrations.PostgreSQL.Certificates
{
    /// <inheritdoc />
    public partial class PublishedTemplatesAndGeneration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "BackgroundFileId",
                schema: "certificates",
                table: "EditJobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ImageAttempted",
                schema: "certificates",
                table: "EditJobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ImageModel",
                schema: "certificates",
                table: "EditJobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReferenceStyle",
                schema: "certificates",
                table: "EditJobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "RequestedBy",
                schema: "certificates",
                table: "EditJobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "VisionModel",
                schema: "certificates",
                table: "EditJobs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "FromTemplateVersionId",
                schema: "certificates",
                table: "Drafts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TemplateVersions",
                schema: "certificates",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TemplateId = table.Column<Guid>(type: "uuid", nullable: false),
                    VersionNumber = table.Column<int>(type: "integer", nullable: false),
                    Name = table.Column<string>(type: "character varying(160)", maxLength: 160, nullable: false),
                    Scene = table.Column<string>(type: "jsonb", nullable: false),
                    AssetIds = table.Column<Guid[]>(type: "uuid[]", nullable: false),
                    PublishedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    IdempotencyKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestHash = table.Column<string>(type: "text", nullable: false),
                    TenantId = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TemplateVersions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TemplateVersions_TenantId_IdempotencyKey",
                schema: "certificates",
                table: "TemplateVersions",
                columns: new[] { "TenantId", "IdempotencyKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TemplateVersions_TenantId_TemplateId_VersionNumber",
                schema: "certificates",
                table: "TemplateVersions",
                columns: new[] { "TenantId", "TemplateId", "VersionNumber" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TemplateVersions",
                schema: "certificates");

            migrationBuilder.DropColumn(
                name: "BackgroundFileId",
                schema: "certificates",
                table: "EditJobs");

            migrationBuilder.DropColumn(
                name: "ImageAttempted",
                schema: "certificates",
                table: "EditJobs");

            migrationBuilder.DropColumn(
                name: "ImageModel",
                schema: "certificates",
                table: "EditJobs");

            migrationBuilder.DropColumn(
                name: "ReferenceStyle",
                schema: "certificates",
                table: "EditJobs");

            migrationBuilder.DropColumn(
                name: "RequestedBy",
                schema: "certificates",
                table: "EditJobs");

            migrationBuilder.DropColumn(
                name: "VisionModel",
                schema: "certificates",
                table: "EditJobs");

            migrationBuilder.DropColumn(
                name: "FromTemplateVersionId",
                schema: "certificates",
                table: "Drafts");
        }
    }
}
