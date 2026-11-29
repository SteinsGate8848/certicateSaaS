# 架构规则

本项目采用模块化单体和垂直切片架构（VSA）。添加、移动模块或调整注册方式前，请阅读本文。

## 分层与依赖方向

```
Host（组合根） → Modules.{Name}（运行时） → Modules.{Name}.Contracts（公共 API）
                         →  BuildingBlocks（共享框架）
```

- **BuildingBlocks**（`src/BuildingBlocks/`）包括 Core、Persistence、Web、Caching、Eventing、Storage、Quota、Jobs、Mailing 和 Shared，供所有模块使用。**修改前必须获得明确批准。**
- **模块**（`src/Modules/{Name}/`）对应限界上下文。每个模块包含内部使用的运行时项目，以及作为公共 API 的 `.Contracts` 项目。后者定义命令、查询、事件、DTO 和服务接口。
- 模块**只能引用其他模块的契约项目**，禁止引用其运行时项目。`.Contracts` 是允许的依赖边界，由 `Architecture.Tests`（NetArchTest）强制检查。

## 模块由运行时项目和 Contracts 项目组成

```
Modules.Identity/            ← 内部运行时：处理器、服务、领域模型、数据访问
Modules.Identity.Contracts/  ← 公共接口：ICommand/IQuery 类型、DTO、事件、服务接口
```

跨模块通信只能通过 Contracts 服务接口或集成事件进行。

## 功能目录结构（VSA）

每个功能都是独立的垂直切片，位于 `Features/v{version}/{Area}/{Feature}/`。

```
Features/v1/Users/RegisterUser/
├── RegisterUserEndpoint.cs          # Minimal API 端点
├── RegisterUserCommandHandler.cs    # CQRS 处理器（public sealed）
└── RegisterUserCommandValidator.cs  # FluentValidation
```

模块还可包含以下支撑目录：`Domain/`、`Data/`、`Services/`、`Events/`、`Authorization/`。

## 注册 IModule

每个模块实现 `IModule`，并在**程序集级别**声明 `[FshModule]` 特性。使用位置参数 `(Type moduleType, int order = 0)`，不要在类上写 `[FshModule(Order = n)]`。

```csharp
[assembly: FshModule(typeof(FSH.Modules.Identity.IdentityModule), 1)]   // 位于命名空间声明上方

namespace FSH.Modules.Identity;

public sealed class IdentityModule : IModule
{
    public void ConfigureServices(IHostApplicationBuilder builder) { ... }
    public void ConfigureMiddleware(IApplicationBuilder app) { ... }   // 可选，在 UseAuthentication 之后执行
    public void MapEndpoints(IEndpointRouteBuilder endpoints) { ... }
}
```

`ModuleLoader.AddModules`（`src/BuildingBlocks/Web/Modules/ModuleLoader.cs`）发现 `[FshModule]` 特性后，先按 `Order`、再按名称排序，依次创建模块实例并调用 `ConfigureServices`。端点统一映射到 `api/v{version:apiVersion}/{module}` 下。

## ⚠️ 注册新模块时容易漏掉的四处配置

添加模块时必须修改**四份**列表。遗漏任意一处，都可能在没有报错的情况下导致以下问题。

| 注册位置 | 文件 | 遗漏后的表现 |
|---|---|---|
| Mediator 的 `o.Assemblies`（同时传入 Contracts 标记类型和模块类型） | `src/Host/FSH.Starter.Api/Program.cs` | 无法发现处理器，且没有提示 |
| `moduleAssemblies` 数组 | `src/Host/FSH.Starter.Api/Program.cs` | 模块不会加载 |
| Mediator 程序集列表（同一对类型） | `src/Host/FSH.Starter.DbMigrator/Program.cs` | 迁移或播种遗漏该模块 |
| 模块程序集数组 | `src/Host/FSH.Starter.DbMigrator/Program.cs` | 迁移或播种遗漏该模块 |

完成注册后，最快的检查方式是构建项目并调用端点，确认处理器确实执行。

## 依赖注入与处理器约定

- Mediator 处理器声明为 `public sealed`，实现 `ICommandHandler<T,TResponse>` 或 `IQueryHandler<T,TResponse>`，返回 `ValueTask<T>`，每次 await 都调用 `.ConfigureAwait(false)`。生命周期为 `ServiceLifetime.Scoped`。
- `ModuleLoader` 通过 `AddValidatorsFromAssemblies` 自动注册验证器。按 `{Command}Validator` 命名。
- 优先使用构造函数注入或主构造函数。注意 DI 生命周期，有状态的单例必须保证线程安全，可使用 `ConcurrentDictionary` 或不可变快照。

## 中间件顺序（重要）

`src/BuildingBlocks/Web/Extensions.cs` 中的 `UseHeroPlatform` 按以下顺序执行。

1. ExceptionHandler → ResponseCompression
2. **CORS 必须在 HTTPS 重定向之前**，以免 OPTIONS 预检请求收到 307 重定向。
3. HttpsRedirection → SecurityHeaders → 静态文件 → Routing
4. **`UseAuthentication`**
5. **`UseHeroLocalization`** 负责请求本地化。它位于 **`UseAuthentication` 与 `UseAuthorization` 之间**，从用户 `locale` 声明确定区域性的提供程序因此可以读取 `HttpContext.User`。
6. **`UseModuleMiddlewares`** 调用各模块的 `ConfigureMiddleware`，在身份验证**之后**执行。
7. RateLimiting → Quotas → `UseAuthorization` → `MapModules`

`app.UseHeroMultiTenantDatabases()`（Finbuckle 的 `UseMultiTenant()`）在 `Program.cs` 中先于 `UseHeroPlatform` 执行，也就是在 `UseAuthentication` **之前**。Finbuckle 的 `ClaimStrategy` 会自行进行身份验证，已认证请求按租户声明解析，匿名请求按 `tenant` 请求头解析。详见 `modules/multitenancy.md`。

## 静态状态与全局状态

并发执行时不要遍历可变的全局静态集合。Auditing 模块的 `Audit` 以原子操作替换不可变的 `IAuditEnricher[]`，`ModuleLoader` 使用锁保护状态。如需保留进程级全局状态，请沿用这些做法。

## 配置与选项

- `appsettings.json` 及其 `.Development`、`.Production` 环境配置位于 `src/Host/FSH.Starter.Api/`。DbMigrator 通过链接使用相同文件。
- 通过 Options 模式绑定配置：`AddOptions<T>().BindConfiguration(nameof(T))`。配置节一般与类型同名，例如 `JwtOptions`、`DatabaseOptions`、`CachingOptions`、`CorsOptions`、`QuotaOptions`、`RateLimitingOptions`。**存储配置节名为 `Storage`**，不要写成 `StorageOptions`。追加 `.ValidateDataAnnotations().ValidateOnStart()`，让错误在启动时暴露。
- 通过 `IValidatableObject` 验证关键配置。`JwtOptions` 要求 `SigningKey` 至少 32 个字符，并**拒绝包含 `"replace-with"` 的占位字符串**。`DatabaseOptions` 拒绝空连接字符串。
- **生产环境启动检查**在 `Program.cs` 注册服务之前执行。缺少 `DatabaseOptions:ConnectionString`、`CachingOptions:Redis` 或 `JwtOptions:SigningKey` 时抛出异常。开发密钥通过 `dotnet user-secrets` 管理（AppHost 配有 `UserSecretsId`）。RustFS（S3）凭据由 Aspire 机密参数提供。
- 平台通过两个入口组装：`builder.AddHeroPlatform(o => { o.Enable... })` 注册服务，`app.UseHeroPlatform(...)` 配置中间件。功能开关控制 Caching、Jobs、Mailing、Quotas、Sse、Realtime、OpenTelemetry、CORS 和 Idempotency。
