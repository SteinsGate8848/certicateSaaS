# API 约定

添加端点、命令、查询、验证器或错误处理逻辑前，请阅读本文。

## 端点

在 `IEndpointRouteBuilder` 上定义静态扩展方法，返回 `RouteHandlerBuilder`。端点将请求交给 Mediator，并通过 `.RequirePermission(...)` 检查权限。

```csharp
public static class RegisterUserEndpoint
{
    internal static RouteHandlerBuilder MapRegisterUserEndpoint(this IEndpointRouteBuilder endpoints) =>
        endpoints.MapPost("/register", (RegisterUserCommand command,
                IMediator mediator, CancellationToken cancellationToken) =>
                mediator.Send(command, cancellationToken))
            .WithName("RegisterUser")
            .WithSummary("Register user")
            .RequirePermission(IdentityPermissionConstants.Users.Create);
}
```

- **始终接收 ASP.NET 注入的 `CancellationToken`，并将其传给 `mediator.Send`。**
- 在模块的 `MapEndpoints()` 中注册每个端点，统一挂在 `api/v{version:apiVersion}/{module}` 路由组下。
- 使用 `TypedResults` 或 `.Produces<T>(...)` 准确描述 OpenAPI 响应。需要支持安全重放的 POST 端点应添加 `.WithIdempotency()`。

## CQRS

- **命令和查询**放在 `Modules.{Name}.Contracts`，分别实现 `ICommand<TResponse>` 和 `IQuery<TResponse>`。优先使用记录类型。
- **处理器**放在 `Modules.{Name}/Features/`，声明为 `public sealed`，分别实现 `ICommandHandler<T,TResponse>` 或 `IQueryHandler<T,TResponse>`，返回 `ValueTask<T>`，并在每次 await 时调用 `.ConfigureAwait(false)`。
- 分页查询实现 `IPagedQuery`，包含 `PageNumber`、`PageSize` 和 `Sort`，返回 `PagedResponse<T>`。

## 验证

使用 FluentValidation，由 `ModuleLoader` 自动注册。验证器按 `{Command}Validator` 命名，与功能代码放在同一目录。

- **每个命令处理器和每个分页查询处理器都需要验证器。** `Architecture.Tests` 中的 `HandlerValidatorPairingTests` 强制检查这条约定。确实没有验证规则的处理器可以加入该测试的例外名单，但应优先编写验证器。
- Mediator 在执行处理器前，通过 `ValidationBehavior<,>` 管道运行验证器。

## 将异常转换为 ProblemDetails

抛出框架定义的异常类型，全局处理器会将其转换为符合 RFC 9457 的 `ProblemDetails`。

| 抛出的异常 | HTTP 状态码 |
|---|---|
| `NotFoundException` | 404 |
| `ForbiddenException` | 403 |
| `UnauthorizedException` | 401 |
| `CustomException(msg, errors?, HttpStatusCode)` | 使用指定的状态码，默认为 400 |

所有客户端可见的异常都要本地化。异常消息使用英文以便记录日志，通过 `.Localized<{X}Resources>("{X}.Case", args)` 附加资源键。若使用 Core 资源键，则调用 `.Localized("Error.Case")`。详见 `localization.md`。

避免用宽泛的捕获吞掉异常。后台循环可以通过 `catch (Exception)` 保持运行，但必须**记录异常及其上下文**，并排除 `OperationCanceledException`。可以使用异常筛选器，也可以先写 `catch (OperationCanceledException)`。

## 权限

权限常量位于 `Shared/Identity/*Permissions.cs`，例如 `IdentityPermissionConstants`。在端点上用 `.RequirePermission(...)` 检查权限。`RequiredPermissionAttribute` 实现 `IRequiredPermissionMetadata`。重复定义该接口会使**所有** `.RequirePermission()` 权限检查静默失效。

## 规约（Specification）

使用 `Specification<T>`（位于 `src/BuildingBlocks/Persistence/Specifications/`）组合查询。默认值为 `AsNoTracking = true`。需要跟踪实体的场景见 `database.md`。

## 添加功能的检查清单

1. 将命令或查询及其响应放在 `Modules.{Name}.Contracts/v1/{Area}/{Feature}/`。
2. 将处理器放在 `Modules.{Name}/Features/v1/{Area}/{Feature}/`。
3. 在同一目录编写验证器。
4. 在同一目录定义端点，并在模块的 `MapEndpoints()` 中注册。
5. 将测试放在 `Tests/{Name}.Tests/`。涉及数据库或 I/O 时，补充集成测试。
