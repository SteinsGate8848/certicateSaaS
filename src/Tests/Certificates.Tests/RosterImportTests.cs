using System.Text;
using System.Text.Json;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Batches;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class RosterImportTests
{
    /// <summary>Verifies column identity, original data beyond the sample, and physical coordinates across common line endings.</summary>
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\r")]
    public async Task ParseAsync_Should_PreserveValuesAndCoordinates_WhenHeadersRepeatAndFieldsSpanLines(string newline)
    {
        string[] records = ["\uFEFFName,Name,Notes", "Ada,\"A, B\",\"one" + newline + "two\"", "", "C,D,\"A \"\"quote\"\"\"",
            "E,F,", "G,H,", "I,J,", "K,L,last"];
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(string.Join(newline, records)));
        var roster = await RosterCsv.ParseAsync(input, CancellationToken.None);

        roster.Columns.Select(c => c.Header).ShouldBe(["Name", "Name", "Notes"]);
        roster.Columns.Select(c => c.Id).ShouldBe(["c1", "c2", "c3"]);
        roster.SourceLines.ShouldBe([2, 3, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9]);
        roster.Samples.Length.ShouldBe(5);
        roster.Samples[0].Values["c2"].ShouldBe("A, B");
        roster.Samples[0].Values["c3"].ShouldBe("one" + newline + "two");
        roster.Samples[1].Values["c3"].ShouldBe("A \"quote\"");
        using var rows = JsonDocument.Parse(roster.RecordsJson);
        rows.RootElement[5][2].GetString().ShouldBe("last");
    }

    /// <summary>Prevents damaged or inconsistent records from being published as a partial import.</summary>
    [Theory]
    [InlineData("Name,Course\n\"unclosed,Math")]
    [InlineData("Name\nA\"b\"c")]
    [InlineData("Name,Course\nAda")]
    [InlineData("Name\nAda\0")]
    [InlineData("")]
    [InlineData("Name,Course\r\n")]
    public async Task ParseAsync_Should_RejectMalformedCsv_WhenInputIsDamaged(string csv)
    {
        using var input = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        var error = await Should.ThrowAsync<StudioException>(() => RosterCsv.ParseAsync(input, CancellationToken.None));
        error.Code.ShouldBe("CSV_UNREADABLE");
    }

    /// <summary>Checks that accepted replacements detach prior decisions and cannot cross the order or issuance boundary.</summary>
    [Fact]
    public void ApplyImport_Should_InvalidateDependenciesAndEnforceLocks_WhenReplacingRoster()
    {
        var batch = new CertificateBatch { OrderId = Guid.NewGuid(), ValidationId = Guid.NewGuid(), PreviewId = Guid.NewGuid(),
            LatestExportOrderId = Guid.NewGuid(), LatestExportJobId = Guid.NewGuid() };
        var import = new CertificateImport { ExpectedDataRevision = 0 };
        batch.ApplyImport(import);
        batch.DataRevision.ShouldBe(1);
        batch.ImportId.ShouldBe(import.Id);
        batch.ValidationId.ShouldBeNull();
        batch.PreviewId.ShouldBeNull();
        batch.OrderId.ShouldBeNull();
        batch.LatestExportJobId.ShouldBeNull();
        batch.LatestExportOrderId.ShouldBeNull();
        Should.Throw<StudioException>(() => batch.ApplyImport(import)).Code.ShouldBe("DATA_REVISION_CONFLICT");

        var replacement = new CertificateImport { ExpectedDataRevision = 1 };
        batch.LockedOrderId = Guid.NewGuid();
        Should.Throw<StudioException>(() => batch.ApplyImport(replacement)).Code.ShouldBe("BATCH_IMPORT_LOCKED");
        batch.LockedOrderId = null;
        batch.HasIssuedCertificates = true;
        Should.Throw<StudioException>(() => batch.ApplyImport(replacement)).Code.ShouldBe("BATCH_IMPORT_LOCKED");
        batch.ImportId.ShouldBe(import.Id);
        batch.DataRevision.ShouldBe(1);
    }
}
