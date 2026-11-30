using FluentValidation;
using FSH.Modules.Certificates.Contracts;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed class PreviewCommandValidator : AbstractValidator<PreviewCommand>
{
    /// <summary>Checks the preview envelope and bounds explicit samples before the tenant snapshot is read.</summary>
    public PreviewCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.ValidationId).NotEmpty();
        RuleFor(x => x.Request).Must(r => r.Strategy == "representative" && r.RowIds is null ||
            r.Strategy == "selected" && r.RowIds is { Length: > 0 and <= 20 });
    }
}
public sealed class QuoteCommandValidator : AbstractValidator<QuoteCommand>
{
    /// <summary>Accepts a preview reference and one explicit or complete ready-row selection.</summary>
    public QuoteCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.ValidationId).NotEmpty();
        RuleFor(x => x.Request.PreviewId).NotEmpty();
        RuleFor(x => x.Request.Selection).Must(s => s is { Mode: "allReady", RowIds: null } or { Mode: "selected", RowIds.Length: > 0 });
    }
}
public sealed class OrderCommandValidator : AbstractValidator<OrderCommand>
{
    /// <summary>Requires a quote and replay key. The handler enforces expiration and row ownership.</summary>
    public OrderCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.QuoteId).NotEmpty();
    }
}
public sealed class ExportCommandValidator : AbstractValidator<ExportCommand>
{
    /// <summary>Requires the original order and a nonempty optional retry reference.</summary>
    public ExportCommandValidator()
    {
        RuleFor(x => x.Key).NotEmpty().MaximumLength(128);
        RuleFor(x => x.Request.OrderId).NotEmpty();
        RuleFor(x => x.Request.RetryOfJobId).NotEqual(Guid.Empty);
    }
}
public sealed class IssuedRowsQueryValidator : AbstractValidator<IssuedRowsQuery>
{
    /// <summary>Bounds the result page offset and maximum number of rows returned in one response.</summary>
    public IssuedRowsQueryValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.PageNumber).InclusiveBetween(1, 1000000);
        RuleFor(x => x.PageSize).InclusiveBetween(1, 100);
    }
}
