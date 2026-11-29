# 缓存

相关代码位于 `src/BuildingBlocks/Caching/`。添加缓存读取或失效逻辑前，请阅读本文。

## 注册的服务

`AddHeroCaching(config)` 始终注册 **`HybridCache`**，使用进程内一级缓存（L1），可选用 Redis 作为二级缓存（L2）。注入 `HybridCache`，避免直接注入 `IDistributedCache`。

- `CachingOptions.Redis` 为空时只使用内存缓存，作为开发环境的回退方案。配置 Redis 后，L2 缓存和 Data Protection 密钥环共用**一个 `ConnectionMultiplexer`**（单例 `IConnectionMultiplexer`）。
- 默认总过期时间为 1 小时，L1 本地过期时间为 2 分钟（`CachingOptions`）。
- **`CachingOptions:KeyPrefix`** 为框架写入 Redis 的数据划分命名空间，覆盖 L2 条目和标签失效记录（`RedisCacheOptions.InstanceName`）、Data Protection 密钥环、幂等锁、配额计数器（可由 `QuotaOptions:KeyPrefix` 覆盖）以及 SignalR 频道。**此设置默认留空，须主动启用**。空值沿用历史上无前缀的布局，`ShippedConfigurationTests` 会检查此约定。不要发布非空默认值，否则现有部署的 DP 密钥环位置都会改变。共享 Redis 时按**应用和环境**设置，例如 `MyApp`、`MyApp:prod`。仅设置 `defaultDatabase` 索引不足以隔离发布/订阅。API 与 DbMigrator 必须使用相同值（Compose 用 `FSH_REDIS_KEY_PREFIX`，Terraform 用 `redis_key_prefix`）。公共辅助类 `FSH.Framework.Core.Common.RedisKeyPrefix` 的 `Normalize` 会在启动时**拒绝空白字符及 `{`、`}`**（Redis Cluster 哈希标签）。直接使用 `IConnectionMultiplexer` 的代码必须自行添加 `RedisKeyPrefix.Normalize(...)` 返回的前缀。`CacheKeys` 本身保持无前缀，由底层统一添加。为已有数据启用前，先执行 `COPY DataProtection-Keys <prefix>:DataProtection-Keys`，否则包括 webhook 签名密钥在内的 DP 加密数据将无法恢复。启用后缓存需要重新预热，滚动部署完成前 SignalR 背板也会暂时分隔。
- `ObservableHybridCache` 装饰 `HybridCache`，为命中、未命中、工厂耗时和失效操作生成 OpenTelemetry 遥测。使用方只需注入 `HybridCache`。

## 使用方式

```csharp
var perms = await cache.GetOrCreateAsync(
    CacheKeys.UserPermissions(userId),
    async ct => await LoadPermissionsAsync(userId, ct),
    tags: [CacheKeys.Tags.Permissions, CacheKeys.Tags.User(userId)],
    cancellationToken: ct);
```

- **键和标签统一定义在 `CacheKeys.cs`**，新增时也放在这里，避免在调用处硬编码。已有键包括 `UserPermissions(userId)`、`TenantTheme(tenantId)`、`IdempotencyEntry(tenantId,key)`、`ImpersonationGrantStatus(jti)`，标签包括 `Permissions`、`Themes`、`Idempotency`、`Tenant(id)`、`User(id)`。
- 在执行相应写操作的处理器中调用 `RemoveAsync(key)` 或 `RemoveByTagAsync(tag)` 使缓存失效。
- `GetOrCreateAsync` 自动**防止缓存击穿**，同一个键的工厂只执行一次。

## 注意事项

- **L1 没有跨节点同步机制。** 在某节点调用 `RemoveByTagAsync` 不会清除其他节点的 L1。旧值可能保留到 2 分钟的本地缓存到期。不要依赖跨节点即时失效，频繁访问且会变化的数据应设置较短的本地过期时间。
- 仅在框架已有明确用途（如幂等性探测读取）时直接使用 `IDistributedCache`，其余场景优先使用 `HybridCache`。
