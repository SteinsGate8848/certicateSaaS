using FSH.Framework.Core.Context;
using FSH.Framework.Shared.Persistence;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Data;
using Mediator;
using Microsoft.EntityFrameworkCore;

namespace FSH.Modules.Certificates.Features.v1.Delivery;

public sealed class DeliveryQueries(CertificatesDbContext db, ICurrentUser actor, SandboxCheckout checkout, CreemTestPayments creem) :
    IQueryHandler<ReadOrderQuery, OrderDto>, IQueryHandler<IssuedRowsQuery, PagedResponse<IssuedRow>>
{
    /// <summary>Restores the server-side order and its current checkout address inside the requesting tenant and batch.</summary>
    public async ValueTask<OrderDto> Handle(ReadOrderQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        var order = await db.Orders.AsNoTracking().SingleOrDefaultAsync(o => o.BatchId == query.BatchId && o.Id == query.OrderId, cancellationToken)
            .ConfigureAwait(false) ?? throw new StudioException(404, "ORDER_NOT_FOUND");
        if (order.CreemProductId is not null && order.Status is "awaitingPayment" or "refundPending")
        {
            order = await creem.SynchronizeAsync(db, order, actor.GetTenant()!, cancellationToken).ConfigureAwait(false);
        }
        return checkout.Describe(order, actor.GetTenant()!);
    }

    /// <summary>Pages checkpointed results by logical row number; file bytes require a separate authorized Files request.</summary>
    public async ValueTask<PagedResponse<IssuedRow>> Handle(IssuedRowsQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (!await db.Orders.AnyAsync(o => o.BatchId == query.BatchId && o.Id == query.OrderId, cancellationToken).ConfigureAwait(false))
        {
            throw new StudioException(404, "ORDER_NOT_FOUND");
        }
        var rows = db.OrderLines.Where(l => l.OrderId == query.OrderId && l.BatchId == query.BatchId);
        int total = await rows.CountAsync(cancellationToken).ConfigureAwait(false);
        var items = await rows.OrderBy(l => l.Number).Skip((query.PageNumber - 1) * query.PageSize).Take(query.PageSize)
            .Select(l => new IssuedRow("r" + l.Number, l.PdfFileId != null ? "succeeded" : l.ErrorCode != null ? "failed" : "pending", l.PdfFileId, l.ErrorCode))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new() { PageNumber = query.PageNumber, PageSize = query.PageSize, TotalCount = total,
            TotalPages = (int)Math.Ceiling((double)total / query.PageSize), Items = items };
    }
}
