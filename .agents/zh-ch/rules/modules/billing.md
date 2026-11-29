# Billing 计费模块

管理套餐、订阅、用量计量及月度开票。**付款状态手动标记，未接入支付服务商。** 模块顺序为 `Order = 500`。

**实体与 DbContext。** `BillingPlan`、`Subscription`、`Invoice`（含 `InvoiceLineItem`）、`UsageSnapshot`。**`BillingDbContext : DbContext`**，不继承 `BaseDbContext`。计费数据位于主库，显式使用 `TenantId` 列支持管理员跨租户查看，由查询服务执行筛选。Contracts 提供 DTO，`IBillingService` 和 `IUsageReporter` 仅内部使用。**功能范围**包括 Plans、Subscriptions、Invoices（生成、签发、标记已付、作废）和 Usage（采集、查询）。月度开票作业的 Cron 表达式为 `5 0 1 * *`。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **`BillingPlan` 实现 `IGlobalEntity`**，是平台级套餐目录，不受租户隔离约束。套餐的 `Key` 对应配额配置键（如 `"pro"`）。限额来自 `QuotaOptions`，价格和超额费率来自套餐。
- **`BillingDbContext` 是普通的 `DbContext`**。查询服务显式执行租户筛选，不能假设 `BaseDbContext` 的自动租户筛选器在这里生效。
- **发票状态机**为 `Draft → Issued → Paid | Void`。仅 Draft 允许添加明细；已付款发票不能作废；添加明细会重算合计；签发时默认到期日为 14 天后。
- **用量计量支持幂等。** `IUsageReporter.CaptureForPeriodAsync` 读取 `IQuotaService`，为每个租户、每个计费周期的每项资源持久化一条 `UsageSnapshot`（按 `QuotaResource` 区分）。即使中途变更套餐，也能重现开票计算。
