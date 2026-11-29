# 测试约定

编写或修改测试前，请阅读本文。

## 技术栈

使用 xUnit v3（`xunit.v3.mtp-off`，运行在 VSTest 上）、Shouldly（`result.ShouldBe(...)`）、NSubstitute（`Substitute.For<IService>()`）、AutoFixture（`_fixture.Create<T>()`）、NetArchTest（架构规则）和 Testcontainers（集成测试）。

## xUnit v3 注意事项

- 测试项目是可执行文件（`<OutputType>Exe</OutputType>`）。新项目还需引用 `xunit.v3.mtp-off`、`xunit.runner.visualstudio`、`Microsoft.NET.Test.Sdk` 和 `coverlet.collector`，可复制现有 csproj。
- `IAsyncLifetime` 返回 `ValueTask` 并继承 `IAsyncDisposable`，方法签名为 `public async ValueTask InitializeAsync()` / `public ValueTask DisposeAsync()`。`WebApplicationFactory` 夹具应**重写** `DisposeAsync()`，先调用 `base.DisposeAsync()`，再释放容器。
- `xUnit1051`（要求传递 `TestContext.Current.CancellationToken`）在 `src/Tests` 下已通过 `src/.editorconfig` 禁用。其自动修复也会为 NSubstitute 的设置及 `Received()` 断言添加令牌，从而改变模拟匹配条件。测试中的长时间 I/O 若需响应取消，应手动传入令牌。

## 命名与结构

- 方法名使用 `MethodName_Should_ExpectedBehavior_When_Condition`。
- 按 Arrange、Act、Assert 三阶段编写，用 `#region` 将正常路径、异常和边界情况分组。
- 对可观察的行为做断言。检查 `CancellationToken` 的转发时验证**具体令牌**（`Received(1).XAsync(arg, ct)`）。NSubstitute 会以 `default` 填充可选参数，因此 `Received(1).XAsync(arg)` 实际上会静默断言 `CancellationToken.None`。

## 测试项目（`src/Tests/`）

| 项目 | 范围 | 需要 Docker？ |
|---|---|---|
| `{Module}.Tests` | 处理器、服务和领域模型的单元测试 | 否 |
| `Framework.Tests`、`Generic.Tests`、`Caching.Tests` | BuildingBlocks 单元测试 | 否 |
| `Architecture.Tests` | NetArchTest 检查模块边界、租户隔离及处理器与验证器的配对 | 否 |
| `Integration.Tests` | 用 `WebApplicationFactory` 连接真实的 PostgreSQL、Redis 和 RustFS | **是** |
| `Integration.Middleware.Tests` | 真实中间件的注册和执行 | **是** |

```bash
dotnet test src/FSH.Starter.slnx                 # 运行全部测试（集成测试需要 Docker）
dotnet test src/Tests/{Module}.Tests             # 运行单个项目
dotnet test --collect "XPlat Code Coverage" --settings coverage.runsettings
```

Docker 未运行时，集成测试会立即抛出 `DockerUnavailableException`。这是环境问题，可运行单元测试项目验证业务逻辑。

## 架构测试（必须通过）

- 模块之间只能通过 `.Contracts` 引用。
- 检查实体的租户隔离规则。
- 每个命令处理器和分页查询处理器必须有 `{Name}Validator`（由 `HandlerValidatorPairingTests` 检查）。接受的名称为 `{Cmd}Validator`、`{Name}CommandValidator`、`{Name}Validator`。

## 集成测试注意事项

- 在测试方法中**直接设置** Finbuckle 租户上下文；异步辅助方法中的 AsyncLocal 值返回后会丢失，导致租户筛选器抛出空引用异常。
- `AddHeroStorage` 会提前读取配置。在工厂完成注册**之后**重新配置 `IStorageService`。
- SignalR Hub 测试强制使用**长轮询**，因为 TestServer 没有 WebSocket。

## 前端测试

使用 Playwright 模拟路由请求，无须真实后端，详见 `frontend/shared.md`。执行 `cd clients/{app} && npm run test:e2e`。
