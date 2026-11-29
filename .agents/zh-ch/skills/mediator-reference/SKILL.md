---
name: mediator-reference
description: FSH 的 CQRS 接口参考。项目使用 Mediator 源代码生成器。实现命令、查询和处理器时请参考本文，避免误用 MediatR。
user-invocable: false
---

# Mediator 接口参考

⚠️ **FSH 使用 `Mediator` 源代码生成器包（`using Mediator;`），不要引入 `MediatR`。** 两者接口不同，MediatR 类型无法在此编译。以下 CQRS 接口直接来自库本身，FSH 没有额外包装。

## 接口对照

| 用途 | ✅ 使用 Mediator | ❌ 避免使用 MediatR |
|---|---|---|
| 命令 | `ICommand<TResponse>` | `IRequest<TResponse>` |
| 查询 | `IQuery<TResponse>` | `IRequest<TResponse>` |
| 命令处理器 | `ICommandHandler<TCommand, TResponse>` | `IRequestHandler<…>` |
| 查询处理器 | `IQueryHandler<TQuery, TResponse>` | `IRequestHandler<…>` |
| 通知或领域事件 | `INotification`（`IDomainEvent : INotification`） | `INotification` |

## 使用方式

```csharp
// 命令或查询放在 Contracts 项目（Modules.{X}.Contracts/v1/{Area}/）
public sealed record Create{Entity}Command(string Name) : ICommand<Guid>;

// 处理器放在运行时项目（Modules.{X}/Features/v1/{Area}/{Feature}/），声明为 public sealed
public sealed class Create{Entity}CommandHandler({X}DbContext db)
    : ICommandHandler<Create{Entity}Command, Guid>
{
    public async ValueTask<Guid> Handle(Create{Entity}Command command, CancellationToken cancellationToken)
    {
        // …
    }
}
```

处理器返回 **`ValueTask<T>`**，不要返回 `Task<T>`。参数按请求类型命名为 `command` 或 `query`，避免使用 `request`。处理器声明为 `public sealed`，每次 await 都调用 `.ConfigureAwait(false)`。通过 `mediator.Send(command, ct)` 发送请求；`IMediator` 的接口名称与 MediatR 相同。

## 注册：四个位置

源生成器只扫描 `o.Assemblies` 中列出的程序集。**两个宿主文件**各有一份列表。新模块需在 Mediator 列表添加**两个标记**（Contracts 类型和模块类型），并在 `moduleAssemblies` 数组加入模块程序集。`FSH.Starter.Api/Program.cs` 和 `FSH.Starter.DbMigrator/Program.cs` **均须修改**。

```csharp
builder.Services.AddMediator(o =>
{
    o.ServiceLifetime = ServiceLifetime.Scoped;
    o.Assemblies = [
        /* … */
        typeof(FSH.Modules.{X}.Contracts.{X}ContractsMarker),   // Contracts 程序集
        typeof(FSH.Modules.{X}.{X}Module)];                     // 运行时程序集
});
```

完整流程见 `add-module`。

## 常见错误

| 表现 | 原因与解决方法 |
|---|---|
| 找不到 `IRequest<T>` / `IRequestHandler<,>` | 误用了 MediatR 接口。改用 `ICommand` / `IQuery`，搭配 `ICommandHandler` / `IQueryHandler` |
| `Task<T>` 与 `ValueTask<T>` 不匹配 | 处理器必须返回 `ValueTask<T>` |
| 运行时未调用处理器 | 一个或两个 Program.cs 中的 `o.Assemblies` 缺少相应程序集 |
