using FSH.Framework.Shared.Persistence;
using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record CreateBatchRequest(string Name, Guid TemplateVersionId);
public sealed record CreateBatchCommand(CreateBatchRequest Request, string IdempotencyKey) : ICommand<BatchDto>;
public sealed record GetBatchQuery(Guid BatchId) : IQuery<BatchDto>;

public sealed record ListBatchesQuery(int PageNumber, int PageSize) : IQuery<PagedResponse<BatchDto>>;
public sealed record ImportRequest(Guid FileAssetId, [property: System.Text.Json.Serialization.JsonRequired] int ExpectedDataRevision);
public sealed record StartImportCommand(Guid BatchId, ImportRequest Request, string IdempotencyKey) : ICommand<JobRef>;
public sealed record GetImportQuery(Guid BatchId, Guid ImportId) : IQuery<ImportDto>;
public sealed record CsvColumn(string Id, string Header, string Letter);
public sealed record CsvSample(string RowId, int RecordNumber, int SourceLineStart, int SourceLineEnd, Dictionary<string, string> Values);
public sealed record ColumnMappingSuggestion(string FieldKey, string ColumnId, string Reason);
public sealed record ImportDto(Guid ImportId, int DataRevision, int RecordCount, CsvColumn[] Columns, CsvSample[] Samples)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public RosterRules? ConfirmedRules { get; init; }
    public ColumnMappingSuggestion[] SuggestedMappings { get; } = [];
}

public sealed record BatchDto(Guid BatchId, string Name, Guid TemplateVersionId, DateTime CreatedAt)
{
    public string Status { get; init; } = "preparing";
    public int DataRevision { get; init; }
    public Guid? ImportId { get; init; }
    public Guid? ValidationId { get; init; }
    public Guid? PreviewId { get; init; }
    public Guid? OrderId { get; init; }
    public Guid? LatestExportJobId { get; init; }
    public Guid? LatestExportOrderId { get; init; }
    public Guid[] ActiveJobIds { get; init; } = [];
}
