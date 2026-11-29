# Webhooks 模块

提供租户级出站 webhook 订阅，支持 HMAC 签名投递和重试。模块顺序为 `Order = 400`。

**实体与 DbContext。** `WebhookSubscription` 包含 `Url`、`EventsCsv`、`SecretHash`、`IsActive`，`WebhookDelivery` 记录每次投递尝试。`WebhookDbContext` 受租户筛选。Contracts **只公开 DTO**，`IWebhookDispatcher` 和 `IWebhookDeliveryService` 仅内部使用。**功能范围**包括创建、删除及获取订阅，GetDeliveries 和 Test。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **事件分发使用开放泛型处理器。** `WebhookFanoutHandler<TEvent>` 注册为开放泛型，能处理**所有** `IIntegrationEvent`，无须逐事件配置。订阅仅针对租户，因此跳过 `TenantId` 为 null 的事件。按事件类型名匹配各订阅的 `EventsCsv`，支持 `*` 通配符。
- **在后台恢复租户上下文。** 分发处理器和 `WebhookDispatchJob` 都会新建作用域，在读取受租户筛选的 DbContext 前设置 `IMultiTenantContext`，因为后台循环和 Hangfire 没有 HTTP 上下文。后台读取租户数据时应沿用此模式，详见 `eventing.md`、`jobs.md`。
- **HMAC 签名。** 设置 `X-Webhook-Signature: sha256=<hex HMACSHA256>`（由 `WebhookPayloadSigner.Sign` 生成），同时发送 `X-Webhook-Event` 和 `X-Webhook-Delivery-Id` 请求头。
- **投递。** `WebhookDispatcher.EnqueueAsync` 对每个订阅投递一个 Hangfire `WebhookDispatchJob`，重试策略为 `[AutomaticRetry(Attempts=4, DelaysInSeconds={30,120,600,3600})]`。临时故障（5xx、408、429）抛出异常以便重新调度，永久性 4xx 则直接结束。每次尝试均保存一条 `WebhookDelivery`。名为 `"Webhooks"` 的 HttpClient 使用 `AddHeroResilience`（参见 `resilience.md`）。
