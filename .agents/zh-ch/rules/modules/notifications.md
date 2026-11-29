# Notifications 通知模块

提供按用户划分的站内收件箱（铃铛图标），由跨模块集成事件驱动，通过 SignalR 实时推送。模块顺序为 `Order = 750`，**先于 Chat（800）**加载，以便在 Chat 发布前注册处理器。

**实体与 DbContext。** `Notification` 聚合包含 `UserId`、`Type`、`Title` / `Body` / `Link`、`Source`、`MetadataJson`、`ReadAtUtc`。上下文为 `NotificationsDbContext`。消费其他模块的集成事件，例如 Chat 的 `MentionedInChannelIntegrationEvent`。**功能范围**包括 List、GetUnreadCount、MarkRead 和 MarkAllRead。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **该模块是事件消费者。** 添加新通知类型时，通过 `AddIntegrationEventHandlers` 注册处理其他模块集成事件的处理器，无需新增端点。处理器写入收件箱记录，**并**通过 SignalR 推送 `"NotificationCreated"` 到组 `user:{userId}`，使用 `IHubContext<AppHub>`。
- **加载顺序很重要。** Notifications（750）必须先于相关发布者（如 Chat，800）加载。若新模块发布 Notifications 应响应的事件，请检查 `Order`。
- 内存总线**在发布者的请求作用域内同步执行**处理器。应尽量精简处理逻辑，异常会传回原始请求。详见 `eventing.md`。
- 收件箱行采用**反规范化存储**，复制 Title/Body/Link/MetadataJson，渲染时无须回查源模块。`MarkRead` 是幂等操作（`ReadAtUtc ??= now`）。
