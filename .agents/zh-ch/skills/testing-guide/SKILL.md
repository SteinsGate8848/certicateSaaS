---
name: testing-guide
description: 按命名及 AAA 约定，用 xUnit、Shouldly、NSubstitute 和 AutoFixture 为 FSH 功能编写单元测试，包括处理器、验证器及实体测试。完整规则见 .agents/rules/testing.md 和 .agents/rules/integration-testing.md。
---

# 测试指南

使用 **xUnit**、**Shouldly**（`.ShouldBe`）、**NSubstitute**（`Substitute.For<>`）和 **AutoFixture**（`new Fixture()`）。不要使用 Moq 或 FluentAssertions。详细约定和集成测试注意事项见 `.agents/rules/testing.md` 与 `.agents/rules/integration-testing.md`。

## 约定

- 测试类声明为 `public sealed class {Sut}Tests`，被测对象字段命名为 `_sut`。
- 方法名采用 **`MethodName_Should_ExpectedBehavior[_When_Condition]`**。
- 按 Arrange、Act、Assert 排列，并用 `// Arrange` / `// Act` / `// Assert` 标记，按 `#region` 分组组织正常路径、前置条件检查和边界情况。
- 通过 `Substitute.For<IService>()` 创建模拟对象，用 `.Received(1).X(arg, Arg.Any<CancellationToken>())` 断言调用。
- 验证转发的 `CancellationToken` 时，断言**实际传入的具体令牌**。NSubstitute 会将可选参数填为 `default`。

## 处理器测试

```csharp
public sealed class Create{Entity}CommandHandlerTests
{
    private readonly {X}DbContext _db;            // 服务依赖也可使用 Substitute.For<IService>()
    private readonly Create{Entity}CommandHandler _sut;
    private readonly IFixture _fixture = new Fixture();

    public Create{Entity}CommandHandlerTests()
    {
        _db = /* 内存数据库或测试用 DbContext */;
        _sut = new Create{Entity}CommandHandler(_db);
    }

    [Fact]
    public async Task Handle_Should_PersistEntity_And_ReturnId()
    {
        // Arrange：准备
        var command = new Create{Entity}Command(_fixture.Create<string>(), 9.99m, "USD");

        // Act：执行
        var id = await _sut.Handle(command, CancellationToken.None);

        // Assert：断言
        id.ShouldNotBe(Guid.Empty);
    }
}
```

使用 NSubstitute 模拟服务依赖的示例。

```csharp
_userService = Substitute.For<IUserService>();
// Act：执行后验证以下条件
await _userService.Received(1).ToggleStatusAsync(true, command.UserId, Arg.Any<CancellationToken>());
```

## 验证器测试

```csharp
public sealed class Create{Entity}CommandValidatorTests
{
    private readonly Create{Entity}CommandValidator _sut = new();

    [Theory]
    [InlineData("")]
    public void Validate_Should_Fail_When_NameInvalid(string name)
    {
        var result = _sut.Validate(new Create{Entity}Command(name, 1m, "USD"));
        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(e => e.PropertyName == nameof(Create{Entity}Command.Name));
    }
}
```

## 实体或领域测试（无需模拟对象）

```csharp
[Fact]
public void Create_Should_RaiseCreatedEvent()
{
    var entity = {Entity}.Create("Test", Money.Zero());
    entity.Id.ShouldNotBe(Guid.Empty);
    entity.DomainEvents.ShouldContain(e => e is {Entity}CreatedDomainEvent);
}
```

## 架构测试（必须通过）

`Architecture.Tests`（NetArchTest）强制检查模块边界（跨模块只能引用 `.Contracts`）、租户隔离、处理器声明为 `sealed`，以及**每个命令和分页查询处理器都有验证器**。检查失败时修复代码，不要放宽规则。

## 集成测试

`Integration.Tests` 使用 Testcontainers 运行真实的 Postgres、Redis 和 RustFS，**需要 Docker**。在测试方法中直接设置 Finbuckle 租户上下文，注册完成后将 `IStorageService` 重新指向 RustFS（S3），SignalR 则强制使用长轮询。详见 `.agents/rules/integration-testing.md`。

## 运行测试

```bash
dotnet test src/Tests/{X}.Tests
dotnet test src/Tests/Architecture.Tests
dotnet test src/FSH.Starter.slnx --collect "XPlat Code Coverage" --settings coverage.runsettings
```
