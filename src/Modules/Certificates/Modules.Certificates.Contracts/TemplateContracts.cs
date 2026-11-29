using System.Text.Json;
using FSH.Framework.Shared.Persistence;
using Mediator;

namespace FSH.Modules.Certificates.Contracts;

public sealed record PublishRequest(int ExpectedRevision, string Name, Guid? TemplateId = null, Guid? ExpectedLatestVersionId = null);
public sealed record PublishTemplateCommand(Guid DraftId, string IdempotencyKey, PublishRequest Request) : ICommand<TemplateVersionDto>;
public sealed record TemplateVersionDto(Guid TemplateId, Guid TemplateVersionId, int VersionNumber, string Name, Guid? ThumbnailFileId, DateTime PublishedAt);
public sealed record TemplateSummary(Guid TemplateId, string Name, Guid LatestVersionId, int VersionNumber, Guid? ThumbnailFileId, DateTime UpdatedAt);
public sealed record TemplateDetail(Guid TemplateId, Guid TemplateVersionId, int VersionNumber, string Name, Guid? ThumbnailFileId, DateTime PublishedAt, JsonElement Scene);
public sealed record SearchTemplatesQuery(string? Search, int PageNumber, int PageSize) : IQuery<PagedResponse<TemplateSummary>>;
public sealed record ListVersionsQuery(Guid TemplateId, int PageNumber, int PageSize) : IQuery<PagedResponse<TemplateVersionDto>>;
public sealed record ReadVersionQuery(Guid VersionId) : IQuery<TemplateDetail>;
