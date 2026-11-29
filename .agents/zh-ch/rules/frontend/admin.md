# 前端：管理端（`clients/admin`）

本控制台供运营人员和超级管理员使用。先阅读 `frontend/shared.md`，本文补充管理端特有的约定。

- **端口**为 5173。开发代理指向 `http://localhost:5030`（HTTP），localStorage 键前缀为 `fsh.admin.*`，登录请求头为 `X-FSH-App: admin`。
- **环境配置**（`src/env.ts`）包含 `{ apiBase, defaultTenant, dashboardUrl }`。`dashboardUrl` 用于将身份模拟会话从管理端单向移交到租户端。

## 使用 react-hook-form 和 zod 构建表单

只有管理端安装了 `react-hook-form`、`zod` 和 `@hookform/resolvers`。表单应按以下方式使用这些依赖。

```ts
const form = useForm<Schema>({ resolver: zodResolver(schema) });
```

表单布局组件位于 `src/components/list/`，包括 `PageHeader`、`Field`、`FormShell`、`FormSection`、`FormActions`、`Pagination`、`ErrorBand`。

## 获取、加载和检查权限

- JWT 只携带角色名。管理端通过 `GET /api/v1/identity/permissions`（`getMyPermissions`）单独获取权限集合，缓存键为 `fsh.admin.permissions`。
- `AuthProvider` 在主体变化时通过 effect 加载权限，并提供 `permissionsHydrated` 标志，防止首次渲染时短暂显示 403。
- **路由权限检查。** 用 `<RouteGuard perms={[IdentityPermissions.Users.View]}>…</RouteGuard>` 包裹受保护的路由。当 `!permissionsHydrated` 为真时，显示 “Resolving permissions”（正在解析权限）；权限加载后，若缺少权限则显示 `<ForbiddenView missing={…}/>`。（`ProtectedRoute` 也接受 `permissions?` 属性。）
- 在 `src/lib/permissions.ts` 中**手动维护与服务端对应的权限**。`IdentityPermissions`、`MultitenancyPermissions` 等冻结对象与 `PERMISSION_CATALOG` 一起供角色编辑器使用。应用不会在运行时获取权限目录，服务端新增权限时请在此同步常量。

## 路由与实时通信

- 用 `<RouteGuard perms={…}>` 包裹路由元素，无须为每条路由单独包装 Suspense。
- `RealtimeProvider` 在 `App.tsx` 中挂载，仅监听 `["NotificationCreated"]`。

## 主题

中性色偏冷（色相 240，色度为接近零的正值）。统一使用黄绿色强调色（`--accent-signal` / `--signal-500`）以及 Geist / Geist Mono 字体，定义见 `src/styles/globals.css`。

## 添加页面时的管理端步骤

- 所有表单都使用 RHF 和 zod。
- 如果端点需要权限，请在 `src/lib/permissions.ts` 中同步常量。角色编辑器需要展示时也要更新 `PERMISSION_CATALOG`，并用 `<RouteGuard perms={[…]}>` 包裹路由。
- Playwright 的 `seedAuthedSession` 还会预先写入 `fsh.admin.permissions`，使 `RouteGuard` 首次渲染即可通过检查。
