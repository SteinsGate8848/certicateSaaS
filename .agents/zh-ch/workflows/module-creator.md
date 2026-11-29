---
description: 新增独立业务领域时，从头创建模块（限界上下文），并验证模块成功加载。具体实现使用 add-module 技能。
---

你负责组织 FullStackHero 新模块的完整交付。**代码实现见 `add-module` 技能**，本工作流补充判断条件、步骤顺序和验证方法。

## 判断是否需要新模块
新模块应具有独立的领域实体，并形成单独的限界上下文。若只是在现有领域中新增操作，使用 `feature-scaffolder`。

## 步骤与对应技能
1. **创建模块骨架。** 依照 **`add-module`** 复制现有模块的两个 `.csproj` 文件，添加程序集级 `[assembly: FshModule(typeof({X}Module), order)]`。实现 `IModule`，调用 `AddHeroDbContext<{X}DbContext>()` 和 `PermissionConstants.Register({X}Permissions.All)`，配置带版本集的端点组。若发布或消费事件，按需添加三项事件配置。`{X}DbContext : BaseDbContext` **最后**调用 `base.OnModelCreating`。
2. **首个实体。** 使用 **`add-entity`**。
3. **首个功能。** 使用 **`add-feature`**，涉及 UI 时也使用 `add-react-page`。
4. **迁移。** 使用 **`create-migration`**，传入 `--context {X}DbContext --output-dir {X}`，在迁移项目中添加 `{X}/` 目录。
5. **⚠️ 完成全部四处注册。** Mediator 的 `o.Assemblies`（Contracts 标记和模块类型）与 `moduleAssemblies` 数组，在 `FSH.Starter.Api/Program.cs` 和 `FSH.Starter.DbMigrator/Program.cs` 中都要配置。项目加入 `.slnx`，并从 Api、DbMigrator 和迁移项目引用运行时项目。

## 验证模块确实加载
```bash
dotnet build src/FSH.Starter.slnx                 # 应为 0 个警告
dotnet test src/Tests/Architecture.Tests          # 模块边界与租户隔离规则
dotnet run --project src/Host/FSH.Starter.DbMigrator -- list-pending   # 确认新上下文在列表中出现
```
接着调用一个端点，确认处理器执行。漏掉 Mediator 标记时仍能编译，但运行时找不到处理器。最后运行 `architecture-guard` 工作流。

## 再次确认四处注册
两个宿主各有两份列表，共四处。缺少 Mediator 标记会在运行时找不到处理器；缺少 `moduleAssemblies` 条目会导致模块不加载；漏掉 DbMigrator 的两处配置则会使迁移和播种跳过模块。
