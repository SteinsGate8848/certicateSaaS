# 集成测试

相关项目为 `src/Tests/Integration.Tests/` 和 `Integration.Middleware.Tests/`。编写涉及数据库或 HTTP 管道的测试前，请阅读本文。单元测试约定见 `testing.md`。

## 测试基础设施

`WebApplicationFactory` 配合 Testcontainers 使用**真实**基础设施，包括 PostgreSQL、Redis 和 RustFS（兼容 S3，使用通用容器）。**必须启动 Docker**，否则测试会立即抛出 `DockerUnavailableException`。这种情况属于环境问题，可以先运行单元测试项目。

`FshWebApplicationFactory`（`Integration.Tests/Infrastructure/`）启动容器并叠加内存配置，将 `IMailService` 替换为 `NoOpMailService`，再将存储接入 RustFS。

## 注意事项

- **租户上下文使用 AsyncLocal，应在原方法中直接设置。** 在调用 `UserManager` 或 `DbContext` 的**同一方法中**设置 Finbuckle 租户上下文。在异步辅助方法中设置会导致值在跨越异步边界后丢失，租户筛选器会触发空引用异常。
- **存储服务在注册时就读取配置。** `AddHeroStorage` 在测试配置覆盖前读取 `Storage:Provider`，因而选中 `LocalStorageService`。工厂会**在注册后移除 `IStorageService`、`LocalStorageService`、`S3StorageService` 的服务描述，再注册指向 RustFS 的 S3 服务**。需要真实对象存储的测试应沿用此做法，详见 `storage.md`。
- **SignalR 测试须使用长轮询。** TestServer 不提供 WebSocket，请相应配置客户端传输方式。
- **限流配置在启动早期读取。** `Integration.Middleware.Tests` 在构建宿主**之前**通过环境变量设置 `RateLimitingOptions:Enabled`，之后调整不会生效。
- **测试顺序没有保证。** xUnit v3 与 v2 排序不同，曾暴露多处隐式依赖。请清理测试创建的共享状态。指向不可达数据库的租户应通过 `_factory.RemoveTenantsAsync(ids)` 在 `DisposeAsync` 中移除，否则后续针对所有租户执行的作业会把它们计入失败。租户预配会为种子数据写入 `EntityChange` 记录，不要假设新租户的审计行都在第一页。
- **`WithWebHostBuilder` 创建的宿主与共享宿主共用两项静态状态**：Hangfire 的 `JobStorage.Current` 和静态 `Audit` 发布器。派生宿主停止时，`PrimaryHostStaticsRestorer` 将两者指回共享宿主。务必释放派生工厂（`await using`）。

## 覆盖率

```bash
dotnet test --collect "XPlat Code Coverage" --settings coverage.runsettings
```
使用 Cobertura，包含 `[FSH.Modules.*]` 和 `[FSH.Framework.*]`，排除测试、Migrations 项目及 `*HostedService`。
