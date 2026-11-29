---
name: add-permission
description: 端到端添加权限，包括服务端权限常量、端点检查、管理端权限目录和路由守卫。适用于新端点需要授权的场景。参见 modules/identity.md 和 frontend/admin.md。
argument-hint: "[ModuleName] [Resource] [Action]"
---

# 添加权限

一项权限涉及服务端和管理端。租户端不维护权限常量副本。本段原文称租户端从 JWT 读取权限并依赖服务端返回 403，具体获取方式见下文“租户端”。

## 第 1 步：服务端常量（`Modules.{X}.Contracts/Authorization/{X}Permissions.cs`）

将常量添加到对应资源组，确保它也在模块的 `All` 集合中。命名约定为 `Permissions.{Resource}.{Action}`。

```csharp
public static class {X}Permissions
{
    public static class {Resources}
    {
        public const string View   = "Permissions.{Resources}.View";
        public const string Create = "Permissions.{Resources}.Create";   // ← 新增
    }
    public static IReadOnlyList<FshPermission> All { get; } = [ /* … 包含新增权限 … */ ];
}
```

模块已调用 `PermissionConstants.Register({X}Permissions.All)`，注册位置为 `ConfigureServices`，因此 `All` 的新增条目会被自动发现。

## 第 2 步：保护端点

```csharp
.RequirePermission({X}Permissions.{Resources}.Create);
```

⚠️ `RequiredPermissionAttribute` 实现 `IRequiredPermissionMetadata`。**禁止重复定义该接口**，否则整个应用的**所有** `.RequirePermission()` 检查都会静默失效。详见 `.agents/rules/modules/identity.md`。

## 第 3 步：在管理端同步权限

在 `clients/admin/src/lib/permissions.ts` 中将对应的字符串加入冻结的权限树。没有运行时权限目录端点，须手动同步。

```ts
export const {Module}Permissions = Object.freeze({
  {Resources}: { View: "Permissions.{Resources}.View", Create: "Permissions.{Resources}.Create" },
} as const);
```

若角色编辑器需要展示此权限，在 `PERMISSION_CATALOG` 的对应分类下增加 `{ name, description, root?, basic? }` 条目。

## 第 4 步：保护管理端路由

```tsx
{ path: "{resources}/new",
  element: <RouteGuard perms={[{Module}Permissions.{Resources}.Create]}><Create{Resource}Page /></RouteGuard> },
```

## 第 5 步：在管理端测试中预置权限

为使 `RouteGuard` 首次渲染即可通过检查，在测试预置集合加入新权限（`ADMIN_PERMS`，位于 `clients/admin/tests/helpers/shell-mocks.ts`，由 `seedAuthedSession` 使用）。

## 租户端

租户端不维护常量副本，也没有 `RouteGuard`。JWT **只包含角色名**。应用初始化权限时从 `GET /api/v1/identity/permissions` 获取权限列表，服务端执行检查，缺少权限返回 403 并由界面展示。路由不按权限拦截；如需隐藏导航项，在 `perm` / `anyPerm` 中指定所需权限，配置文件为 `src/components/layout/nav-data.ts`。权限相关测试应模拟 `GET /identity/permissions` 并返回所需权限，外壳模拟默认返回 `[]`。

## 检查清单

- [ ] 服务端常量已添加到 `{X}Permissions` **及其** `All` 集合。
- [ ] 端点使用 `.RequirePermission(...)`，没有重复的 `IRequiredPermissionMetadata`。
- [ ] 管理端已在 `lib/permissions.ts` 同步权限，角色编辑器需要展示时也已更新 `PERMISSION_CATALOG`。
- [ ] 管理端路由由 `<RouteGuard perms={[…]}>` 包裹，测试预置 `ADMIN_PERMS` 包含该权限。
- [ ] 构建通过，管理端 `test:e2e` 通过。
