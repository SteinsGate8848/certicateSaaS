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

    public Guid? LockedOrderId { get; internal set; }
    public bool HasIssuedCertificates { get; internal set; }

    /// <summary>Checks the upload's baseline and protects rows bound to a locked order or an issued certificate.</summary>
    internal void RequireReplaceable(int expectedRevision)
    {
        if (LockedOrderId.HasValue || HasIssuedCertificates)
        {
            throw new Features.v1.StudioException(409, "BATCH_IMPORT_LOCKED");
        }
        if (DataRevision != expectedRevision)
        {
            throw new Features.v1.StudioException(409, "DATA_REVISION_CONFLICT", revision: DataRevision);
        }
    }

    /// <summary>Publishes a completed parse and detaches earlier validation, preview and unpaid order results in the same transaction.</summary>
    internal void ApplyImport(CertificateImport import)
    {
        RequireReplaceable(import.ExpectedDataRevision);
        ImportId = import.Id;
        DataRevision++;
        ValidationId = null;
        PreviewId = null;
        OrderId = null;
        LatestExportJobId = null;
        LatestExportOrderId = null;
        Status = "preparing";
    }

    /// <summary>Checks that a review write still targets the current import and an idle batch at the caller's revision.</summary>
    internal void RequireCurrentRoster(Guid importId, int revision)
    {
        if (ImportId != importId || DataRevision != revision)
        {
            throw new Features.v1.StudioException(409, "DATA_REVISION_CONFLICT", revision: DataRevision);
        }
        if (ActiveJobIds.Length > 0)
        {
            throw new Features.v1.StudioException(409, "ROSTER_JOB_IN_PROGRESS");
        }
    }

    /// <summary>Advances the working data revision and expires preparation artifacts. Locked orders and delivered exports retain their snapshots.</summary>
    internal void ReviseRoster()
    {
        DataRevision++;
        ValidationId = null;
        PreviewId = null;
        bool orderOwnsSnapshot = OrderId.HasValue && (OrderId == LockedOrderId || (HasIssuedCertificates && OrderId == LatestExportOrderId));
        if (!orderOwnsSnapshot)
        {
            OrderId = null;
        }
    }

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
