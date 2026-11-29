using System.Data;
using System.Text.Json;
using FluentValidation;
using FSH.Framework.Core.Context;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Certificates.Features.v1.Batches;

public sealed class ListRosterIssuesQueryValidator : AbstractValidator<ListRosterIssuesQuery>
{
    /// <summary>Bounds issue pagination and limits filters to supported severities and identifiers.</summary>
    public ListRosterIssuesQueryValidator()
    {
        RuleFor(x => x.ValidationId).NotEmpty();
        RuleFor(x => x.Severity).Must(s => s is null or "error" or "warning");
        RuleFor(x => x.Code).MaximumLength(100);
        RuleFor(x => x.RowId).MaximumLength(20);
        RuleFor(x => x.PageNumber).InclusiveBetween(1, 1000000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class ListRosterRowsQueryValidator : AbstractValidator<ListRosterRowsQuery>
{
    /// <summary>Validates the state filter and the requested window before reading the validation snapshot.</summary>
    public ListRosterRowsQueryValidator()
    {
        RuleFor(x => x.ValidationId).NotEmpty();
        RuleFor(x => x.Status).Must(s => s is null or "ready" or "review" or "blocked" or "excluded");
        RuleFor(x => x.PageNumber).InclusiveBetween(1, 1000000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}

public sealed class RosterPages(CertificatesDbContext db, ICurrentUser actor) : IQueryHandler<ListRosterIssuesQuery, PagedResponse<RosterIssue>>,
    IQueryHandler<ListRosterRowsQuery, PagedResponse<ReviewRow>>
{
    private sealed record PageEntry(int Position, string Data);

    /// <summary>Reads stable, independently filterable issues from the current validation. Only the requested page of private values leaves PostgreSQL.</summary>
    public async ValueTask<PagedResponse<RosterIssue>> Handle(ListRosterIssuesQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        string tenant = await RequireSnapshotAsync(query.BatchId, query.ValidationId, cancellationToken).ConfigureAwait(false);
        var entries = db.Database.SqlQuery<PageEntry>($"""
            SELECT e.n::int AS "Position", e.item::text AS "Data" FROM certificates."RosterOperations" v
            CROSS JOIN LATERAL jsonb_array_elements(v."IssuesJson") WITH ORDINALITY AS e(item,n)
            WHERE v."TenantId" = {tenant} AND v."BatchId" = {query.BatchId} AND v."Id" = {query.ValidationId}
              AND e.item->>'severity' = COALESCE({query.Severity}, e.item->>'severity')
              AND e.item->>'code' = COALESCE({query.Code}, e.item->>'code')
              AND e.item->>'rowId' = COALESCE({query.RowId}, e.item->>'rowId')
            """);
        var page = await ReadPageAsync(entries, query.PageNumber, query.PageSize,
            data => JsonSerializer.Deserialize<RosterIssue>(data, RosterReview.Json)!, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return page;
    }

    /// <summary>Pages matching source rows in original order and overlays only the edits captured by this validation.</summary>
    public async ValueTask<PagedResponse<ReviewRow>> Handle(ListRosterRowsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        string tenant = await RequireSnapshotAsync(query.BatchId, query.ValidationId, cancellationToken).ConfigureAwait(false);
        var entries = db.Database.SqlQuery<PageEntry>($"""
            SELECT e.n::int AS "Position", jsonb_build_object(
                'outcome', e.item, 'cells', i."RecordsJson"->(e.n::int-1),
                'overrides', v."OverridesJson"->('r' || e.n),
                'start', i."SourceLines"[2*e.n::int-1], 'end', i."SourceLines"[2*e.n::int])::text AS "Data"
            FROM certificates."RosterOperations" v JOIN certificates."Imports" i ON i."Id"=v."ImportId" AND i."TenantId"=v."TenantId"
            CROSS JOIN LATERAL jsonb_array_elements(v."RowGroupsJson") WITH ORDINALITY AS e(item,n)
            WHERE v."TenantId" = {tenant} AND v."BatchId" = {query.BatchId} AND v."Id" = {query.ValidationId}
              AND e.item->>'status' = COALESCE({query.Status}, e.item->>'status')
            """);
        var page = await ReadPageAsync(entries, query.PageNumber, query.PageSize, ReadRow, cancellationToken).ConfigureAwait(false);
        await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        return page;
    }

    /// <summary>Requires a tenant-visible batch and its current snapshot in the same database snapshot as pagination.</summary>
    private async Task<string> RequireSnapshotAsync(Guid batch, Guid validation, CancellationToken ct)
    {
        var current = await db.Batches.Where(b => b.Id == batch).Select(b => new { b.ValidationId, b.DataRevision }).SingleOrDefaultAsync(ct).ConfigureAwait(false)
            ?? throw new StudioException(404, "BATCH_NOT_FOUND");
        if (current.ValidationId != validation)
        {
            throw new StudioException(409, "VALIDATION_STALE", revision: current.DataRevision);
        }
        return actor.GetTenant() ?? throw new StudioException(404, "BATCH_NOT_FOUND");
    }

    /// <summary>Builds a shared page envelope, including the correct count for an empty or out-of-range page.</summary>
    private static async Task<PagedResponse<T>> ReadPageAsync<T>(IQueryable<PageEntry> entries, int number, int size, Func<string, T> read, CancellationToken ct)
    {
        long count = await entries.LongCountAsync(ct).ConfigureAwait(false);
        var items = await entries.OrderBy(e => e.Position).Skip((number - 1) * size).Take(size).Select(e => e.Data).ToListAsync(ct).ConfigureAwait(false);
        return new() { TotalCount = count, PageNumber = number, PageSize = size, TotalPages = (int)Math.Ceiling((double)count / size),
            Items = items.Select(read).ToList() };
    }

    /// <summary>Reconstructs one selected row with stable column IDs, effective values and the original physical line range.</summary>
    private static ReviewRow ReadRow(string data)
    {
        using var document = JsonDocument.Parse(data);
        var row = document.RootElement;
        var outcome = row.GetProperty("outcome").Deserialize<RowOutcome>(RosterReview.Json)!;
        var values = row.GetProperty("cells").EnumerateArray().Select((v, i) => ("c" + (i + 1), v.GetString()!)).ToDictionary();
        if (row.GetProperty("overrides") is { ValueKind: JsonValueKind.Object } edits)
        {
            foreach (var edit in edits.EnumerateObject())
            {
                values[edit.Name] = edit.Value.GetString()!;
            }
        }
        return new("r" + outcome.Number, outcome.Number, row.GetProperty("start").GetInt32(), row.GetProperty("end").GetInt32(),
            values, outcome.Status, outcome.ReasonCodes);
    }
}
