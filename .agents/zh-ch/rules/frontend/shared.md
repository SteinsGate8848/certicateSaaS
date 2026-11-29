# 前端通用约定

本文适用于 `clients/admin` 和 `clients/dashboard`。进行 React 开发前先阅读本文，再查阅对应应用的文档（`admin.md` / `dashboard.md`）了解各自的约定。

技术栈包括 React 19、Vite 8、TypeScript 6、TanStack Query v5、React Router 7、Radix UI、Tailwind v4、class-variance-authority（shadcn 风格）及 `@microsoft/signalr`。路径别名 `@` 指向 `src`，定义在 `vite.config.ts`。

## API 客户端（`src/lib/api-client.ts`、`src/api/*`）

- 统一通过 `apiFetch<T>(path, init)` 发起 fetch 请求，不使用 axios。
- **手写类型**。管理端的开发依赖虽声明了 `openapi-typescript`，但没有代码生成步骤。使用 `type` 定义 DTO，并声明 `const BASE = "/api/v1/..."`，放在各自的 `src/api/{feature}.ts` 中。异步函数只需调用 `apiFetch`。
- 认证请求头 `Authorization: Bearer <access>` 的令牌来自 `tokenStore.getAccessToken()`，设置 `skipAuth:true` 时跳过。
- 租户请求头为小写 `tenant`，默认值取 `tokenStore.getTenant() ?? env.defaultTenant`，可按请求覆盖。
- 非成功响应按 RFC 9457 的 `application/problem+json` 解析，然后抛出 `ApiRequestError(status, message, problem)`。204 或空响应返回 `undefined`。
- **并发刷新合并为一次。** 收到 401 且有刷新令牌时，调用 `POST /api/v1/identity/token/refresh`，传入 `{token, refreshToken}`。模块级 `refreshPromise` 合并并发请求。服务端通过 `token` 字段返回新令牌，字段名并非 `accessToken`。原请求只重试一次。
- 搜索端点使用 `URLSearchParams` 构造参数，键使用与 API 匹配的 **PascalCase**，例如 `PageNumber`、`PageSize`。

## 运行时环境配置（`src/env.ts`）

`loadRuntimeConfig()` 在启动时读取一次 `/config.json`，`main.tsx` 会等待其完成后再挂载 React。过早读取 `env` 的 getter 会抛出异常。同一构建镜像可用于各环境，由运维写入 `config.json`。唯一的 `VITE_*` 变量 `VITE_API_BASE_URL` **仅配置 Vite 开发代理目标**。运行时的 apiBase 来自 `config.json`，随包提供的 `apiBase: ""` 表示相对路径。

## 数据请求（TanStack Query v5）

- 共用 `queryClient`（`src/lib/query-client.ts`），配置 `staleTime: 30_000`、`refetchOnWindowFocus:false`。401/403 不重试，其他错误按 `failureCount < 2` 判断。
- **查询键直接写成分层数组字面量**，参数对象放在末尾。例如 `["users", {pageNumber, searchTerm}]`、`["user", id]`、`["user", id, "roles"]`。项目没有集中式键工厂。
- 在页面组件内直接调用 `useQuery` 和 `useMutation`。成功后在 `onSuccess` 中执行 `queryClient.invalidateQueries({ queryKey: ["users"] })` 使缓存失效。分页使用 `placeholderData: keepPreviousData`。

### ⚠️ 通过 `mutate(arg)` 避免竞态（黄金规则第 9 条）

`useMutation` 在执行时读取选项，因此调用时产生的数据（如 `crypto.randomUUID()` 生成的客户端 ID）必须**通过 `mutate(arg)` 传递**，再从 `variables` 参数读取，适用于 `onMutate`、`onSuccess` 和 `onError`。不要从回调闭包中的组件状态取值，否则快速连续调用两次可能冲突。

```ts
mutation.mutate({ text, clientId: crypto.randomUUID() });
// onMutate: ({ clientId }) => 乐观插入临时项 `temp:${clientId}`
// onSuccess: (real, { clientId }) => 将临时项替换为真实结果
// onError:   (_e, { clientId }) => 回滚
```

## 路由（`routes.tsx`、`App.tsx`）

- `createBrowserRouter` 采用扁平配置。页面使用**具名导出**，由 `lazyNamed(importer, name, namespaces)` 辅助函数加载。它将具名导出适配为 `React.lazy` 所需的默认导出格式，并与页面代码块一起加载该路由的翻译命名空间。页面本身不写默认导出。
- **首屏包。** `vite.config.ts` 将入口静态导入的所有内容（Rolldown 的 `$initial` 标签）分成一个 `vendor` 和一个 `app` 代码块，路由页面仍按需加载。仅登录后使用的较大依赖（SignalR、zod 表单、cmdk）应移出 `main.tsx` 的静态依赖图，改用动态 `import()` 加载。
- 嵌套顺序为公开认证路由 → `<ProtectedRoute/>` → `<AppShell/>` → 子页面。错误元素使用 `errorElement: <RouteError/>`。
- 提供程序树为 `ThemeProvider > QueryClientProvider > AuthProvider > … > RouterProvider`，另挂载 `sonner` 的 `<Toaster/>`。

## 认证（`src/auth/`）

`token-store.ts`（localStorage 与发布/订阅）、`jwt.ts`（`decodeJwt`）、`AuthProvider` / `useAuth()` 以及 `ProtectedRoute` 共同处理认证。登录时调用 `POST /api/v1/identity/token/issue` 并设置请求头 `X-FSH-App: "admin"|"dashboard"`。**localStorage 键按应用隔离**（`fsh.admin.*` / `fsh.dashboard.*`），支持两个应用并行使用。各应用的权限来源见对应文档。

## 设计系统（Tailwind v4，shadcn 风格）

- **`cn()` 位于 `src/lib/cn.ts`**，实现为 `twMerge(clsx(...))`。不要从 `lib/utils.ts` 引入。`components.json` 的设置为 `style:new-york`、`baseColor:slate`、`cssVariables:true`、`iconLibrary:lucide`。
- `src/components/ui/` 中的基础 UI 组件使用 cva，组合 `cva(base, { variants, defaultVariants })`、Radix 的 `Slot` / `asChild` 及 `cn(buttonVariants({...}))`。管理端布局组件在 `src/components/list/`，租户端有类似目录，均通过 `index.ts` 重新导出。
- **Tailwind v4 以 CSS 为配置入口，没有 `tailwind.config`。** 使用 `@tailwindcss/vite` 插件，样式入口为 `src/styles/globals.css`，由 `main.tsx` 导入。设计令牌从 `:root` 中的 oklch 基础色映射到语义变量，再通过 `@theme inline { --color-*: var(--…) }` 暴露为工具类。深色变体使用 `@custom-variant dark (&:is(.dark *))`。
- 在 `globals.css` 定义新令牌，依次添加基础值、语义变量和 `@theme inline` 映射，再使用对应工具类。不要在组件里硬编码颜色。

### 两个应用各自的设计规范

| 项目 | 管理端（运营人员） | 租户端（租户用户） |
|---|---|---|
| 中性色 | 偏冷，色相 240，色度为接近零的正值 | **色度为 0**，已移除暖色偏色 |
| 强调色 | 固定使用黄绿色（`--accent-signal`） | 默认玫瑰色，可通过 `.accent-{rose,indigo,violet,sky,emerald,amber}` **切换** |
| 字体 | Geist / Geist Mono | Figtree（辅助色为藏红花色） |

“中性色的色度必须为 0”仅适用于**租户端**。管理端刻意保留冷色调，请遵循正在编辑的应用所用的规范。

## 实时通信（SignalR）

`src/realtime/realtime-context.tsx` 通过一个 `HubConnection` 连接 `/api/v1/realtime/hub`。只有已认证会话打开 Hub 时，才**动态导入** `@microsoft/signalr`（约 37 KB）。通过 `accessTokenFactory` 提供认证令牌，登录、刷新或切换模拟身份时通过 `tokenEpoch` 强制重连（由 `tokenStore.subscribe` 递增）。使用 `useRealtimeEvent("EventName", handler, deps)` 订阅事件，处理函数保存在 ref 中。新增事件名须预先在提供程序的事件列表注册。

## 翻译（i18next）

用户能看到的所有字符串均通过 `t()` 输出，项目当前提供英语和葡萄牙语。后端根据 `Accept-Language` 请求头（由 `apiFetch` 发送）自行协商消息语言，因此直接展示 ProblemDetails 文本即可。详见 `.agents/rules/localization.md`。

- **每个业务区域一个命名空间。** 在 `src/locales/en-US/{ns}.json` 中维护英文资源，并在 `src/i18n.ts` 注册一行。外壳渲染所需的命名空间（布局、登录、横幅、通知铃铛，以及管理端首页）放入预加载映射（管理端 `EAGER_CATALOGS`，租户端 `eagerCatalogs`），随主包发布。其余放入延迟加载映射（`LAZY_CATALOGS` / `lazyCatalogs`），写成 `() => import(...)`。**所有使用该命名空间的页面或组件，其路由都要在 `lazyNamed(importer, name, ["ns", …])` 中列出它**，以便与页面代码并行加载。遗漏时页面会显示推测出的标签，开发日志出现 `[i18n] missing key`。`src/locales/pt-BR/{ns}.json` 是可选的，`src/locales/pt-BR.ts` 将所有葡萄牙语文件打入一个延迟加载的代码块。缺少译文的键回退到英文。
- 文件内使用**用点分隔的扁平键**，例如 `"header.title"`、`"create.validation.url"`。变量插值使用 `{{name}}`。数量使用 `_one` / `_other` 及 `{{count, number}}`，调用时传入 `{ count }`。
- **组件内**使用 `const { t } = useTranslation("ns")`。跨命名空间时可用列表形式 `useTranslation(["activity", "audits"])` 并调用 `t("audits:…")`，也可在辅助函数需要固定命名空间时提供第二个翻译器（例如通过 `const { t: tCommon } = useTranslation("common")` 为 `describeUploadError` 提供翻译器）。键名无需重复当前翻译器已绑定的命名空间。
- **翻译键有类型约束。** `src/i18next.d.ts` 根据 en-US 资源定义每个键的类型，先在 JSON 中添加键，否则 `tsc -b` 会失败。接收翻译器的辅助函数用 `TFunction<"ns">`。导航项、标签页、枚举标签等数据中的键用 `ParseKeys<"ns">`。枚举标签由针对枚举类型检查的映射（`satisfies Record<Status, ParseKeys<"ns">>`）生成，新增枚举成员而未加标签会编译失败。计费与身份模拟的状态映射在 `src/lib/status-keys.ts`，通过 `statusKey()` 读取。若状态是在构建后新增，则返回 `undefined`，调用方可显示原始值。`tests/i18n/status-keys.spec.ts` 对照这些映射及两份语言资源检查后端枚举的每个成员。传入 `defaultValue` 时模板键仍可编译，但不会校验键名，项目中还有少量此类用法。
- **lint 会阻止未翻译的 JSX 文本**（规则 `i18next/no-literal-string`、模式 `jsx-text-only`，覆盖 `src/pages` 和 `src/components`）。`<code>` / `<kbd>` 内文本、仅包含符号的片段、产品名和构建标签已由 `eslint.config.js` 的模式放行。其余文本应移入翻译资源，不得用 `eslint-disable` 禁用检查。属性值（`aria-label`、`placeholder`、`title`）、JSX 外的字符串（`toast.success("…")`、zod 消息）以及这两个目录之外的 JSX 仍须人工审查。
- **测试。** `tests/i18n/parity.spec.ts` 会检查 pt-BR 是否出现 en-US 缺少的键，以及两种语言的 `{{variables}}` 变量是否一致，任一异常都会导致测试失败。允许缺少葡萄牙语译文。

## 测试（Playwright，模拟路由请求）

- `playwright.config.ts` 配置 `testDir: ./tests`，使用 Chromium，自动执行 `npm run dev`，无须真实后端。
- 测试放在 `tests/{area}/{name}.spec.ts`，辅助函数放在 `tests/helpers/`。
- **预置 JWT。** `seedAuthedSession(page, TEST_USER)` 构造测试 JWT，通过 `addInitScript` 在 React 启动前将 `fsh.{app}.*` 写入 localStorage。测试不会请求服务端，因此签名无须有效。
- **模拟路由请求。** 使用 `mockJsonResponse(page, urlGlob, body)` / `mockProblemDetails(...)`。`installShellMocks(page)` 模拟 `AppShell` 发起的所有请求，并**中止** SSE/SignalR。Playwright 优先匹配最后注册的规则，因此在 `beforeEach` 中先注册通用外壳模拟，再注册优先级更高的页面专属模拟。
- `beforeEach` 中依次调用 `seedAuthedSession(page, TEST_USER)` 和 `installShellMocks(page)`。

## 添加页面或功能的通用步骤

1. API：扩展 `src/api/{feature}.ts`，手写类型，并调用 `apiFetch`。
2. 页面：在 `src/pages/{area}/{name}.tsx` 中使用**具名导出**。`useQuery` 使用分层键，`useMutation` 在 `onSuccess` 中使缓存失效，单次调用的数据经 `mutate(arg)` 传递。文本通过所属区域命名空间的 `t()` 获取，键添加到 `src/locales/en-US/{ns}.json`（见翻译一节）。
3. 路由：添加 `const X = lazyNamed(() => import("@/pages/area/name"), "XPage", ["ns"])`，列出按需加载的翻译命名空间，并在 `AppShell` 下添加子路由。
4. 测试：在 `tests/{area}/{name}.spec.ts` 中预置会话，添加外壳和页面请求模拟。

再按 `admin.md` / `dashboard.md` 完成各应用特有的步骤，包括表单、权限检查和 Suspense 等。
