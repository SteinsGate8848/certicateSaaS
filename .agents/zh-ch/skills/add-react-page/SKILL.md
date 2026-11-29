---
name: add-react-page
description: 为 React 管理端或租户端添加列表和创建页面，涵盖 API 模块、页面、延迟加载路由、管理端权限检查和 Playwright 测试。适用于新增前端界面，详见 .agents/rules/frontend/。
argument-hint: "[admin|dashboard] [Area] [Resource]"
---

# 添加 React 页面

前端切片应先阅读 `.agents/rules/frontend/shared.md` 及对应应用文档（`frontend/admin.md` / `frontend/dashboard.md`）。两个应用**有意采用不同约定**。

| 项目 | **admin**（运营人员） | **dashboard**（租户用户） |
|---|---|---|
| 查询参数 | PascalCase（`PageNumber`、`Search`） | camelCase（`pageNumber`、`search`） |
| `PagedResponse<T>` | 从 `@/lib/api-types` 导入 | 在 API 模块内重新声明 |
| 路径常量 | `const BASE = "/api/v1/..."` | 每次调用直接写完整路径 |
| 表单 | **react-hook-form 与 zod** | **手写**受控输入，不使用 RHF/zod |
| 列表与创建 | 独立路由页面（`list.tsx`、`create.tsx`） | 单个文件，通过 `<Dialog>` 编辑 |
| 路由包装 | `<RouteGuard perms={[…]}>` | `withSuspense(<X/>)`，无权限守卫 |
| 权限 | 在 `src/lib/permissions.ts` 同步 | 从 `GET /identity/permissions` 获取；在导航项按 `perm` / `anyPerm` 检查，文件为 `nav-data.ts`。无路由守卫，由服务端 403 兜底 |

通用约定：**手写**类型，`apiFetch<T>` 从 `@/lib/api-client` 导入，`cn()` 从 `@/lib/cn` 导入，`env.apiBase` 来自运行时 `/config.json`。使用 CVA 的 `components/ui` 与 `components/list` 基础组件，Tailwind v4 通过 CSS 配置（令牌位于 `src/styles/globals.css`）。`toast` 来自 `sonner`。页面使用**具名导出**，分页采用 `placeholderData: keepPreviousData`（v5）。

## 第 1 步：API 模块（`src/api/{resource}.ts`）

手写 DTO、参数及输入类型，以及轻量的 `apiFetch` 封装函数。

```ts
// 管理端
import { apiFetch } from "@/lib/api-client";
import type { PagedResponse } from "@/lib/api-types";
const BASE = "/api/v1/{module}/{resources}";

export type {Resource}Dto = { id: string; name: string; /* … */ };

export async function search{Resources}(p: { pageNumber?: number; search?: string } = {}) {
  const q = new URLSearchParams();
  q.set("PageNumber", String(p.pageNumber ?? 1));
  q.set("PageSize", "10");
  if (p.search?.trim()) q.set("Search", p.search.trim());
  return apiFetch<PagedResponse<{Resource}Dto>>(`${BASE}/search?${q}`);
}
export async function create{Resource}(input: Create{Resource}Input) {
  return apiFetch<{ id: string }>(BASE, { method: "POST", body: JSON.stringify(input) });
}
```

租户端在本文件声明 `type PagedResponse<T> = …`，直接写路径，查询参数用 camelCase，写操作通常返回 `Promise<string>`。

## 第 2 步：翻译资源键（`src/locales/en-US/{ns}.json`）

页面显示的每段文本都应在对应业务区域的命名空间中有键。**先添加英文条目**，再使用。键按 en-US 资源生成类型，在添加前，`t("{resources}.title")` 会导致 `tsc -b` 失败。新区域创建 `{ns}.json`，并在 `src/i18n.ts` 的延迟加载映射中注册一行（管理端 `LAZY_CATALOGS`，租户端 `lazyCatalogs`）。相应路由列出 `{ns}`（第 5 步）。`src/locales/pt-BR/{ns}.json` 可选，缺少键时显示英文。

```json
{
  "{resources}.title": "{Resources}",
  "{resources}.count_one": "{{count, number}} {resource}",
  "{resources}.count_other": "{{count, number}} {resources}",
  "{resources}.created": "{Resource} created.",
  "{resources}.createFailed": "Could not create the {resource}."
}
```

## 第 3 步：页面（`src/pages/{area}/...tsx`，具名导出）

```tsx
export function {Resource}ListPage() {
  const { t } = useTranslation("{ns}");
  const [search, setSearch] = useState("");           // 防抖；值变化时重置到第 1 页
  const [pageNumber, setPage] = useState(1);
  const query = useQuery({
    queryKey: ["{resources}", { pageNumber, search }],   // 分层查询键，参数对象放在最后
    queryFn: () => search{Resources}({ pageNumber, search: search || undefined }),
    placeholderData: keepPreviousData,
  });
  // 用 components/ui/* 和 components/list/* 渲染（管理端用 PageHeader/Field 等，租户端用 Entity* 系列），
  // 所有可见文字都经过 t()：<h1>{t("{resources}.title")}</h1>
}
```

## 第 4 步：写操作（通过 `mutate(arg)` 避免竞态）

单次调用的数据通过 `mutate(arg)` 传入，回调从 `variables` 读取，避免从闭包捕获的渲染变量取值。

```tsx
const qc = useQueryClient();
const createMut = useMutation({
  mutationFn: (input: Create{Resource}Input) => create{Resource}(input),
  onSuccess: () => { toast.success(t("{resources}.created")); qc.invalidateQueries({ queryKey: ["{resources}"] }); },
  // ProblemDetails 文本已采用用户的语言，因为 apiFetch 会发送 Accept-Language。
  onError: (e) => toast.error(e instanceof ApiRequestError ? e.message : t("{resources}.createFailed")),
});
// 管理端：const form = useForm({ resolver: zodResolver(schema) });  form.handleSubmit(v => createMut.mutate(v))
// 租户端使用 useState 维护受控字段：onSubmit(e){ e.preventDefault(); createMut.mutate(payload); }
```

需要跟踪执行中的项（如逐行显示忙碌状态）时，在 `onMutate: (arg) => setBusyId(arg)` 中读取 `mutate(arg)` 传入的值，示例见 `admin/src/pages/settings/sessions.tsx`。

## 第 5 步：注册路由（`routes.tsx`）

```tsx
// 最后一个参数列出页面及其组件需要按需加载的翻译命名空间。
// 这些资源与页面代码块并行加载。外壳命名空间（common、auth 等）始终会加载。
const {Resource}ListPage = lazyNamed(() => import("@/pages/{area}/list"), "{Resource}ListPage", ["{ns}"]);
// 管理端：在 AppShell.children 下注册，使用权限守卫
{ path: "{resources}", element: <RouteGuard perms={[{Module}Permissions.{Resources}.View]}><{Resource}ListPage /></RouteGuard> },
// 租户端：在 AppShell.children 下注册，只包装 Suspense
{ path: "{area}/{resources}", element: withSuspense(<{Resource}ListPage />) },
```

## 第 6 步：仅管理端需要同步权限

在 `src/lib/permissions.ts` 添加常量（`{Module}Permissions.{Resources}.View` = `"Permissions.{Resources}.View"`）。若角色编辑器需要展示，也要添加 `PERMISSION_CATALOG` 条目。参见 `add-permission`。

## 第 7 步：Playwright 测试（`tests/{area}/{resource}.spec.ts`）

```ts
test.beforeEach(async ({ page }) => {
  // 管理端：seedAuthedSession(page, { ...TEST_USER, permissions: [...ADMIN_PERMS] }); await installAdminShellMocks(page);
  // 租户端：await seedAuthedSession(page, TEST_USER); await installShellMocks(page);
  await mockJsonResponse(page, "**/api/v1/{module}/{resources}**", paged([SAMPLE]));   // 先设置外壳模拟，再设置页面模拟
});
```

使用 `mockProblemDetails(...)` 模拟错误。租户端列表同时渲染移动版和桌面版，严格模式可能匹配两项。对行做断言时使用 `.last()` 或将查找范围限制在对话框内。

## 第 8 步：验证

```bash
cd clients/{app} && npm run lint && npm run build && npm run test:e2e
```

`lint` 会拦截 `src/pages` / `src/components` 中未翻译的 JSX 文本；`build`（`tsc -b`）会拦截当前命名空间中缺少的键。两者都无法发现 `aria-label`、`placeholder`、`title` 或 `toast("…")` 中的字面量，需手动检查（见 `.agents/rules/frontend/shared.md` 的翻译章节）。

## 检查清单

- [ ] API 模块手写类型，使用 `apiFetch`，参数大小写符合应用约定（管理端 PascalCase，租户端 camelCase）。
- [ ] 英文键已加入 `src/locales/en-US/{ns}.json`（pt-BR 可选），所有可见文本、toast 和 `aria-label` 均使用 `t()`。
- [ ] 页面使用**具名导出**，`useQuery` 使用分层键及 `placeholderData: keepPreviousData`。
- [ ] 写操作通过 `mutate(arg)` 传递数据，在 `onSuccess` 中使缓存失效。
- [ ] 路由使用 `lazyNamed`，管理端包裹 `<RouteGuard perms>`，租户端包裹 `withSuspense`。
- [ ] 管理端已在 `lib/permissions.ts` 同步权限。
- [ ] Playwright 测试预置会话、模拟外壳与页面请求，`lint`、`build`、`test:e2e` 均通过。
