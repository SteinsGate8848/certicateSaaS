---
name: add-entity
description: 向现有 FSH 模块添加需要持久化的领域实体或聚合，配置 EF 并创建迁移。可与 add-feature 和 create-migration 配合使用。
argument-hint: "[ModuleName] [EntityName]"
---

# 添加实体

采用富领域模型：`sealed` 聚合、供 EF 使用的私有构造函数、静态工厂、封装行为的方法和领域事件。数据库约定见 `.agents/rules/database.md`。

## 实体：`AggregateRoot<Guid>` 或 `BaseEntity<Guid>`

`BaseEntity<TId>` 只提供 `Id` 和领域事件机制。审计、租户及软删除字段需**通过标记接口按需启用**，基类不包含这些字段。新 ID 使用 **`Guid.CreateVersion7()`**。

```csharp
public sealed class {Entity} : AggregateRoot<Guid>, IHasTenant, IAuditableEntity, ISoftDeletable
{
    public string Name { get; private set; } = default!;
    public Money Price { get; private set; } = default!;

    // IHasTenant
    public string TenantId { get; private set; } = default!;
    // IAuditableEntity
    public DateTimeOffset CreatedOnUtc { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset? LastModifiedOnUtc { get; set; }
    public string? LastModifiedBy { get; set; }
    // ISoftDeletable
    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedOnUtc { get; set; }
    public string? DeletedBy { get; set; }

    private {Entity}() { }   // EF

    public static {Entity} Create(string name, Money price)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(price);

        var entity = new {Entity} { Id = Guid.CreateVersion7(), Name = name.Trim(), Price = price };
        entity.AddDomainEvent(DomainEvent.Create((id, ts) =>
            new {Entity}CreatedDomainEvent(entity.Id, entity.Name, id, ts)));
        return entity;
    }

    public void Rename(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Name = name.Trim();
    }
}
```

说明：业务属性使用 `private set`。`TenantId`、审计和软删除成员需要允许框架（拦截器与 Finbuckle）赋值，因此这些成员不使用 `private set`。创建 ID 使用 `Guid.CreateVersion7()`，不要使用 `Guid.NewGuid()`。

## 业务规则冲突：本地化的 `CustomException`

`ArgumentException` 用于防范编程错误，对客户端表现为 500。客户端可能违反的规则（如非法状态转换、重复记录）应抛出 `CustomException`，设置相应状态码，消息使用英文以便记录日志，再通过 `.Localized` 附加键。

```csharp
public void Archive()
{
    if (Status == {Entity}Status.Archived)
    {
        throw new CustomException(
            $"{Entity} {Id} is already archived.",
            errors: null,
            HttpStatusCode.Conflict)
            .Localized<{X}Resources>("{X}.{Entity}AlreadyArchived", Id);
    }

    Status = {Entity}Status.Archived;
}
```

将英文资源键值添加到 `src/Modules/{X}/Modules.{X}/Localization/{X}Resources.resx`，用 `{0}` 等按顺序对应参数。pt-BR 条目可选。若资源有 `{EnumType}.{Member}` 条目，枚举参数也会翻译。缺键时 `LocalizedKeyReferenceTests` 会使构建失败。规则见 `.agents/rules/localization.md`。

## 领域事件：继承抽象记录 `DomainEvent`

```csharp
public sealed record {Entity}CreatedDomainEvent(
    Guid {Entity}Id, string Name, Guid EventId, DateTimeOffset OccurredOnUtc)
    : DomainEvent(EventId, OccurredOnUtc);
```

使用 `DomainEvent.Create((id, ts) => …)` 辅助方法与 `AddDomainEvent(...)` 引发事件，不使用 `QueueDomainEvent`。

## EF 配置

```csharp
public sealed class {Entity}Configuration : IEntityTypeConfiguration<{Entity}>
{
    public void Configure(EntityTypeBuilder<{Entity}> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ToTable("{Entities}");                       // 数据库架构在 DbContext 上统一设置一次
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Name).IsRequired().HasMaxLength(200);

        // 支持软删除的唯一字段只对未删除的行建立唯一索引
        builder.HasIndex(x => x.Name).IsUnique().HasFilter("\"IsDeleted\" = FALSE");

        // 自有值对象
        builder.OwnsOne(x => x.Price, m =>
        {
            m.Property(p => p.Amount).HasColumnName("PriceAmount").HasPrecision(18, 4);
            m.Property(p => p.Currency).HasColumnName("PriceCurrency").HasMaxLength(3);
        });

        builder.Ignore(x => x.DomainEvents);
    }
}
```

- **不要手工添加用于软删除或租户的 `HasQueryFilter`**，`BaseDbContext` 自动应用两类筛选器。
- 只能通过父实体导航集合访问的子实体，需要在**子实体自身**的配置中设置 `builder.Property(x => x.Id).ValueGeneratedNever()`。否则 EF 将其视为 `Modified`，会执行影响 0 行的 UPDATE。详见 `database.md`。

## 在模块 DbContext 中注册

添加 `DbSet`。`ApplyConfigurationsFromAssembly` 会自动发现配置。

```csharp
public DbSet<{Entity}> {Entities} => Set<{Entity}>();
```

DbContext 已继承 `BaseDbContext`，并**最后**调用 `base.OnModelCreating`，请保留这一顺序。

## 迁移

使用 **create-migration** 技能。先完成构建，确保 `--context` 与目标上下文匹配。

```bash
dotnet ef migrations add Add{Entity} \
  --project src/Host/FSH.Starter.Migrations.PostgreSQL \
  --startup-project src/Host/FSH.Starter.Api \
  --context {X}DbContext
```

## 检查清单

- [ ] 聚合声明为 `sealed`，继承 `AggregateRoot<Guid>`（按需实现 `IHasTenant` / `IAuditableEntity` / `ISoftDeletable`），具有私有构造函数，静态 `Create` 工厂使用 `Guid.CreateVersion7()`。
- [ ] 领域事件继承 `DomainEvent`，通过 `DomainEvent.Create` 和 `AddDomainEvent` 引发。
- [ ] 客户端可能违反的规则抛出 `CustomException(...).Localized<{X}Resources>("…")`，相应英文键值已添加到 `{X}Resources.resx`。
- [ ] EF 配置没有手写软删除或租户筛选器；导航集合中的子实体已配置 `ValueGeneratedNever()`。
- [ ] 已添加 `DbSet`，构建成功，并使用 `--context {X}DbContext` 创建迁移。
