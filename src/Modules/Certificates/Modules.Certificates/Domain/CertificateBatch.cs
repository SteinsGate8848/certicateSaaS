using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Domain;

/// <summary>A tenant's issuance batch keeps the immutable version selected when preparation began.</summary>
public sealed class CertificateBatch
{
    public Guid Id { get; private set; } = Guid.CreateVersion7();
    public Guid TemplateVersionId { get; init; }
    public string Name { get; init; } = default!;
    public string IdempotencyKey { get; init; } = default!;
    public DateTime CreatedAt { get; private set; } = DateTime.UtcNow;

    public string Status { get; internal set; } = "preparing";
    public int DataRevision { get; internal set; }
    public Guid? ImportId { get; internal set; }
    public Guid? ValidationId { get; internal set; }
    public Guid? PreviewId { get; internal set; }
    public Guid? OrderId { get; internal set; }
    public Guid? LatestExportJobId { get; internal set; }
    public Guid? LatestExportOrderId { get; internal set; }
    public Guid[] ActiveJobIds { get; internal set; } = [];

    /// <summary>Returns the original B1 receipt from immutable fields, including when a client replays creation after progress changes.</summary>
    public BatchDto CreationReceipt()
    {
        return new BatchDto(Id, Name, TemplateVersionId, CreatedAt);
    }

    /// <summary>Returns the current B2 preparation state for this batch and the version originally selected.</summary>
    public BatchDto ToDetail()
    {
        return CreationReceipt() with
        {
            Status = Status,
            DataRevision = DataRevision,
            ImportId = ImportId,
            ValidationId = ValidationId,
            PreviewId = PreviewId,
            OrderId = OrderId,
            LatestExportJobId = LatestExportJobId,
            LatestExportOrderId = LatestExportOrderId,
            ActiveJobIds = ActiveJobIds
        };
    }
}
