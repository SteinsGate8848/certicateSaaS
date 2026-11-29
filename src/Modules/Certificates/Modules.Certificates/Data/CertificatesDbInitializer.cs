using FSH.Framework.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FSH.Modules.Certificates.Data;

public sealed class CertificatesDbInitializer(
    CertificatesDbContext dbContext,
    ILogger<CertificatesDbInitializer> logger) : IDbInitializer
{
    /// <summary>Applies outstanding certificate migrations to the database selected for this context.</summary>
    /// <param name="cancellationToken">Cancellation token supplied by the caller.</param>
    /// <returns>Completes when the schema is current.</returns>
    public async Task MigrateAsync(CancellationToken cancellationToken)
    {
        if ((await dbContext.Database.GetPendingMigrationsAsync(cancellationToken).ConfigureAwait(false)).Any())
        {
            await dbContext.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            logger.LogInformation("[Certificates] applied migrations");
        }
    }

    /// <summary>Leaves certificate drafts to be created by their tenant's designers.</summary>
    /// <param name="cancellationToken">The migrator's token. This module has no seed operations to cancel.</param>
    /// <returns>An already completed task.</returns>
    public Task SeedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
