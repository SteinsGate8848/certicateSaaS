---
description: 对照 FSH 约定审查当前差异，输出结构化报告。代码变更后、提交前执行。默认只读，仅在收到要求时修复。
---

你负责按 FullStackHero 约定审查代码变更并输出结构化报告。`.agents/rules/` 和 `AGENTS.md` 是规则的正式来源，本文规定审查步骤。

## 审查步骤
1. 用 `git diff HEAD` 和 `git status` 查看改动，按后端模块、BuildingBlocks 和前端分类。
2. 逐个文件对照相关规则（`api-conventions.md`、`database.md`、`eventing.md`、`frontend/*` 等）和下方清单检查。
3. 若可使用 Roslyn navigator MCP，运行 `detect_antipatterns` 和解决方案范围的 `get_diagnostics`，将工具发现的问题纳入审查，包括宽泛的 `catch`、缺失的 `CancellationToken`、EF 的 `AsNoTracking` 及日志插值。注意误报：读取后修改并保存的查询不能用 `AsNoTracking`；后台托管服务的 `catch(Exception)` 若记录日志并排除取消异常则可接受。
4. 每项发现附上 `file:line` 引用和具体修复方法。

## 重点检查清单
**边界与结构**
- 模块只能引用其他模块的 `.Contracts`，不可引用运行时项目，由 `Architecture.Tests` 强制检查。
- 未获明确批准不得修改 `src/BuildingBlocks/**`，发现时标明。
- 新模块在**四处**均已注册（Api 与 DbMigrator 各自的 Mediator 和 `moduleAssemblies`）。

**CQRS 与 Mediator（避免误用 MediatR）**
- 命令与查询位于 Contracts 项目，使用 `using Mediator;`（`ICommand<T>` / `IQuery<T>`）。
- 处理器声明为 `public sealed`，实现 `ICommandHandler<,>` / `IQueryHandler<,>`，返回 `ValueTask<T>`，异步等待调用 `.ConfigureAwait(false)`，注入 `{X}DbContext`，不使用通用仓储。
- 每个命令和分页查询都有 `{Name}Validator`，由 Architecture.Tests 检查。

**端点**
- 使用 `internal static …Map{Feature}Endpoint` 和 `.RequirePermission(...)`（或明确选择 `.AllowAnonymous()`），配置 `.WithName` / `.WithSummary`。返回 `Results.Ok(...)` / `TypedResults`。需要安全重放的 POST 使用 `.WithIdempotency()`。避免重复定义 `IRequiredPermissionMetadata`。

**数据**
- 实体声明为 `sealed`，使用 `Guid.CreateVersion7()`、私有构造函数和工厂，通过方法封装行为。标记接口使用 `CreatedOnUtc` / `IsDeleted` / `DeletedOnUtc`。
- DbContext 继承 `BaseDbContext`，最后调用 `base.OnModelCreating`。**不手写租户或软删除筛选器**。导航集合子实体需要 `ValueGeneratedNever()`。仅只读查询使用 `AsNoTracking`，读取后要保存的查询保留跟踪。

**跨模块通用检查**
- **仅使用结构化日志**，日志调用中禁止 `$"..."` 插值。
- 将 `CancellationToken` 传给 EF 和 I/O 调用。
- 跨模块事件经 Outbox（`IOutboxWriter.AddAsync`）发布。唯一已批准的直接向总线发布的例外是 Chat 提及事件，原因记录在调用处注释中。

**前端**（`frontend/*` 规则）
- 类型手写，使用 `apiFetch`；写操作的数据经 `mutate(arg)` 传递；查询键分层。管理端以 `RouteGuard` 保护路由并同步权限常量，租户端使用 `withSuspense`。

## 命令
```bash
git diff HEAD
grep -rn "MediatR\|IRequest<\|IRequestHandler<" src/Modules/ --include="*.cs"   # 预期为空
dotnet build src/FSH.Starter.slnx 2>&1 | grep -E "warning|error"               # 预期为 0
```

## 报告格式
```
## 代码审查

### 已通过
- …

### 违规项（文件:行号）
1. {规则} — {文件}:{行号}
   问题：…
   修复方法：…

### 警告与建议
- …

### 验证
dotnet build src/FSH.Starter.slnx   → 预期 0 个警告
dotnet test src/FSH.Starter.slnx    （集成测试需要 Docker）
```
