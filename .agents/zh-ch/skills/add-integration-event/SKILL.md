---
name: add-integration-event
description: 当一个模块需要响应另一个模块发生的业务事件时，通过 Outbox 发布跨模块集成事件，并在消费模块中幂等处理。参见 .agents/rules/eventing.md。
argument-hint: "[SourceModule] [EventName] [ConsumerModule]"
---

# 添加集成事件

跨模块通信使用**集成事件和 Outbox**，以事务保证进程崩溃后仍可投递。不要在进程内直接调用其他模块的运行时，也不要在处理器中调用 `IEventBus.PublishAsync`。完整机制见 `.agents/rules/eventing.md`。

## 第 1 步：在源模块的 Contracts 中定义事件

在 `Modules.{Source}.Contracts/Events/{Event}IntegrationEvent.cs` 中实现 `IIntegrationEvent`。

```csharp
public sealed record {Event}IntegrationEvent(
    Guid Id,
    DateTime OccurredOnUtc,
    string? TenantId,
    string CorrelationId,
    string Source,
    Guid {Entity}Id,
    string SomePayload) : IIntegrationEvent;
```

⚠️ 后续不要重命名或移动该类型。Outbox 存储程序集限定名，重命名会导致 `Type.GetType()` 返回 null，消息进入死信。请保持类型名和命名空间稳定。

## 第 2 步：在源模块处理器中通过 Outbox 发布

发布端**无须按模块注册**。Outbox 归框架所有，宿主统一注册一次。注入 `IOutboxWriter`（来自 `FSH.Framework.Eventing.Abstractions`），在同一工作单元内添加事件。

```csharp
public sealed class Do{Thing}CommandHandler({Source}DbContext db, IOutboxWriter outbox)
    : ICommandHandler<Do{Thing}Command, Unit>
{
    public async ValueTask<Unit> Handle(Do{Thing}Command command, CancellationToken cancellationToken)
    {
        // … 修改实体，调用 db.SaveChangesAsync …
        var evt = new {Event}IntegrationEvent(
            Id: Guid.CreateVersion7(),
            OccurredOnUtc: DateTime.UtcNow,
            TenantId: /* 当前租户 */,
            CorrelationId: Guid.NewGuid().ToString(),
            Source: "{Source}",
            {Entity}Id: entity.Id,
            SomePayload: "…");
        await outbox.AddAsync(evt, cancellationToken).ConfigureAwait(false);
        return Unit.Value;
    }
}
```

随后由 `OutboxDispatcherHostedService` 通过 `IEventBus` 发布。

## 第 3 步：在消费模块中处理事件

在 `Modules.{Consumer}/IntegrationEventHandlers/{Event}IntegrationEventHandler.cs` 中定义 `sealed` 类，实现 `IIntegrationEventHandler<T>`。

```csharp
public sealed class {Event}IntegrationEventHandler({Consumer}DbContext db /*, IHubContext<AppHub> hub */)
    : IIntegrationEventHandler<{Event}IntegrationEvent>
{
    public async Task HandleAsync({Event}IntegrationEvent @event, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(@event);
        // … 写入消费模块的数据表或推送通知 …
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }
}
```

在消费模块的 `ConfigureServices` 中注册处理器。

```csharp
builder.Services.AddIntegrationEventHandlers(typeof({Consumer}Module).Assembly);
```

## 注意事项

- 内存总线**自动处理幂等**，Inbox 按 `{eventId, handlerName}` 去重，无需自行实现。
- 内存总线**在发布方的作用域中同步运行**处理器。精简处理器逻辑，直接发布时异常会传回原请求。通过 Outbox 发布时，作用域属于调度器，消费者在下一轮执行，失败不会返回给调用方。调用方和测试都不能假设副作用已发生。集成测试通过 `OutboxDrain.DrainAsync` 显式处理待投递消息。
- 若后台路径（开放泛型处理器、Hangfire 作业）读取**受租户筛选**的 DbContext，先通过 `IMultiTenantContextSetter` 恢复 Finbuckle 上下文（见 `WebhookFanoutHandler`）。
- **模块加载顺序。** 需要响应事件的消费者必须先于发布者加载（`Order`，位于 `[assembly: FshModule]`）。例如 Notifications（750）先于 Chat（800）。

## 检查清单

- [ ] 事件位于源模块 Contracts，实现 `IIntegrationEvent`，类型名保持稳定。
- [ ] 通过 `IOutboxWriter.AddAsync` 发布，无须按模块注册事件存储。
- [ ] 消费处理器为 `sealed : IIntegrationEventHandler<T>`，已注册 `AddIntegrationEventHandlers(assembly)`。
- [ ] 后台读取前恢复租户上下文，模块 `Order` 确保先加载消费者。
- [ ] 构建和测试通过。
