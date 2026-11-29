# HTTP 弹性处理

相关代码位于 `src/BuildingBlocks/Web/HttpResilience/`，使用 `Microsoft.Extensions.Http.Resilience`（Polly v8）。

## 按 HttpClient 启用

`AddHeroResilience(config)` 是 `IHttpClientBuilder` 的扩展方法，添加 `AddStandardResilienceHandler`，并从 `HttpResilienceOptions` 读取重试、请求总超时、单次尝试超时和断路器配置。它**仅对指定客户端生效**，应链式添加到需要弹性处理的出站客户端。

```csharp
builder.Services.AddHttpClient("Webhooks", ...)
    .AddHeroResilience(builder.Configuration);
```

`HttpResilienceOptions` 的默认值为重试 3 次、总超时 30 秒、每次尝试超时 10 秒、失败率阈值 50%、最小吞吐量 10。设置 `Enabled=false` 时不生效。

## 注意事项

- 只有出站集成需要此配置，目前仅 webhook 投递客户端（`WebhooksModule.cs`）使用。新建调用不稳定外部服务的类型化或具名 `HttpClient` 时应添加。
- **后台**作业本身的重试或超时处理优先使用 Hangfire 的 `[AutomaticRetry]`（见 `modules/webhooks.md`），重启后仍可继续。HTTP 弹性处理器仅覆盖当前正在执行的 HTTP 调用。
