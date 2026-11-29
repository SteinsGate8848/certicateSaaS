# 后端实时通信：SignalR 与 SSE

代码位于 `src/BuildingBlocks/Web/Realtime/` 和 `Sse/`。前端实现见 `frontend/shared.md` 和 `frontend/dashboard.md`。

## SignalR（`AppHub`）

`[Authorize] AppHub` 映射到 **`/api/v1/realtime/hub`**。组包括 `user:{userId}`、`tenant:{tenantId}` 和 `channel:{channelId}`。

- **频道组支持连接时加入和按需加入。** `OnConnectedAsync` 自动加入 `user:{id}`、`tenant:{id}`，以及用户**已加入**的所有 `channel:{id}`。连接建立后新建私信或被拉入频道时，客户端必须主动调用检查成员资格的 **`JoinChannel(channelId)`**，租户端在打开频道和重连时调用。否则该连接会一直错过组广播，直到页面重新加载触发 `OnConnectedAsync`。新建私信时会发送 `ChatChannelAdded` 到其他参与者的 `user:{id}` 组 以刷新频道列表。
- **⚠️ 在 Hub 中从 `Context.User` 读取用户，避免使用 `ICurrentUser`。** `ICurrentUser` 依赖 `IHttpContextAccessor`，但协商阶段的 `HttpContext` 不会绑定到后续 Hub 调用，因此 `ICurrentUser` 在 Hub 内可能返回空值。应使用 `Context.User`（Hub 的 `GetUserId()` / `GetTenantId()` 辅助方法）。
- 广播**限定在组内**（`tenant:{id}`、`user:{id}`、`channel:{id}`），不要使用 `Clients.All`。`PresenceChanged` 发往租户组。
- 配置 `CachingOptions:Redis` 后自动启用 Redis 背板，多副本部署需要它。频道前缀为 `{CachingOptions:KeyPrefix}:signalr`（留空时使用 `fsh-signalr`）。Redis 发布/订阅忽略数据库索引，前缀可防止同一 Redis 上不同应用互收 `tenant:root` / `user:{id}` 广播。滚动部署期间若更改前缀，新旧实例将在不同频道通信，直到部署结束。
- 模块通过 `IHubContext<AppHub>` 向用户组 `user:{userId}` 推送，例如 Notifications 的 `"NotificationCreated"`。
- `IPresenceTracker` 在内存中**按宿主**维护在线状态，在线状态跟踪只适用于单副本。模块提供 `IChannelMembershipChecker` / `IUserChannelLookup` 适配器，使共享 Hub 可验证频道组资格，无须依赖 Chat。

## SSE（`Web/Sse/`）：两步令牌握手

EventSource 无法发送 `Authorization`，所以 SSE 使用令牌握手。
1. `POST /api/v1/sse/token`（需要认证）返回不可解释的 GUID，保存在 `IDistributedCache`，**单次使用，30 秒过期**。
2. `GET /api/v1/sse/stream?token={guid}` 可匿名访问，会消费令牌，返回 `text/event-stream`，设置 `X-Accel-Buffering: no`，每 15 秒发送一次心跳。

`SseConnectionManager` 为单例，使用 `ConcurrentDictionary` 和容量为 100 的有界通道，满时 `DropOldest`。支持 `TrySend(userId)`（用户所有标签页）、`Broadcast(tenantId)` 和 `BroadcastAll()`。

## 测试

SignalR Hub 测试强制使用**长轮询**，因为 TestServer 不提供 WebSocket。详见 `integration-testing.md`。
