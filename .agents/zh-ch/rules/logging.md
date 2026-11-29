# 日志与可观测性

相关代码位于 `src/BuildingBlocks/Web/Observability/`。添加日志、跟踪或指标前，请阅读本文。

## 只使用结构化日志

**日志消息禁止使用字符串插值。** 使用包含具名占位符的消息模板，高频路径可用 `[LoggerMessage]` 生成日志方法。

```csharp
// 推荐
_logger.LogInformation("Cleaned up {Count} expired sessions for tenant {TenantId}", count, tenantId);
// 高频路径也可使用此方式，参见 OutboxDispatcher、InMemoryEventBus、AppHub
[LoggerMessage(Level = LogLevel.Warning, Message = "Outbox message {MessageId} dead-lettered")]
private partial void LogDeadLettered(Guid messageId);
// 禁止这样写
_logger.LogInformation($"Cleaned up {count} sessions");   // 破坏结构化日志，并触发分析器诊断
```

构建启用了 `TreatWarningsAsErrors`，插值日志调用会触发分析器诊断，导致构建失败。

## Serilog

`AddHeroLogging()` 读取 `Serilog` 配置节，默认输出到控制台。`HttpRequestContextEnricher` 会加入 `RequestMethod`、`RequestPath`、`UserAgent`，对已认证请求还会加入 `UserId`、`Tenant`、`UserEmail`。Microsoft、EF、Hangfire 和 Finbuckle 的日志级别阈值更高。`ExceptionHandlerMiddleware` 被排除，因为全局异常处理器已自行记录异常，避免重复。

## 关联标识

从请求头 `X-Correlation-ID` 获取关联 ID，缺省时使用 `HttpContext.TraceIdentifier`。每个 ProblemDetails 都包含该值，Serilog 也将其放入 `LogContext`。`CurrentUserMiddleware` 在当前 `Activity` 上添加 `fsh.user_id`、`fsh.tenant_id` 和 `fsh.correlation_id` 标签。

## OpenTelemetry

`AddHeroOpenTelemetry()` 仅在 `OpenTelemetryOptions.Enabled` 开启时生效。它为 AspNetCore、HttpClient、Npgsql、EFCore、Redis、Runtime 提供指标和跟踪，也包括缓存与审计指标以及 Mediator 管道跨度（`MediatorTracingBehavior`）。新增 Meter 或 Source 名称时修改 `OpenTelemetryOptions` 配置即可。

**自动检测 OTLP 导出。** 设置 `Exporter.Otlp.Enabled=true` 或存在 `OTEL_EXPORTER_OTLP_ENDPOINT` 环境变量，任一条件成立即可启用。在 .NET Aspire 下，该环境变量自动注入，因此跟踪和指标会直接发送到 Aspire 控制台。SDK 从标准 `OTEL_EXPORTER_OTLP_*` 环境变量读取端点和协议。没有环境变量时才使用配置的 `Endpoint` / `Protocol`，例如 Docker Compose 收集器 `http://localhost:4317`。直接 `dotnet run` 且没有收集器并设置 `Enabled=false` 时不会导出。

**日志使用相同的 OTLP 检测方式。** Serilog 管理日志管道，不会将事件转发给其他 `ILogger` 提供程序，因此 OTel SDK 的日志导出器无法读取 Serilog 事件。`AddHeroLogging` 添加 `Serilog.Sinks.OpenTelemetry` 输出组件，沿用相同规则（全局 `Enabled` 已启用，端点由环境变量或配置提供）。它还会解析 `OTEL_EXPORTER_OTLP_HEADERS`，因为 Aspire 控制台的 OTLP 接收器要求 `x-otlp-api-key`，SDK 会为跟踪和指标读取此值，但 Serilog 输出组件不会。它设置 `service.name` 为 `OTEL_SERVICE_NAME ?? ApplicationName`，使日志和跨度归到同一控制台资源。`AddHeroOpenTelemetry` 和 Serilog 输出组件使用相同的名称解析方式。编排器注入 `OTEL_SERVICE_NAME` 时，进程采用该标识（Aspire 使用资源名，如 `fsh-starter-api`）。硬编码入口程序集名（`FSH.Starter.Api`）会使遥测失去关联，进程在控制台出现两次。直接运行 `dotnet run` 且无环境变量时回退到 `ApplicationName`。
