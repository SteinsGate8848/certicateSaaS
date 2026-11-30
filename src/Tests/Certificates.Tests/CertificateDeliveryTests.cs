using System.Text.Json;
using System.Text;
using System.Security.Cryptography;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Batches;
using FSH.Modules.Certificates.Features.v1.Delivery;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class CertificateDeliveryTests
{
    /// <summary>Checks the wire amounts returned by the test transaction endpoint before and after a refund.</summary>
    [Theory]
    [InlineData("null", 0)]
    [InlineData("100", 100)]
    [InlineData("200", 200)]
    [InlineData("\"200\"", null)]
    [InlineData("-1", null)]
    [InlineData("201", null)]
    public void ReadRefundedAmount_Should_ValidateProviderAmount(string wireAmount, int? expected)
    {
        // Arrange
        var order = new CertificateOrder { Currency = "USD", CreemTransactionId = "tran_test", QuotedAmountMinor = 200 };
        using var transaction = JsonDocument.Parse($$"""{"id":"tran_test","mode":"test","currency":"USD","refunded_amount":{{wireAmount}}}""");

        // Act and assert
        if (expected.HasValue)
        {
            CreemTestPayments.ReadRefundedAmount(transaction.RootElement, order).ShouldBe(expected.Value);
        }
        else
        {
            Should.Throw<StudioException>(() => CreemTestPayments.ReadRefundedAmount(transaction.RootElement, order));
        }
    }

    /// <summary>Ensures representatives are distinct, and explicit review previews cannot accidentally make a row billable.</summary>
    [Fact]
    public void Select_Should_RespectFrozenEligibilityAndRepresentativeNames()
    {
        var scene = JsonSerializer.Deserialize<JsonElement>("""{"fields":[]}""");
        var snapshot = new DeliverySnapshot(scene, [new(1, "ready", []), new(2, "review", []), new(3, "ready", []), new(4, "excluded", [])],
            [["Ada"], ["Review"], ["Renée García"], ["Excluded"]], new([new("recipientName", "c1")], [], "yyyy-MM-dd"));
        var id = Guid.NewGuid();
        snapshot.Samples(new(id, "representative", null)).Select(r => r.Number).ShouldBe([1, 3]);
        snapshot.Samples(new(id, "selected", ["r2"])).Single().Reason.ShouldBe("selected");
        Should.Throw<StudioException>(() => snapshot.Select(["r2"], false));
        Should.Throw<StudioException>(() => snapshot.Select(["r1", "r1"], false));
        Should.Throw<StudioException>(() => snapshot.Select(["r4"], true));
    }

    /// <summary>Accepts only the original HMAC and byte sequence, including whitespace, and rejects malformed signatures.</summary>
    [Fact]
    public void VerifySignature_Should_RejectAlteredPayloads()
    {
        byte[] body = Encoding.UTF8.GetBytes("""{"eventType":"checkout.completed"}""");
        const string secret = "unit-test-secret";
        string hex = Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body));
        CreemTestPayments.VerifySignature(body, hex, secret).ShouldBeTrue();
        CreemTestPayments.VerifySignature([.. body, 32], hex, secret).ShouldBeFalse();
        CreemTestPayments.VerifySignature(body, "malformed", secret).ShouldBeFalse();
    }

    /// <summary>Requires the exact amount, checkout and merchant order before a paid test transaction can authorize delivery.</summary>
    [Theory]
    [InlineData(300, "test", true)]
    [InlineData(200, "test", false)]
    [InlineData(300, "prod", false)]
    public void PaidTransaction_Should_MatchFrozenOrder(int amount, string mode, bool matches)
    {
        var order = new CertificateOrder { CreemCheckoutId = "ch_test", CreemProductId = "prod_test", Currency = "USD", QuotedAmountMinor = 300 };
        var response = JsonSerializer.SerializeToElement(new { id = "ch_test", mode, status = "completed", request_id = order.Id.ToString(),
            order = new { product = "prod_test", currency = "USD", amount, amount_paid = amount, status = "paid", transaction = "txn_test" } });
        if (matches)
        {
            CreemTestPayments.PaidTransaction(response, order).ShouldBe("txn_test");
        }
        else
        {
            Should.Throw<StudioException>(() => CreemTestPayments.PaidTransaction(response, order));
        }
    }

    /// <summary>Allows the real create envelope without request_id and rejects mismatched merchant or provider data.</summary>
    [Fact]
    public void MatchesReservation_Should_RequireTheQuotedOrderAndQuantity()
    {
        var order = new CertificateOrder { BatchId = Guid.NewGuid(), CreemProductId = "prod_test", QuotedAmountMinor = 200, UnitAmountMinor = 100 };
        var body = new Dictionary<string, object> { ["mode"] = "test", ["product"] = "prod_test", ["units"] = 2,
            ["metadata"] = new { tenantId = "acme", orderId = order.Id, batchId = order.BatchId } };
        CreemTestPayments.MatchesReservation(JsonSerializer.SerializeToElement(body), order, "acme").ShouldBeTrue();
        CreemTestPayments.MatchesReservation(JsonSerializer.SerializeToElement(body), order, "other").ShouldBeFalse();
        body["request_id"] = Guid.NewGuid();
        CreemTestPayments.MatchesReservation(JsonSerializer.SerializeToElement(body), order, "acme").ShouldBeFalse();
        body["request_id"] = order.Id;
        body["units"] = 1;
        CreemTestPayments.MatchesReservation(JsonSerializer.SerializeToElement(body), order, "acme").ShouldBeFalse();
    }

    /// <summary>Verifies that the same measured lines fit validation and PDF output at the chosen physical font size.</summary>
    [Fact]
    public void Layout_Should_ShrinkAndPreserveAccentedName()
    {
        var element = JsonSerializer.Deserialize<JsonElement>("""
            {"boxMm":[0,0,60,12],"style":{"overflow":"shrink","minSizePt":9,"fontId":"serif-v1","sizePt":32,"maxLines":1}}
            """);
        var box = CertificateTextBox.FromElement(element);
        const string recipient = "Renée García Fernández";
        box.Fits(recipient).ShouldBeTrue();
        var layout = box.Layout(recipient, 32);
        layout.Size.ShouldBeInRange(9, 31.9f);
        layout.Lines.ShouldBe([recipient]);
        box.Fits(new string('W', 140)).ShouldBeFalse();
    }
}
