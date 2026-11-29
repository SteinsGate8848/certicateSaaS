using System.Text.Json;
using FluentValidation;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Certificates.Features.v1.Templates;

public sealed class SearchTemplatesQueryValidator : AbstractValidator<SearchTemplatesQuery>
{
    /// <summary>Bounds the page, offset and optional literal name filter.</summary>
    public SearchTemplatesQueryValidator()
    {
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.PageNumber).InclusiveBetween(1, 1000000);
        RuleFor(x => x.Search).MaximumLength(160);
    }
}

public sealed class ListVersionsQueryValidator : AbstractValidator<ListVersionsQuery>
{
    /// <summary>Bounds pagination over one tenant asset's history.</summary>
    public ListVersionsQueryValidator()
    {
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.PageNumber).InclusiveBetween(1, 1000000);
    }
}

public sealed class TemplateQueries(CertificatesDbContext db) : IQueryHandler<SearchTemplatesQuery, PagedResponse<TemplateSummary>>,
    IQueryHandler<ListVersionsQuery, PagedResponse<TemplateVersionDto>>, IQueryHandler<ReadVersionQuery, TemplateDetail>
{
    /// <summary>Returns a page of latest tenant versions sorted by publication time. Search uses only the current name.</summary>
    public async ValueTask<PagedResponse<TemplateSummary>> Handle(SearchTemplatesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var latest = db.TemplateVersions.AsNoTracking().Where(v => !db.TemplateVersions.Any(n => n.TemplateId == v.TemplateId && n.VersionNumber > v.VersionNumber));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            string literal = query.Search.Trim().Replace("!", "!!", StringComparison.Ordinal).Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal);
            latest = latest.Where(v => EF.Functions.ILike(v.Name, "%" + literal + "%", "!"));
        }
        var rows = latest.OrderByDescending(v => v.PublishedAt).ThenBy(v => v.Id)
            .Select(v => new TemplateSummary(v.TemplateId, v.Name, v.Id, v.VersionNumber, null, v.PublishedAt));
        return await PageAsync(rows, query.PageNumber, query.PageSize, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a template's versions newest first. An unknown or inaccessible template produces a 404.</summary>
    public async ValueTask<PagedResponse<TemplateVersionDto>> Handle(ListVersionsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var rows = db.TemplateVersions.AsNoTracking().Where(v => v.TemplateId == query.TemplateId).OrderByDescending(v => v.VersionNumber)
            .Select(v => new TemplateVersionDto(v.TemplateId, v.Id, v.VersionNumber, v.Name, null, v.PublishedAt));
        var page = await PageAsync(rows, query.PageNumber, query.PageSize, cancellationToken).ConfigureAwait(false);
        return page.TotalCount > 0 ? page : throw new StudioException(404, "TEMPLATE_NOT_FOUND");
    }

    /// <summary>Loads one tenant version with its original scene and stable private asset IDs.</summary>
    public async ValueTask<TemplateDetail> Handle(ReadVersionQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var v = await db.TemplateVersions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == query.VersionId, cancellationToken).ConfigureAwait(false)
            ?? throw new StudioException(404, "TEMPLATE_NOT_FOUND");
        return new(v.TemplateId, v.Id, v.VersionNumber, v.Name, null, v.PublishedAt, JsonSerializer.Deserialize<JsonElement>(v.Scene));
    }

    /// <summary>Counts filtered rows and materializes the requested page from an ordered projection.</summary>
    private static async Task<PagedResponse<T>> PageAsync<T>(IQueryable<T> rows, int number, int size, CancellationToken ct)
    {
        long count = await rows.LongCountAsync(ct).ConfigureAwait(false);
        var items = await rows.Skip((number - 1) * size).Take(size).ToListAsync(ct).ConfigureAwait(false);
        return new() { Items = items, TotalCount = count, PageNumber = number, PageSize = size, TotalPages = (int)Math.Ceiling((double)count / size) };
    }
}
