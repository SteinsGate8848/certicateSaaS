---
name: query-patterns
description: 使用 FSH 的 DbContext LINQ 和 PagedResponse 实现读取查询，包括分页、搜索、筛选、排序及单实体读取。适用于新增 GET 端点，另见 add-feature。
---

# 查询模式

通常直接在模块 DbContext 上使用 **`IQueryable`**（`AsNoTracking`），并手动分页。没有通用仓储，也没有 `PaginatedListAsync`、`EntitiesByPaginationFilterSpec` 或 `PaginationFilter`。分页结果使用 `PagedResponse<T>`（`FSH.Framework.Shared.Persistence`），没有 `PagedList<T>` 类型。

## 分页搜索查询

```csharp
// Contracts/v1/{Area}/
public sealed record Search{Entities}Query(
    string? Search = null,
    bool? IsActive = null,
    int PageNumber = 1,
    int PageSize = 20,
    string? SortBy = null,
    string? SortDir = null) : IQuery<PagedResponse<{Entity}Dto>>;
```

```csharp
// Features/v1/{Area}/Search{Entities}/
public sealed class Search{Entities}QueryHandler({X}DbContext dbContext)
    : IQueryHandler<Search{Entities}Query, PagedResponse<{Entity}Dto>>
{
    public async ValueTask<PagedResponse<{Entity}Dto>> Handle(
        Search{Entities}Query query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        int page = query.PageNumber < 1 ? 1 : query.PageNumber;
        int size = Math.Clamp(query.PageSize, 1, 100);

        var q = dbContext.{Entities}.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(query.Search))
            q = q.Where(x => EF.Functions.ILike(x.Name, $"%{query.Search}%"));
        if (query.IsActive is { } active)
            q = q.Where(x => x.IsActive == active);

        q = ApplySort(q, query.SortBy, query.SortDir);

        long total = await q.LongCountAsync(cancellationToken).ConfigureAwait(false);
        var items = await q.Skip(PaginationExtensions.GetOffset(page, size)).Take(size) // 计算偏移量时防止溢出
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        return new PagedResponse<{Entity}Dto>
        {
            Items = items.Select(x => x.ToDto()).ToList(),
            PageNumber = page, PageSize = size,
            TotalCount = total,
            TotalPages = (int)Math.Ceiling(total / (double)size)
        };
    }

    private static IQueryable<{Entity}> ApplySort(IQueryable<{Entity}> q, string? by, string? dir)
    {
        bool desc = string.Equals(dir, "desc", StringComparison.OrdinalIgnoreCase);
        return by?.ToLowerInvariant() switch
        {
            "name" => desc ? q.OrderByDescending(x => x.Name) : q.OrderBy(x => x.Name),
            _      => q.OrderByDescending(x => x.CreatedOnUtc)
        };
    }
}
```

租户和软删除筛选器自动生效，无须重复筛选。使用 `.ToDto()` 映射为 DTO，不要直接返回实体。

## 单实体查询

```csharp
public sealed record Get{Entity}Query(Guid Id) : IQuery<{Entity}Dto>;

public sealed class Get{Entity}QueryHandler({X}DbContext dbContext)
    : IQueryHandler<Get{Entity}Query, {Entity}Dto>
{
    public async ValueTask<{Entity}Dto> Handle(Get{Entity}Query query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var entity = await dbContext.{Entities}.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == query.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new NotFoundException($"{Entity} {query.Id} not found")
                .Localized<{X}Resources>("{X}.{Entity}NotFound", query.Id);   // 键位于 {X}Resources.resx
        return entity.ToDto();
    }
}
```

## 端点

```csharp
// 列表查询，通过 [AsParameters] 绑定参数
endpoints.MapGet("/{entities}", async ([AsParameters] Search{Entities}Query query,
        IMediator mediator, CancellationToken ct) => Results.Ok(await mediator.Send(query, ct)))
    .WithName("Search{Entities}").RequirePermission({X}Permissions.{Entities}.View);

// 单条查询
endpoints.MapGet("/{entities}/{id:guid}", async (Guid id,
        IMediator mediator, CancellationToken ct) => Results.Ok(await mediator.Send(new Get{Entity}Query(id), ct)))
    .WithName("Get{Entity}").RequirePermission({X}Permissions.{Entities}.View);
```

分页查询**必须有验证器**（`Search{Entities}QueryValidator`），检查 `PageNumber >= 1`，并将 `PageSize` 限制在 `[1,100]` 内。此要求由 `Architecture.Tests` 强制检查。

## 何时使用规约（Specification）

`Specification<T>`（`src/BuildingBlocks/Persistence/Specifications/`）用于**组合可复用的查询结构**。在派生规约构造函数中使用 `protected Where(...)` / `Include(...)` / `OrderBy(...)`，`AsNoTracking` 默认为 true。规约本身不处理分页。多个处理器共用同一套筛选或关联加载条件时使用规约，其他情况通常直接写 LINQ。
