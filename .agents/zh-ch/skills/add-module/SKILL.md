---
name: add-module
description: 为独立业务领域创建模块（限界上下文），包含运行时和 Contracts 项目、IModule、DbContext、权限、迁移及四处注册。若在现有模块内添加功能，请使用 add-feature。
argument-hint: "[ModuleName]"
---

# 添加模块

新增模块涉及多处配置，最容易遗漏的是**必须在四个位置完成注册**（见第 6 步）。架构规则见 `.agents/rules/architecture.md`。

## 项目

```
src/Modules/{Name}/
├── Modules.{Name}/            ← 内部运行时：Domain/、Data/、Features/v1/、{Name}Module.cs
└── Modules.{Name}.Contracts/  ← 公共 API：v1/（命令和查询）、Dtos/、Authorization/、Events/
```

**复制现有模块的两个 `.csproj` 文件**（例如 `Modules.Catalog`）并重命名，以免手写项目引用出错。运行时项目引用自己的 Contracts 项目和所需 BuildingBlocks，Contracts 项目引用 `Mediator` 与共享契约。

## 第 1 步：在程序集级别声明 `[FshModule]` 特性

在 `{Name}Module.cs` 的命名空间声明上方添加以下内容。

```csharp
[assembly: FshModule(typeof(FSH.Modules.{Name}.{Name}Module), 900)]   // (Type, order)

namespace FSH.Modules.{Name};

public sealed class {Name}Module : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PermissionConstants.Register({Name}Permissions.All);
        builder.Services.AddHeroDbContext<{Name}DbContext>();
        builder.Services.AddScoped<IDbInitializer, {Name}DbInitializer>();

        // 仅在本模块处理集成事件时注册：
        // builder.Services.AddIntegrationEventHandlers(typeof({Name}Module).Assembly);
        //
        // 仅发布事件的模块无须注册，Outbox 由框架统一管理
        // （宿主调用一次 AddEventingCore）。注入 IOutboxWriter 即可发布。
        // 不要按模块注册 Outbox 存储，见 .agents/rules/eventing.md。

        builder.Services.AddHealthChecks()
            .AddDbContextCheck<{Name}DbContext>(name: "db:{name}");
    }

    public void ConfigureMiddleware(IApplicationBuilder app) { }   // 可选，在身份认证之后运行

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var versionSet = endpoints.NewApiVersionSet().HasApiVersion(new ApiVersion(1)).ReportApiVersions().Build();
        var group = endpoints.MapGroup("api/v{version:apiVersion}/{name}")
            .WithTags("{Name}").WithApiVersionSet(versionSet).RequireAuthorization();
        // group.MapCreate{Entity}Endpoint();  …
    }
}
```

`Order` 控制加载顺序（Auditing 300、Files 350、Webhooks 400、Billing 500、Catalog 600、Tickets 700、Notifications 750、Chat 800）。如果模块消费其他模块的事件，应将其排在对方之后加载。

## 第 2 步：权限（Contracts/Authorization）

`{Name}Permissions` 包含按资源嵌套的类，并通过 `All` 集合汇总权限。调用 `PermissionConstants.Register({Name}Permissions.All)` 注册，结构参照 `CatalogPermissions`。

## 第 3 步：DbContext（继承 `BaseDbContext`）

```csharp
public sealed class {Name}DbContext : BaseDbContext
{
    public const string Schema = "{name}";

    public {Name}DbContext(
        IMultiTenantContextAccessor<AppTenantInfo> multiTenantContextAccessor,
        DbContextOptions<{Name}DbContext> options,
        IOptions<DatabaseOptions> settings,
        IHostEnvironment environment)
        : base(multiTenantContextAccessor, options, settings, environment) { }

    public DbSet<{Entity}> {Entities} => Set<{Entity}>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof({Name}DbContext).Assembly);
        base.OnModelCreating(modelBuilder);   // 必须最后调用，以应用租户和软删除筛选器
    }
}
```

## 第 3b 步：本地化资源（模块自有消息）

模块中客户端可见的异常和验证消息均放入自己的 resx 资源，从第一个功能起即可本地化。参照 `Modules.Tickets/Localization/`。

```csharp
// src/Modules/{Name}/Modules.{Name}/Localization/{Name}Resources.cs
namespace FSH.Modules.{Name}.Localization;

/// <summary>将 <c>IStringLocalizer&lt;{Name}Resources&gt;</c> 绑定到 {Name} 的 resx 资源的标记类型。</summary>
public sealed class {Name}Resources;
```

- `Localization/{Name}Resources.resx` 放在标记类型旁边，作为中性英文资源。复制 `TicketsResources.resx` 并删除其中的 `<data>` 条目。`Localization/{Name}Resources.pt-BR.resx` 可选，缺少译文时回退到英文。
- 内嵌资源的名称必须与标记类型全名 `FSH.Modules.{Name}.Localization.{Name}Resources` 一致。由于每个 resx 旁边有同名的 `.cs` 文件，SDK 会按其中声明的类名为资源命名（`EmbeddedResourceUseDependentUponConvention`）。标记类与文件保持同名即可，无须添加 `<EmbeddedResource>` 项。
- 将 `S2094` 加入运行时 csproj 的 `<NoWarn>`，因为标记类有意为空。
- 各模块无须单独注册，宿主的 `AddHeroLocalization` 为所有资源提供服务。

异常使用 `.Localized<{Name}Resources>("{Name}.Case", args)`，验证器注入 `IStringLocalizer<{Name}Resources>`（见 **add-feature**）。一旦 `FSH.Starter.Api` 引用模块（第 4 步），`Architecture.Tests` 会自动发现资源。`CatalogParityTests` 对比 pt-BR 和中性资源，`LocalizedKeyReferenceTests` 检查代码引用的键是否存在，也能发现清单名错误。规则见 `.agents/rules/localization.md`。

## 第 4 步：解决方案与项目引用

```bash
dotnet sln src/FSH.Starter.slnx add src/Modules/{Name}/Modules.{Name}/Modules.{Name}.csproj
dotnet sln src/FSH.Starter.slnx add src/Modules/{Name}/Modules.{Name}.Contracts/Modules.{Name}.Contracts.csproj
```

添加指向运行时模块的 `<ProjectReference>`，**两个**宿主 `FSH.Starter.Api` 和 `FSH.Starter.DbMigrator` 都要引用。`FSH.Starter.Migrations.PostgreSQL` 也需引用运行时项目。

## 第 5 步：迁移目录

添加 `{Name}/` 子目录到 `src/Host/FSH.Starter.Migrations.PostgreSQL`，再使用 `--context {Name}DbContext` 创建初始迁移（见 **create-migration**）。

## 第 6 步：⚠️ 完成全部四处注册

在 `FSH.Starter.Api/Program.cs` 和 `FSH.Starter.DbMigrator/Program.cs` **两个文件**中分别作相同的两项修改。

1. 在 Mediator 的 `o.Assemblies` 添加**两个**标记：一个 Contracts 类型（如 `typeof(FSH.Modules.{Name}.Contracts.{Name}ContractsMarker)`）**以及**模块类型（`typeof({Name}Module)`）。
2. 在 `moduleAssemblies` 数组中加入 `typeof({Name}Module).Assembly`。

缺少 Mediator 标记会导致处理器静默缺失。缺少程序集数组项，模块不会加载。漏掉 DbMigrator 的两处注册，迁移和播种会跳过该模块。

## 第 7 步：验证

```bash
dotnet build src/FSH.Starter.slnx                  # 应为 0 个警告
dotnet test src/Tests/Architecture.Tests           # 模块边界和租户隔离规则必须通过
dotnet test src/FSH.Starter.slnx
```

## 检查清单

- [ ] 已复制 csproj 创建两个项目，加入 `.slnx`，并从 Api、DbMigrator 及 Migrations 引用。
- [ ] `[assembly: FshModule(typeof({Name}Module), order)]` 已作为程序集级特性声明，使用位置参数。
- [ ] `IModule` 包含 `AddHeroDbContext<T>()`、`PermissionConstants.Register`、版本集路由组，以及按需添加的事件机制三项配置。
- [ ] `{Name}DbContext : BaseDbContext` 使用四参数构造函数，最后调用 `base.OnModelCreating`。
- [ ] `{Name}Permissions` 位于 Contracts/Authorization。
- [ ] 已添加 `Localization/{Name}Resources.cs` 标记和 `{Name}Resources.resx` 英文资源（pt-BR 可选），`S2094` 已加入 `<NoWarn>`。
- [ ] 已添加迁移目录及初始迁移（`--context {Name}DbContext`）。
- [ ] **全部四处均已注册**（Api 和 DbMigrator 各自的 Mediator 与 moduleAssemblies）。
- [ ] 构建与 Architecture.Tests 均通过。
