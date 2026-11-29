---
name: create-migration
description: 按 FSH 约定为模块 DbContext 创建并应用 EF Core 迁移，使用集中式迁移项目、模块目录及正确的 --context。适用于更改实体或 EF 配置后，详见 .agents/rules/database.md。
argument-hint: "[ModuleName] [MigrationName]"
---

# 创建迁移

所有迁移集中在项目 `src/Host/FSH.Starter.Migrations.PostgreSQL`，**按模块或上下文分目录**（`Catalog/`、`Identity/` 等），各自保有独立的 `{X}DbContextModelSnapshot`。数据库迁移由 `DbMigrator` 宿主应用，API 启动时不会执行。

## 第 0 步：首次使用时还原固定版本的工具

```bash
dotnet tool restore     # dotnet-ef 的版本固定在 .config/dotnet-tools.json
```

## 第 1 步：先构建，避免快照过期

`dotnet ef migrations add` 读取构建生成的**当前快照**。修改实体或配置后若跳过构建，基于过期快照生成的迁移可能丢失变更。`migrations remove` 也会重写快照，因此只移除最新迁移，并在移除后重新构建。

```bash
dotnet build src/FSH.Starter.slnx
```

## 第 2 步：添加迁移

**三项参数必须全部指定**：`--project`（迁移项目）、`--startup-project`（API 宿主）和 `--context {X}DbContext`。使用 `--output-dir {X}` 将文件写入所属模块的目录，与该上下文已有目录一致。

```bash
dotnet ef migrations add {MigrationName} \
  --project src/Host/FSH.Starter.Migrations.PostgreSQL \
  --startup-project src/Host/FSH.Starter.Api \
  --context {X}DbContext \
  --output-dir {X}
```

## 第 3 步：应用前审查生成的 SQL

```bash
dotnet ef migrations script --idempotent \
  --project src/Host/FSH.Starter.Migrations.PostgreSQL \
  --startup-project src/Host/FSH.Starter.Api \
  --context {X}DbContext
```

核对是否意外删除表或列，是否向已有表添加没有默认值的非空列，以及重命名是否被误生成为先删除再添加而造成数据丢失。必要时调整模型或手动编辑迁移。

## 第 4 步：应用

优先使用标准流程，先迁移租户目录，再迁移各租户的模块架构。

```bash
dotnet run --project src/Host/FSH.Starter.DbMigrator -- apply
dotnet run --project src/Host/FSH.Starter.DbMigrator -- list-pending   # 先预览
```

在本地开发时，单个上下文也可以使用 `dotnet ef database update --context {X}DbContext --project … --startup-project …`。

## 注意事项

- **新模块**还需在迁移项目中创建 `{X}/` 目录，并由该项目引用运行时项目。详见 `add-module`。
- 使用 `dotnet ef` 操作 `BaseDbContext`之所以可行，是因为启动宿主的 DI 能提供四参数构造函数的依赖。

## 检查清单

- [ ] 首次使用时已运行 `dotnet tool restore`。
- [ ] 已在 `migrations add` **之前**完成构建。
- [ ] 已指定 `--context {X}DbContext` 和 `--output-dir {X}`，生成文件位于正确目录。
- [ ] 已审查 SQL 是否可能造成数据丢失。
- [ ] 已通过 DbMigrator 的 `apply` 应用迁移，或在本地对单个上下文执行 `ef database update`。
