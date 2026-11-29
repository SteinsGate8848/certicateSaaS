---
description: 在添加实体或更改数据库架构时，管理 FSH 集中式迁移项目中按模块组织的 EF Core 迁移。添加和应用迁移的标准步骤见 create-migration 技能。
---

按 **`create-migration`** 技能执行迁移的添加、审查和应用。本文补充相关约定与故障排查方法。

## 执行命令前须知
- 所有迁移集中在项目 `src/Host/FSH.Starter.Migrations.PostgreSQL`，**按模块或上下文分目录**（`Catalog/`、`Identity/` 等），各有独立的 `{X}DbContextModelSnapshot`。
- 启动项目为 `src/Host/FSH.Starter.Api`。始终传入 `--context {X}DbContext` 和 `--output-dir {X}`。
- `dotnet-ef` 版本已固定，先执行 `dotnet tool restore`。
- **API 启动时不执行数据库迁移。** `DbMigrator` 宿主先迁移租户目录（`TenantDbContext`），再迁移各租户的模块架构，通过 Postgres 咨询锁串行执行。`UseHeroMultiTenantDatabases()` 只注册 Finbuckle 租户解析，不执行迁移。
- **执行 `migrations add` 前先构建。** 命令读取通过构建重新生成的快照，过期快照可能静默丢失变更。`migrations remove` 会重写快照，只能移除最新迁移，移除后重新构建。

## 实际使用的上下文名称
`IdentityDbContext`、`TenantDbContext`（租户目录，名称并非 “MultitenancyDbContext”）、`AuditDbContext`、`BillingDbContext`、`CatalogDbContext`、`TicketsDbContext`、`FilesDbContext`、`ChatDbContext`、`NotificationsDbContext`、`WebhookDbContext`。

## 应用迁移（标准流程）
```bash
dotnet run --project src/Host/FSH.Starter.DbMigrator -- list-pending   # 预览
dotnet run --project src/Host/FSH.Starter.DbMigrator -- apply [--seed]
```
本地开发时可通过 `dotnet ef database update --context {X}DbContext …` 处理单个上下文。

## 命名
命名示例为 `Add{Entity}`、`Add{Property}To{Entity}`、`Create{Index}Index`、`Rename{Old}To{New}`。

## 审查生成的迁移
- 执行 `dotnet ef migrations script --idempotent --context {X}DbContext …`，检查是否删除表或列、是否向已有表添加没有默认值的非空列，以及重命名是否被生成为删除再添加而导致数据丢失。
- **同时**检查 `Up()` 和 `Down()`。

## 故障排查
| 表现 | 原因与处理方法 |
|---|---|
| “No DbContext was found” 或找到多个上下文 | 始终传入 `--context {X}DbContext` |
| “Build failed” | 先执行 `dotnet build src/FSH.Starter.slnx` |
| 迁移文件出现在错误目录 | 添加 `--output-dir {X}`，与该上下文现有目录一致 |
| 迁移中缺少变更 | `migrations add` 前未构建，快照已过期 |
| ef 找不到新模块的上下文 | 迁移项目必须引用该模块的运行时项目 |
