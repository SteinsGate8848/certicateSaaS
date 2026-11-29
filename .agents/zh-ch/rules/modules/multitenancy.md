# Multitenancy 多租户模块

基于 Finbuckle.MultiTenant 管理租户目录、预配、启用、升级和租户主题。该模块属于基础设施，注册顺序靠前。

**实体与 DbContext。** `AppTenantInfo`（租户目录）、`TenantProvisioning` 及 `TenantProvisioningStep`、`TenantTheme`。`TenantDbContext` 在主库中维护租户目录。**功能范围**包括 CreateTenant、ChangeTenantActivation、UpgradeTenant、Get(Tenants/Status/Migrations)、TenantProvisioning（状态、重试）和 TenantTheme（获取、更新、重置）。完整列表见 `Features/v1/` 或 `/scalar`。

## 注意事项

- **Finbuckle 管道顺序**为 Claim → Header → `?tenant=` → DistributedCache → EFCoreStore。`UseMultiTenant()` 在 `UseAuthentication()` **之前**执行，但 Finbuckle 的 `ClaimStrategy` 会自行运行默认认证方案的处理器。因此已认证请求按**租户声明**解析，`tenant` 请求头无法覆盖它。只有匿名请求（登录、刷新）使用请求头（`MultitenancyConstants.Identifier`）确定租户。根租户操作员的覆盖逻辑位于 `MultitenancyModule.ConfigureMiddleware` 的认证后中间件。
- **根租户操作员跨租户访问**由 `ConfigureMiddleware` 中的认证后中间件处理。只有 JWT 的租户声明等于 `MultitenancyConstants.Root.Id` **且** `tenant` 请求头指定其他租户时，才通过 `IMultiTenantContextSetter` 重新解析。依赖身份声明的租户逻辑应放在这里，不能放在 Finbuckle 策略中。
- **`ITenantInitialPasswordBuffer`** 为单例。租户管理员的初始密码由**操作员提供**。`CreateTenantCommandHandler` 在启动预配**前**调用 `Store(tenantId, password)`。后台播种步骤通过 `TryConsume` 一次性取出密码（底层为 `ConcurrentDictionary`，取出即删除）。
- **预配**通过 Hangfire 的 `TenantProvisioningJob` 依次执行 Database → Migrations → Seeding → CacheWarm。Hangfire 存储不可用时回退为内联执行。**只有 `Status == Completed` 才允许激活。**
- `ITenantService.MigrateTenantAsync` / `SeedTenantAsync` 创建新作用域，**先**设置 `IMultiTenantContext`，再运行各 `IDbInitializer`。

租户**隔离**的实现细节（默认开启筛选、以 `IGlobalEntity` 退出、最后调用 `base.OnModelCreating`）见 `database.md`。
