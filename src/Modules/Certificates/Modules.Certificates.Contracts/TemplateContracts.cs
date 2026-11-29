namespace FSH.Modules.Certificates.Contracts;

public sealed record TemplateVersionDto(Guid TemplateId, Guid TemplateVersionId, int VersionNumber, string Name, Guid? ThumbnailFileId, DateTime PublishedAt);
