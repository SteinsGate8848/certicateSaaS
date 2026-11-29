# Web 安全与请求控制

涵盖 CORS、安全响应头、限流、幂等和配额执行。代码位于 `src/BuildingBlocks/Web/` 和 `Quota/`。身份认证、JWT 和权限见 `modules/identity.md`，全局异常处理见 `api-conventions.md`。

## CORS（`Web/Cors/`）：SignalR 的注意事项

策略名为 `FSHCorsPolicy`。设置 `CorsOptions.AllowAll=true` 后使用 **`SetIsOriginAllowed(_ => true).AllowAnyHeader().AllowAnyMethod().AllowCredentials()`**，刻意避开 **`AllowAnyOrigin()`**。携带凭据的请求不允许 `Access-Control-Allow-Origin: *`，而 **SignalR 的协商请求始终携带凭据**。因此 `AllowAnyOrigin()` 会导致 SignalR 静默失效，而 REST 仍然可用。不要将配置简化为 `AllowAnyOrigin()`。`UseHeroCors()` 在 `UseHttpsRedirection()` **之前**执行，以免 OPTIONS 预检收到 307 重定向。

## 外发链接使用的前端源（`Web/Frontend/`）

`IFrontendOriginResolver` 为密码重置、邮箱确认等邮件中的用户链接确定源。它使用独立的 **`FrontendOptions`** 配置，与 `CorsOptions` 分开。CORS 决定哪些浏览器源可调用 API，前端源决定外发链接可以指向哪里。合并两份列表会破坏同源和反向代理部署，也会混淆安全边界。

- **`ResolveForCurrentRequest()`** 仅用于调用者就是收件人的自助流程（忘记密码、自助注册）。将请求 `Origin` 与 `FrontendOptions:AllowedOrigins` 比对，返回**配置中的规范值**。如果列表非空且请求源不在其中，则抛出 `CustomException(HttpStatusCode.BadRequest)`。这些端点允许匿名调用，不能把伪造的头值写入邮件。缺少 `Origin` 请求头，或列表为空、全部无法解析时，使用默认值。
- **`ResolveDefault()`** 用于操作员发起的流程（管理员注册用户、重发确认邮件）和后台作业，此时调用者与收件人不同。读取 `FrontendOptions:DefaultOrigin`，缺失则抛出异常。不能使用调用者的 `Origin`，否则租户用户会收到指向管理控制台的链接。请求 `Host` 也不可作为替代。不回退到 `OriginOptions:OriginUrl`，因为链接指向 SPA 路由（`/confirm-email`、`/reset-password`），使用 API 自身的源会返回 404。

两个方法都能编译并返回看似有效的源，选错很难察觉。应按**链接收件人是谁**来选择。

`FrontendOptions` 未启用 `ValidateOnStart`，以免从不发送此类链接的部署受到影响。`UseHeroPlatform` 在启动时记录诊断：允许列表为空或所有条目都拼错时记 `Warning`（先规范化再计数）；缺少 `DefaultOrigin` 时记 `Error`，因为对应流程会返回 500。`OriginOptions:OriginUrl` 仍用于 API 对外提供的资源（如头像），通过 `IRequestContext.Origin` 读取。

## 安全响应头（`Web/Security/`）

`UseHeroSecurityHeaders()` 设置 `X-Content-Type-Options`、`X-Frame-Options: DENY`、`Referrer-Policy`、HSTS（HTTPS）和 CSP。`SecurityHeadersOptions.ExcludedPaths` 默认排除 `["/scalar","/openapi"]`，因为这些页面自行管理脚本，应保留例外。

## 限流（`Web/RateLimiting/`）

串联的分区固定窗口限流器依次按**租户 → 用户 → IP** 限制，默认每 60 秒分别为 1000、200、300 次；另外提供更严格的具名 `"auth"` 策略（每 60 秒 10 次）。健康检查不限流。拒绝时返回 429、ProblemDetails 和 `Retry-After`。`RateLimitingOptions.Enabled` 在注册早期读取，关闭时完全跳过该中间件，测试须在构建宿主前通过环境变量设置。

## 幂等（`Web/Idempotency/`）

对需要安全重放的**已认证** POST/PUT 端点（如 CreateTenant），逐端点添加 **`.WithIdempotency()`**。读取 `Idempotency-Key`（最多 128 个字符，`DefaultTtl` 为 24 小时）。重放时返回缓存的状态码、正文、`Location` / `ETag` 及 `Idempotency-Replayed: true`。

- **键的范围。** 使用已解析的租户（避免直接使用原始 `tenant` 请求头）、操作（方法与路由模式）、路由值和调用者（`GetUserId()`，否则 `"anon"`），由 `CacheKeys.IdempotencyEntry` 生成。
- **只缓存 2xx 响应**，在发送正文之前使用 `CancellationToken.None` 写入。探测读取和写入必须共用 `IDistributedCache`、键和序列化器，否则重放会静默失效。
- **并发重复请求。** 在 `lock:` 前缀下预留执行权（Redis 使用 `SET NX`，否则在进程内处理；`ReservationTtl` 默认 1 分钟）。获得锁后再次探测缓存。相同请求仍在执行时返回 **409** 及 `Retry-After: 1`。探测、预留或释放发生故障时均放行。
- **处理器执行期间解除 `RequestAborted` 的关联**，以免客户端断开连接取消已提交的副作用。处理器应简短。**不要**用于流式或大文件端点，因为响应需要缓冲。
- **禁止用于 `AllowAnonymous()` 端点**，因为所有匿名调用者共用 `"anon"` 标识。`IdempotencyWiringTests` 发现此类配置会使构建失败。

## 配额执行（`Quota/`）

`QuotaEnforcementMiddleware` 每个请求计入 1 单位 `ApiCalls`，调用 `CheckAndRecordAsync` 执行。超限返回 429、ProblemDetails 和 `Retry-After`，并设置 `HttpContext.Items[QuotaRejected]` 供审计标记。资源包括 `ApiCalls`（计数器）、`StorageBytes`、`Users` 和 `ActiveFeatureFlags`（当前值）。跳过健康检查、指标、未解析租户和根租户。**管道顺序**在身份认证（需要租户）及限流之后。时间计算应注入 `TimeProvider`，避免直接取 `DateTimeOffset.UtcNow`，整个子系统统一使用 `TimeProvider`。

`IQuotaService` 提供 `CheckAsync`（只检查）、`RecordAsync`（增加用量）和 `CheckAndRecordAsync`（原子检查并记录，超限不再递增）。存储可选 Redis（`RedisQuotaService`）或开发/测试用的进程内 `InMemoryQuotaService`。禁用时使用 `NoopQuotaService`。
