# 数据库与 EF Core 约定

修改实体、DbContext、迁移或查询筛选器前，请阅读本文。

## 实体

- `BaseEntity` 包含 `Id`、`CreatedAt`、`UpdatedAt`、`TenantId`。
- `AggregateRoot` 在 `BaseEntity` 的基础上增加领域事件（`IHasDomainEvents`、`_domainEvents` 列表）。
- 标记接口包括 `IHasTenant`、`IAuditableEntity`、`ISoftDeletable`、`IGlobalEntity`。
- 领域事件继承记录类型 `DomainEvent`，包含 `EventId`、`OccurredOnUtc`、`CorrelationId`、`TenantId`。集成事件实现 `IIntegrationEvent`，对应的处理器实现 `IIntegrationEventHandler<T>`。

## 租户隔离（默认启用）

- `BaseDbContext` 自动为每个实体应用租户查询筛选器。**租户隔离默认启用。**
- **只能**通过 `IGlobalEntity` 显式退出隔离，例如 `BillingPlan`、`ImpersonationGrant`、`Outbox` 和 `InboxMessage`。
- 派生 DbContext 如果重写 `OnModelCreating`，**必须最后调用 `base.OnModelCreating(modelBuilder)`**，否则自动应用的筛选器会丢失。
- 跨租户读取应使用 `IgnoreQueryFilters()`，并**显式重新筛选**。不要依赖筛选器恰好缺失。
- **查询筛选器命名。** 软删除筛选器有名称，Finbuckle 管理的租户筛选器保持匿名。不要给租户筛选器重新命名。

## AsNoTracking 的适用范围

- 对只读查询添加 `.AsNoTracking()`，规约默认启用此项。
- **先读实体、再修改并调用 `SaveChanges` 的查询必须保留跟踪。** 若在这类查询添加 `AsNoTracking()`，修改将无法持久化。分析器 AP010 在此场景中的提示属于误报。
- `AnyAsync(...)` 不会实例化实体，添加 `AsNoTracking()` 没有效果，可以省略。

## 导航集合中子实体的值生成

若子实体**只能**通过父实体的导航集合访问，请在其 EF 配置中添加 `Property(x => x.Id).ValueGeneratedNever()`。否则 EF 会将它标记为 `Modified` 而非 `Added`，插入操作可能静默失败。

## 迁移

所有迁移集中在**同一个**项目 `src/Host/FSH.Starter.Migrations.PostgreSQL` 中，按**模块目录**组织（`Identity/`、`Catalog/`、`Chat/` 等），每个模块有独立的 `{Module}DbContextModelSnapshot`。

```bash
dotnet ef migrations add {Name} \
  --project src/Host/FSH.Starter.Migrations.PostgreSQL \
  --startup-project src/Host/FSH.Starter.Api \
  --context {Module}DbContext
```

- **`migrations remove` 会操作快照**。执行 `migrations add` 前先完整构建以更新快照，否则可能丢失上一次迁移。
- API 启动时不执行数据库迁移，由独立宿主 `DbMigrator` 完成。支持 `apply`（默认）、`seed`、`seed-demo`（仅开发环境）和 `list-pending`，可传入 `--tenant <id>`、`--catalog-only`、`--seed`。迁移器先迁移租户目录，再迁移各租户的模块架构，使用 PostgreSQL 咨询锁串行执行。
- `dotnet-ef` 的版本固定在 `.config/dotnet-tools.json`，请先运行 `dotnet tool restore`。

## EF 相关测试

- 集成测试通过 Testcontainers 运行真实的 PostgreSQL，**必须先启动 Docker**。
- 在集成测试中，必须在调用 `UserManager` 或 `DbContext` 的**同一方法内直接设置** Finbuckle 租户上下文。若在异步辅助方法中设置，返回后 AsyncLocal 的值会丢失，租户查询筛选器将触发空引用异常。
