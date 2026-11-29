using System.Text.Json;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Batches;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class RosterReviewTests
{
    private static readonly CsvColumn[] Columns = [new("c1", "Name", "A"), new("c2", "Date", "B"), new("c3", "Present", "C")];
    private static readonly RosterRules Rules = new([new("recipientName", "c1"), new("issuedOn", "c2")],
        [new("c3", "equals", "yes")], "dd/MM/yyyy");

    /// <summary>Checks two independent issues on one record, exclusive counts, physical coordinates and value-bound warning confirmations.</summary>
    [Fact]
    public void Evaluate_Should_LocateEachIssueAndScopeWarningsToTheSameEvidence()
    {
        using var scene = JsonDocument.Parse("""
            {"fields":[{"key":"recipientName","label":"Name","required":true,"type":"text"},
            {"key":"issuedOn","label":"Date","required":true,"type":"date","displayFormat":"MMMM d, yyyy"}],"elements":[]}
            """);
        string[][] records = [["", "32/01/2026", "yes"], ["Renée", "10/11/2026", "yes"], ["Renée", "10/11/2026", "yes"], ["", "", "no"]];
        int[] lines = [2, 3, 4, 4, 5, 5, 6, 6];
        var (rows, issues) = RosterReview.Evaluate(Guid.NewGuid(), records, lines, Columns, scene.RootElement, Rules, [], CancellationToken.None);

        rows.Select(r => r.Status).ShouldBe(["blocked", "review", "review", "excluded"]);
        issues.Select(i => i.IssueId).Distinct().Count().ShouldBe(4);
        issues.Where(i => i.RecordNumber == 1).Select(i => i.Code).ShouldBe(["REQUIRED_VALUE_MISSING", "INVALID_DATE"]);
        issues[1].SourceLineStart.ShouldBe(2);
        issues[1].SourceLineEnd.ShouldBe(3);
        issues[1].RawValue.ShouldBe("32/01/2026");
        string fingerprint = issues[2].IssueId.Split('.')[1];
        var rechecked = RosterReview.Evaluate(Guid.NewGuid(), records, lines, Columns, scene.RootElement, Rules, [fingerprint], CancellationToken.None);
        rechecked.Rows.Select(r => r.Status).ShouldBe(["blocked", "ready", "review", "excluded"]);

        records[0][0] = "Renée";
        var peersChanged = RosterReview.Evaluate(Guid.NewGuid(), records, lines, Columns, scene.RootElement, Rules, [fingerprint], CancellationToken.None);
        peersChanged.Rows[1].Status.ShouldBe("review");
    }

    /// <summary>Checks a real accented name against both packaged font families and verifies failure when even the minimum size does not fit.</summary>
    [Theory]
    [InlineData("serif-v1")]
    [InlineData("sans-v1")]
    public void Fits_Should_MeasurePackagedFontAtMinimumSize(string fontId)
    {
        using var scene = JsonDocument.Parse($$$"""
            {"elements":[{"kind":"field","fieldKey":"name","boxMm":[0,0,80,12],"style":{"fontId":"{{{fontId}}}","maxLines":1,"sizePt":24,"minSizePt":12,"overflow":"shrink"}}]}
            """);
        var box = CertificateTextBox.FromScene(scene.RootElement)["name"].Single();
        box.Fits("Zoë García").ShouldBeTrue();
        box.Fits(new string('W', 90)).ShouldBeFalse();
        box.Fits("Zoë\nGarcía").ShouldBeFalse();
    }

    /// <summary>Requires canonical source coordinates; aliases cannot bypass duplicate-cell and revision checks.</summary>
    [Theory]
    [InlineData("r01")]
    [InlineData("c1")]
    [InlineData("r0")]
    [InlineData("r3")]
    public void Index_Should_RejectInvalidWireReferences(string id)
    {
        Should.Throw<StudioException>(() => RosterReview.Index(id, 'r', 2)).Code.ShouldBe("INVALID_ROSTER_REFERENCE");
    }

    /// <summary>Checks that new working data retires unpaid preparation but retains purchased and delivered snapshots.</summary>
    [Fact]
    public void ReviseRoster_Should_PreserveLockedOrdersAndPriorDeliveries()
    {
        var batch = new CertificateBatch { ValidationId = Guid.NewGuid(), PreviewId = Guid.NewGuid(), OrderId = Guid.NewGuid(),
            LatestExportJobId = Guid.NewGuid(), LatestExportOrderId = Guid.NewGuid(), HasIssuedCertificates = true };
        Guid? exported = batch.LatestExportJobId;
        batch.ReviseRoster();
        batch.ValidationId.ShouldBeNull();
        batch.PreviewId.ShouldBeNull();
        batch.OrderId.ShouldBeNull();
        batch.LatestExportJobId.ShouldBe(exported);
        batch.LockedOrderId = Guid.NewGuid();
        batch.OrderId = batch.LockedOrderId;
        batch.ReviseRoster();
        batch.OrderId.ShouldBe(batch.LockedOrderId);
        batch.DataRevision.ShouldBe(2);
    }
}
