---
name: add-full-slice
description: 端到端交付用户功能，包括后端垂直切片（Contracts、处理器、验证器、端点）及调用该端点的 React 页面。组合使用 add-feature 和 add-react-page，适用于同时涉及 API 和 UI 的功能。
argument-hint: "[ModuleName] [admin|dashboard] [FeatureName]"
---

# 添加完整功能切片（后端到前端）

一次完成从数据库到 UI 的功能开发。本技能**组合**后端 `add-feature` 和前端 `add-react-page`。具体代码见对应技能，本文说明实施顺序及保持前后端一致的**接口契约**。

## 实施顺序

1. **后端切片。** 使用 `add-feature`，需要新实体时先用 `add-entity`。
   - 命令或查询及响应 DTO 放在 `Modules.{X}.Contracts/v1/{Area}/`（DTO 目录为 `Contracts/Dtos/`）。
   - 添加处理器（`public sealed`，注入 `{X}DbContext`）、验证器及端点（`internal static Map…Endpoint`、`.RequirePermission(...)`）。
   - 本地化错误：所有客户端可见的异常都以 `.Localized<{X}Resources>("…", args)` 附加键，验证消息使用 `IStringLocalizer<{X}Resources>`。新键的英文值添加到 `{X}Resources.resx`（pt-BR 可选）。API 会使用调用者的语言响应，页面直接显示 `problem.detail` 即可。
   - 在 `{X}Module.MapEndpoints` 中注册，确认后端构建和测试通过（包括 `LocalizedKeyReferenceTests`）。
2. **确定接口契约。** 记录最终的**路由路径**、HTTP 方法、请求结构、响应 DTO 字段名和大小写。React 应与它们完全对应。
3. **前端页面。** 在目标应用中使用 `add-react-page`。
   - API 模块调用**同一路径**，手写与**响应 DTO** 对应的 TS 类型。API 将 C# 记录序列化为 camelCase JSON，因此 TS 字段用 camelCase，管理端的**查询参数**用 PascalCase。
   - 页面使用 `useQuery` / `useMutation`，管理端路由使用 `RouteGuard`，租户端使用 `withSuspense`。
4. **权限。** 若端点有权限要求，在管理端 `lib/permissions.ts` 同步常量并保护路由（`add-permission`）。租户端依赖服务端返回 403。
5. **两端测试。** 后端编写处理器及验证器测试（xUnit、Shouldly、NSubstitute），前端编写模拟路由的 Playwright 测试。

## 前后端必须对应的契约

| 后端 | 前端对应项 |
|---|---|
| 端点路由 `api/v{n}/{module}/{resources}` | `apiFetch` 路径 |
| 请求：`Command` / `Query` 记录的字段 | 请求正文或查询参数键（管理端查询参数为 PascalCase，**JSON 正文为 camelCase**） |
| 响应：DTO 记录（camelCase JSON） | 手写 TS `type` |
| `.RequirePermission({X}Permissions...)` | 管理端 `RouteGuard perms` 与对应权限常量 |
| 分页结果 `PagedResponse<T>` | `PagedResponse<T>`（管理端从 `@/lib/api-types` 导入，租户端在模块内声明） |

## 端到端验证

```bash
dotnet build src/FSH.Starter.slnx && dotnet test src/Tests/{X}.Tests
cd clients/{app} && npm run lint && npm run test:e2e
# 可选手动检查：dotnet run --project src/Host/FSH.Starter.AppHost（启动 API 和两个前端应用）
```

## 检查清单

- [ ] 后端切片（`add-feature`）已完成并通过验证，异常和验证消息已使用 `{X}Resources.resx` 的资源键本地化。
- [ ] 已确定路由、请求结构和响应 DTO 字段名。
- [ ] 前端 API 模块路径及 TS 类型符合契约，JSON 正文使用 camelCase。
- [ ] 已添加页面和路由（`add-react-page`），管理端已同步权限并保护路由（`add-permission`）。
- [ ] 两端均已添加测试，后端测试及 Playwright 测试均通过。
