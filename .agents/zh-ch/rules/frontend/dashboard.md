# 前端：租户端（`clients/dashboard`）

本应用面向租户。先阅读 `frontend/shared.md`，本文补充租户端特有的约定。

- **端口**为 5174。开发代理指向 `https://localhost:7030`（HTTPS，为 SignalR Hub 启用 `ws: true`），localStorage 键前缀为 `fsh.dashboard.*`，登录请求头为 `X-FSH-App: dashboard`。
- **环境配置**（`src/env.ts`）包含 `{ apiBase, defaultTenant, demoMode }`。
- 开发代理使用 HTTPS，因为携带 Bearer 令牌的请求经过 HTTP → HTTPS 的 307 重定向时会丢失 `Authorization` 请求头。

## 手写受控表单

租户端使用受控输入和本地状态管理表单。不要为了与管理端保持一致而引入 react-hook-form 或 zod。

## 从 API 获取权限

JWT **只携带角色名**。`auth-context.tsx` 通过 `GET /api/v1/identity/permissions`（`getMyPermissions()`，位于 `src/api/identity.ts`）获取有效权限列表，并在 `tokenStore` 中以 `fsh.dashboard.permissions` 为键缓存。它提供 `permissionsHydrated` 标志，防止权限加载期间界面闪烁。登录或切换模拟身份时重新获取，角色变更时可调用 `refreshPermissions()`。导航项通过 `perm` 和 `anyPerm` 控制可见性，定义在 `src/components/layout/nav-data.ts`。`ProtectedRoute` **只检查登录状态**，不要在此添加类似 `RouteGuard` 的逐路由权限检查。

若查询在其受导航权限控制的页面之外挂载（如顶栏徽标、概览卡片），必须设置 `enabled: permissionsHydrated && user.permissions.includes(<the endpoint's RequirePermission>)`。缺少权限时隐藏或替换对应界面，否则每次轮询都会产生一条被 API 记录为错误的 403。`refetch()` 忽略 `enabled`，因此手动刷新也要检查权限。Playwright 的 `installShellMocks` 会授予 `SHELL_PERMISSIONS`，即这些查询所需的 Basic 角色权限。测试无权限场景时重新模拟 `/identity/permissions`。

## 路由、实时通信与 SSE

- 每个路由元素都用 `withSuspense(node)` 包裹，按路由显示骨架屏。路由不单独检查权限。
- `RealtimeProvider` **和** `SseProvider` 都挂载在 `AppShell` 内，只用于已认证路由，外层是 `CommandPaletteProvider`（cmdk）。
- SignalR 提供程序已预先接入约 11 个聊天和通知事件。
- **SSE**（`src/sse/`，仅租户端）分两步获取和使用令牌：先调用 `POST /api/v1/sse/token`，再通过 fetch 流读取 `GET /api/v1/sse/stream?token=<guid>`（`parseSseStream` 异步生成器；EventSource 无法发送认证请求头）。**拆分两个上下文**以避免级联重新渲染：`useSseStatus()` 提供稳定状态，供状态指示点使用；`useSseEvents()` 随事件更新；`useSse()` 组合两者。

## 身份模拟

`token-store.ts` 通过 `beginImpersonation`、`endImpersonationWithFreshTokens` 和 `restoreStashedActor` 将操作员令牌暂存到 `fsh.dashboard.impersonation.*` 下。`AuthProvider` 暴露 `beginImpersonation` 和 `stopImpersonation`，并根据令牌声明生成 `ImpersonationInfo`，依次读取 `act_sub`、`act_tenant` 和 `act_name`。管理端通过 `dashboardUrl` 单向发起移交。

## 性能

- 对聊天历史、大表格等大型集合，使用 `@tanstack/react-virtual` 虚拟化长列表。
- 命令面板由 `cmdk` 实现。

## 主题

**中性色的色度为 0**（`--neutral-*: oklch(L 0 0)`，无色偏，已去掉原有纸张暖色调）。品牌色默认为玫瑰色，可通过 `.accent-{rose,indigo,violet,sky,emerald,amber}` 类覆盖 `--brand-*` 的 oklch 色阶来**切换强调色**。辅助色为藏红花色，字体用 Figtree。定义见 `src/styles/globals.css`。中性色始终保持色度 0。

## 添加页面时的租户端步骤

- 手写表单，不引入 RHF 或 zod。
- 用 `withSuspense(<X/>)` 包裹路由元素，不添加路由权限守卫。
- 接收推送时使用 `useRealtimeEvent("EventName", handler)`（在 `realtime-context.tsx` 注册事件名），SSE 则使用 `useSseEvents()`。
- 长列表使用 `react-virtual`，中性色保持色度 0。
