---
name: add-feature
description: 在现有 FSH 模块中添加垂直切片功能，包括命令或查询、处理器、验证器和端点。适用于新增 API 端点或业务操作。
argument-hint: "[ModuleName] [Area] [FeatureName]"
---

# 添加功能

一个功能是**跨两个项目**的垂直切片。请求和响应类型位于模块的 `.Contracts` 项目（公共 API），处理器、验证器和端点位于运行时项目。完整约定见 `.agents/rules/api-conventions.md`。

## 实际目录结构

```
src/Modules/{X}/Modules.{X}.Contracts/v1/{Area}/{Feature}Command.cs   # ICommand<T>/IQuery<T>
src/Modules/{X}/Modules.{X}.Contracts/Dtos/{Entity}Dto.cs             # 响应 DTO（如有）
src/Modules/{X}/Modules.{X}/Features/v1/{Area}/{Feature}/
├── {Feature}CommandHandler.cs    # public sealed，直接注入 DbContext
├── {Feature}CommandValidator.cs  # 命令和分页查询均需要
└── {Feature}Endpoint.cs          # internal static 扩展方法
```

## 第 1 步：定义命令或查询（Contracts 项目）

使用 `Mediator` 接口（`using Mediator;`），以记录类型声明请求。创建命令可直接返回 `Guid`。

```csharp
namespace FSH.Modules.{X}.Contracts.v1.{Area};

public sealed record Create{Entity}Command(string Name, decimal PriceAmount, string PriceCurrency)
    : ICommand<Guid>;
```

读取或列表 DTO 放在 `Modules.{X}.Contracts/Dtos/`。分页查询返回 `PagedResponse<T>`（`FSH.Framework.Shared.Persistence`），详见 `query-patterns`。

## 第 2 步：在运行时项目的 `Features/` 中编写处理器并注入 DbContext

项目**没有通用 `IRepository<T>`**。注入模块的 `{X}DbContext`。处理器声明为 `public sealed`，使用主构造函数，返回 `ValueTask<T>`，异步等待调用 `.ConfigureAwait(false)`，先检查参数。租户和审计字段自动填充，只有需要操作人时才注入 `ICurrentUser`（`GetUserId()` / `GetTenant()`）。

```csharp
public sealed class Create{Entity}CommandHandler(CatalogDbContext dbContext)
    : ICommandHandler<Create{Entity}Command, Guid>
{
    public async ValueTask<Guid> Handle(Create{Entity}Command command, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);

        var entity = {Entity}.Create(command.Name, new Money(command.PriceAmount, command.PriceCurrency));
        dbContext.{Entities}.Add(entity);
        await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return entity.Id;
    }
}
```

抛出 `NotFoundException` / `CustomException(msg, errors, HttpStatusCode)`（位于 `FSH.Framework.Core.Exceptions`），全局处理器会将它们映射为 ProblemDetails。**每个客户端可见的异常均须本地化**：保留英文消息供日志使用，通过 `.Localized` 附加资源键。

```csharp
var entity = await dbContext.{Entities}.FindAsync([command.Id], cancellationToken).ConfigureAwait(false)
    ?? throw new NotFoundException($"{Entity} {command.Id} not found.")
        .Localized<{X}Resources>("{X}.{Entity}NotFound", command.Id);

// Core 已有的通用消息，不传类型参数
throw new UnauthorizedException("No current user.").Localized("Error.NoCurrentUser");
```

## 第 2b 步：将键加入模块资源

将每个新键的**英文**消息添加到 `src/Modules/{X}/Modules.{X}/Localization/{X}Resources.resx`。使用 `{0}`、`{1}` 按传参顺序标记占位符。`{X}Resources.pt-BR.resx` 的条目可选，缺失时回退到英语。通用消息应复用 `SharedResources` 的键（`Error.*`、`Validation.*`）。

```xml
<data name="{X}.{Entity}NotFound" xml:space="preserve">
  <value>{Entity} {0} was not found.</value>
</data>
```

若指定资源中缺键，或占位符数量多于传入参数，`LocalizedKeyReferenceTests` 会使构建失败。详见 `.agents/rules/localization.md`。

## 第 3 步：在同一目录编写验证器（必需）

注入模块本地化器，通过 `.WithMessage(_ => localizer["…"])` 延迟解析每条自定义消息。FluentValidation 内置消息（`NotEmpty`、`MaximumLength` 等）会使用自身语言包按请求区域性翻译，无须添加资源键，其中的属性名保留声明时的写法。

```csharp
public sealed class Create{Entity}CommandValidator : AbstractValidator<Create{Entity}Command>
{
    public Create{Entity}CommandValidator(IStringLocalizer<{X}Resources> localizer)
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.PriceCurrency).NotEmpty().Length(3)
            .WithMessage(_ => localizer["Validation.{Entity}CurrencyCode"]);
    }
}
```

`Architecture.Tests` 强制检查命令和分页查询处理器是否有 `{Name}Validator`，缺失则构建失败。

## 第 4 步：在同一目录添加端点

```csharp
public static class Create{Entity}Endpoint
{
    internal static RouteHandlerBuilder MapCreate{Entity}Endpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/{entities}",
                async (Create{Entity}Command command, IMediator mediator, CancellationToken ct) =>
                    Results.Ok(await mediator.Send(command, ct)))
            .WithName("Create{Entity}")
            .WithSummary("Create a {entity}")
            .RequirePermission({X}Permissions.{Entities}.Create)
            .WithIdempotency();   // 用于支持安全重放的 POST
}
```

## 第 5 步：在 `{X}Module.MapEndpoints` 中注册

```csharp
group.MapCreate{Entity}Endpoint();   // group = endpoints.MapGroup("api/v{version:apiVersion}/{x}") …
```

## 第 6 步：验证

```bash
dotnet build src/FSH.Starter.slnx          # 应为 0 个警告（TreatWarningsAsErrors）
dotnet test src/Tests/{X}.Tests            # 另加处理器或验证器测试，参见 testing-guide
```

## 检查清单

- [ ] 命令或查询位于 **Contracts** 项目（`using Mediator;`），DTO 位于 `Contracts/Dtos/`。
- [ ] 处理器声明为 `public sealed`，注入 `{X}DbContext`，无需仓储，使用 `ValueTask<T>` 和 `.ConfigureAwait(false)`。
- [ ] 所有客户端可见的异常都通过 `.Localized<{X}Resources>("…")` 或 Core 键的 `.Localized("…")` 附加本地化信息，消息保留英文。
- [ ] 新键的英文值已加入 `{X}Resources.resx`（pt-BR 可选），`LocalizedKeyReferenceTests` 通过。
- [ ] 已编写 `{Name}Validator`，自定义消息使用 `IStringLocalizer<{X}Resources>` 和 `.WithMessage(_ => localizer["…"])`。
- [ ] 端点使用 `internal static …Map{Feature}Endpoint`，设置 `.RequirePermission(...)` 及 `.WithName/.WithSummary`。
- [ ] 已在 `{X}Module.MapEndpoints` 中注册。
- [ ] 构建无警告，已添加测试。
