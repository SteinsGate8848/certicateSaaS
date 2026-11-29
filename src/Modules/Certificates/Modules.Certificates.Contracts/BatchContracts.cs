using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record CreateBatchRequest(string Name, Guid TemplateVersionId);
public sealed record CreateBatchCommand(CreateBatchRequest Request, string IdempotencyKey) : ICommand<BatchDto>;
public sealed record GetBatchQuery(Guid BatchId) : IQuery<BatchDto>;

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
