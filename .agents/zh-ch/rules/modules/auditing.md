# Auditing 审计模块

提供仅追加的审计记录，涵盖实体变更、安全事件、异常和 HTTP 活动，通过异步通道缓冲后持久化，失败时可进入死信队列（DLQ）。模块顺序为 `Order = 300`。

**实体与 DbContext。** `AuditRecord`、`AuditDbContext`。`AuditEnvelope` 表示处理中的事件。Contracts 提供 `IAuditClient`、`ISecurityAudit`、`IAuditPublisher`、`IAuditSink`、`IAuditDlqSink`、`IAuditEnricher`、`NoAuditAttribute` 和各种载荷记录。**功能范围**为只读查询，包括 GetAudits / ByCorrelation / ByTrace / Summary / Exception / Security。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **静态 `Audit` 链式 API。** 使用 `Audit.ForSecurity(...).WithUser(...).WriteAsync(ct)`，也支持 `ForEntityChange` / `ForActivity` / `ForException`。启动时通过 `Audit.Configure(publisher, serializer, enrichers)` 配置一次。扩充器保存在**可原子替换的 volatile 不可变数组**中。不要就地修改正在使用的列表，以免与遍历过程产生竞态。
- **两个拦截器职责不同。** 本模块的 `AuditingSaveChangesInterceptor` 捕获 EF 实体差异并生成 EntityChange 事件，同时**跳过 `AuditDbContext`**，以免递归审计自身。BuildingBlocks 的 `AuditableEntitySaveChangesInterceptor` 负责填充审计和软删除字段。
- **通道缓冲，避免阻塞请求。** `ChannelAuditPublisher` 有两个通道：默认通道在压力过大时采用 `DropOldest`，安全通道则**施加背压并保证不丢弃**，用于登录、权限和身份模拟事件。`AuditBackgroundWorker` 优先清空安全通道，再处理默认通道，并通过 `IAuditSink` 批量写入。写入失败时先重试，再转存到文件型 `IAuditDlqSink`，避免 Postgres 故障造成事件丢失。
- `SqlAuditSink` 按 `TenantId` 将批次分组，每组在新的作用域中设置租户上下文（null 对应 Root），因为后台写入器没有环境租户。
- **JSON 脱敏**按关键词（password/secret/token/apiKey/connectionString 等）将字段值替换为 `****`。新增敏感键应加入这里。
- 通过 `[NoAudit]` 或 `NoAudit` 端点扩展排除该端点的活动审计。
- **实体差异也会脱敏。** `EntityDiffBuilder` 将名称含 password/secret/token/apikey/connectionstring/securitystamp 的属性值替换为 `****`，null 保持原值。`[NoAudit]` 不影响实体差异。若整个实体的值都不得进入 `AuditRecords`，应让实体实现 Contracts 的 `IAuditExempt`。
