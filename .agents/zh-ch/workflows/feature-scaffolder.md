---
description: 当需要添加功能、端点或页面时，按顺序调用相应技能完成端到端交付和验证。具体代码示例见各技能。
---

你负责组织 FullStackHero 功能交付。**各阶段直接使用对应技能的代码模板**，由技能维护当前已验证的实现方法。本工作流负责安排顺序、核对前后端契约并验证结果。

## 先明确需求
1. 功能属于哪个模块？若需要新模块，使用 `module-creator`。
2. 操作是命令（更改状态）还是查询（读取）？
3. 是否需要新实体？需要时先执行阶段 0。
4. 只涉及后端，还是需要 `admin` 或 `dashboard` 界面？
5. 确认请求字段、响应结构及所需权限。

## 实施阶段（每阶段使用对应技能）
- **阶段 0：新实体。** 使用 **`add-entity`**，再使用 **`create-migration`**。
- **阶段 1：后端切片。** 使用 **`add-feature`**：在 Contracts 定义命令或查询 → 编写注入 `{X}DbContext` 的处理器 → 验证器 → 端点 → 在 `MapEndpoints` 注册。依照 **`testing-guide`** 添加处理器或验证器测试。构建和测试通过后再继续。
- **阶段 2：前端（若需界面）。** 确定路由、请求结构及**响应 DTO 字段名，JSON 使用 camelCase**，再为选定应用使用 **`add-react-page`**。希望一次完成整个流程时使用 **`add-full-slice`**。
- **阶段 3：权限（若需授权）。** 使用 **`add-permission`**，添加服务端常量并在管理端同步常量、保护路由。

## 验证
```bash
dotnet build src/FSH.Starter.slnx && dotnet test src/Tests/{X}.Tests
# 涉及 UI 时：cd clients/{app} && npm run lint && npm run test:e2e
```
提交前再运行 **`code-reviewer`** 和 **`architecture-guard`** 工作流。

## 必须确认的规则
- CQRS 类型位于 **Contracts** 项目，处理器为 `public sealed`，返回 `ValueTask<T>`，异步等待调用 `.ConfigureAwait(false)`。
- 每个命令和分页查询都有 `{Name}Validator`，否则 Architecture.Tests 会失败。
- 端点使用 `.RequirePermission(...)` 检查权限。仅使用结构化日志，并传递 `CancellationToken`。
