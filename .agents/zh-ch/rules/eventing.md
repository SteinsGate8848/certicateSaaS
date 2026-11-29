# 事件机制：领域事件、集成事件与 Outbox/Inbox

发布或处理跨模块事件前，请阅读本文。相关代码位于 `src/BuildingBlocks/Eventing/`。

## 两类事件

- **领域事件**在进程内、事务提交前触发。它们继承记录类型 `DomainEvent`，包含 `EventId`、`OccurredOnUtc`、`CorrelationId`、`TenantId`。事件由聚合（`IHasDomainEvents`）引发。
- **集成事件**用于跨模块异步通信，实现 `IIntegrationEvent`，包含 `Id`、`OccurredOnUtc`、`TenantId`、`CorrelationId`、`Source`。处理器实现 `IIntegrationEventHandler<T>`（只有一个 `HandleAsync(T, ct)` 方法），声明为 `sealed`，放在 `Events/` 或 `IntegrationEventHandlers/`。

## 通过 Outbox 发布事件

**不要在处理器中直接调用 `IEventBus`。** 通过 Outbox（发件箱）发布，事件会随业务写入一起提交，进程崩溃后仍可投递。

```csharp
await _outbox.AddAsync(integrationEvent, ct).ConfigureAwait(false);   // IOutboxWriter
```

注入发布端契约 **`IOutboxWriter`**（`FSH.Framework.Eventing.Abstractions`）即可。`IOutboxStore` 是调度端的完整接口，属于模块不会引用的事件运行时项目。

`EfCoreOutboxStore.AddAsync` 会立即序列化事件并调用 `SaveChanges`，若调用方已有事务，就加入该事务。`OutboxDispatcherHostedService` 每隔 `OutboxDispatchIntervalSeconds` 秒轮询一次（默认 10 秒）。`OutboxDispatcher` **认领**一批消息（`OutboxBatchSize`，默认 100 条），通过 `IEventBus` 发布。失败达到 `OutboxMaxRetries`（默认 5 次）后标记为死信（`IsDead`）。重试采用指数退避（`NextRetryAt`），`RedriveDeadLettersAsync` 可重新投递死信。`OutboxMessage` 和 `InboxMessage` 实现 `IGlobalEntity`，不受租户筛选器约束，因为调度器没有租户上下文，`TenantId` 是显式列。

**发布是异步的。** 消费者会在下一轮调度中运行。调用方和测试都不能假定请求结束时副作用已发生。集成测试通过 `OutboxDrain.DrainAsync` 显式处理积压消息。

**已有一个例外。** Chat 的 `SendMessageCommandHandler` 仍直接向总线发布提及事件，因为 Notifications 处理器通过 SignalR 推送提醒，延迟显示提及徽标会让用户误以为功能失效。新增例外需要同等充分的理由，并在调用处注释说明。

## 框架统一管理事件存储

`OutboxMessages` 和 `InboxMessages` 保存在 `framework` 架构下，由 `EventingDbContext`（`src/BuildingBlocks/Eventing/Persistence/`）管理，独立于各模块的上下文。因此 `IOutboxStore` 和 `IInboxStore` 只需在 DI 中各注册一次，无需使用键。曾经按模块 DbContext 注册时，.NET DI 为整个应用解析的是最后注册的模块。第二个模块一旦发布事件，就会破坏所有模块的 Outbox（问题 #1349）。`EventingRegistrationTests` 检查注册数量，请勿重复注册。

`EventingDbContext` 派生自 `BaseDbContext`。使用独立数据库的租户会将 Outbox 消息及其关联业务数据存放在同一个库里。

## 跨租户数据库调度

由于消息按租户连接写入，调度器每轮都要向 `IEventingDrainTargetProvider` 获取待处理目标。在 `IEventingDrainScope` 中为每个目标执行一轮处理，并在构造作用域内的 `EventingDbContext` **之前**设置租户上下文，因为它在构造时即捕获 `TenantInfo` 及其连接字符串。

BuildingBlocks 默认面向单库（`SingleDatabaseDrainTargetProvider`、`NullEventingDrainScope`）。多租户模块将其替换为 `TenantStoreDrainTargetProvider` 和 `FinbuckleEventingDrainScope`。除默认数据库外，每个不同的**活跃**租户连接字符串对应一个目标，共享数据库的租户合并为一个目标。单个数据库不可达时，记录日志并跳过，继续本轮调度。

## 多实例安全

`ClaimBatchAsync` 在一条 `UPDATE … RETURNING` 语句中通过 `FOR UPDATE SKIP LOCKED` 为行获取租约，使多个 API 实例分摊批次。`ClaimedUntilUtc` 记录租约到期时间；租期由 `OutboxClaimLeaseSeconds` 配置，默认 300 秒。调度器若中途退出，其他实例可以在到期后接手。若处理耗时可能超过租期，应延长租期，否则仍在处理的行可能被其他实例再次认领。处理成功或失败都会释放租约。其他数据库提供程序缺少可移植的 `SKIP LOCKED` 实现，会退回到无认领读取，并记录仅适合单实例运行的警告。

## 原子性

`IScopedDbConnectionProvider` 让一个 DI 作用域内的所有 DbContext 共用 `DbConnection`。这是 EF Core 将第二个上下文加入另一个上下文所开启事务的前提，Npgsql 不支持提升为分布式事务。`AmbientDbTransactionRegistry` 是安装在每个 Hero 上下文的 `IDbTransactionInterceptor`，负责记录活动事务，因为无法直接从 `DbConnection` 查询。`AddAsync` 在有环境事务时加入它，使 Outbox 行与业务数据一同提交或回滚，没有事务时仍独立提交。

## 内存总线自动保证幂等

`InMemoryEventBus` 在新的 DI 作用域中解析处理器，并使用 **Inbox（收件箱）**。若 `IInboxStore.HasProcessedAsync(eventId, handlerName)` 返回真就跳过，成功后标记为已处理。复合键为 `{Id, HandlerName}`，框架会处理并发插入冲突，无须自行去重。

**处理器相互隔离。** 即使前面的处理器抛出异常，总线仍会执行其余处理器，之后重新抛出异常（多个异常合并为 `AggregateException`），让 Outbox 重试。Inbox 跳过已成功的处理器，只重跑失败项。即使某个处理器持续失败直至进入死信，其余处理器也能执行。每个处理器拥有独立的 DI 作用域，后续处理器不会意外保存失败处理器遗留的 DbContext 变更。

## 注册

**宿主**统一初始化一次事件机制。在 `FSH.Starter.Api/Program.cs` 和 `FSH.Starter.DbMigrator/Program.cs` 中，先于 `AddModules` 注册，使 `EventingDbInitializer` 先迁移 `framework` 架构。

```csharp
builder.Services.AddEventingCore(builder.Configuration);   // 序列化器、总线、调度器、EventingDbContext 及事件存储
```

**模块**只注册自己的处理器。

```csharp
services.AddIntegrationEventHandlers(typeof(MyModule).Assembly);        // 扫描 IIntegrationEventHandler<>
```

无需为各模块注册存储。`AddEventingForDbContext<T>` 已在 #1349 中移除。模块注入 `IOutboxWriter` 即可发布事件。

总线由 `EventingOptions.Provider` 选择：值为 `"RabbitMQ"` 时使用 `RabbitMqEventBus`（持久化主题交换机），其余情况使用默认的 `InMemoryEventBus`。

## 注意事项

- **重命名或移动集成事件类型会破坏反序列化。** Outbox 保存程序集限定类型名，若 `Type.GetType()` 返回 null，消息将进入死信。保持类型名和命名空间稳定，或迁移死信记录。
- **后台处理器没有 HTTP 或租户上下文。** 开放泛型处理器或后台处理器读取受租户筛选的 DbContext 前，必须通过 `IMultiTenantContextSetter` 恢复 Finbuckle 上下文（参见 `WebhookFanoutHandler` 和 `modules/webhooks.md`）。
- 内存总线**在发布方的作用域内同步执行**处理器，应尽量减少工作量。异常会传回发起请求的一方，例如 Notifications 消费 Chat 事件时。经 Outbox 发布时，发布方作用域属于调度器。
- 设置 `UseHostedServiceDispatcher=false` 可改用 Hangfire 驱动 Outbox。
- 使用租户独立数据库时，后台发布者必须在 `AddAsync` **之前**设置租户上下文，否则消息会写入错误的数据库（见 `TenantExpiryScanJob`）。
