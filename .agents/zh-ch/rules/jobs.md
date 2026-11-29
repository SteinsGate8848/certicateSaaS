# 后台作业（Hangfire）

相关代码位于 `src/BuildingBlocks/Jobs/`。将作业加入队列或设置执行时间前，请阅读本文。

## 即发即弃和定时作业：`IJobService`

注入并使用 `IJobService`（`Jobs/Services/IJobService.cs`）。功能代码不要直接调用 Hangfire 的 `BackgroundJob`。

```csharp
jobService.Enqueue(() => mailService.SendAsync(req, CancellationToken.None));   // 默认队列
jobService.Enqueue("email", () => mailService.SendAsync(req, CancellationToken.None));
jobService.Schedule(() => DoLater(), TimeSpan.FromMinutes(5));
```

队列包括 `default` 和 `email`，配置 5 个工作线程，每 30 秒轮询一次。根据 `DatabaseOptions.Provider` 自动选择存储（Postgres/MSSQL）。

## 周期性作业：`IRecurringJobManager`

`IJobService` **没有**周期性作业 API。在模块的 `MapEndpoints` 中通过 `IRecurringJobManager.AddOrUpdate<T>(...)` 注册，时区一律使用 `TimeZoneInfo.Utc`。

```csharp
recurringJobs.AddOrUpdate<PurgeOrphanedFilesJob>("files:purge-orphaned",
    j => j.RunAsync(CancellationToken.None), Cron.Hourly(), new() { TimeZone = TimeZoneInfo.Utc });
```

仓库中的示例有 Files 的 `PurgeOrphanedFiles` / `PurgeDeletedFiles`、Billing 的 `MonthlyInvoiceJob`、Auditing 的 `AuditRetentionJob` 和 Webhooks 的 `WebhookDispatchJob`。

## 控制台与配置

默认路径为 `/jobs`，使用 `HangfireOptions.UserName` / `Password` 进行基本身份验证。两项均为 `[Required]`，密码另有 `[MinLength(12)]` 限制，**非开发环境未配置时启动会失败**。

## 注意事项

- 作业在服务端运行，**没有 HTTP 或租户上下文**。访问受租户筛选的 DbContext 之前，应在作业内新建作用域，通过 `IMultiTenantContextSetter` 恢复 Finbuckle 租户上下文。
- DbMigrator 注册的 `NoOpJobService` 会**抛出异常**，以暴露迁移期间意外投递作业的情况。迁移和播种过程不要将作业加入队列。
- 作业类由 DI 正常解析，可注入所需依赖。`FshJobActivator` 为每次作业创建独立作用域。
