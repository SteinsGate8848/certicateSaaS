using System.Net;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Delivery;
using FSH.Modules.Certificates.Features.v1.Edits;
using FSH.Modules.Certificates.Features.v1.Operations;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class CertificateOperationsTests
{
    /// <summary>Checks both provider usage formats and excludes raw payloads and upstream request IDs from the projection.</summary>
    [Fact]
    public void Read_Should_ExposeOnlyOperationalTelemetry()
    {
        var job = new CertificateEditJob();
        job.RecordGenerationCall("layout1", "text-model", "private-request", """{"prompt_tokens":8,"completion_tokens":3,"total_tokens":11}""");
        job.RecordGenerationCall("decoration", "image-model", null, """{"totalTokenCount":7,"prompt":"private prompt"}""");
        job.RecordGenerationFailure("decoration", "image-model", "IMAGE_FAILED");
        job.RecordCompletion(job.CreatedUtc.AddMilliseconds(123));

        var diagnostics = CertificateAiDiagnostics.Read("DeepSeek", "text-model", "v1", job.TokenUsage);

        diagnostics.ElapsedMs.ShouldBe(123L);
        diagnostics.Calls.ShouldContain(new OperationsAiCall("layout1", "DeepSeek", "text-model", 8, 3, 11, null));
        diagnostics.Calls.ShouldContain(new OperationsAiCall("decoration", "Gemini", "image-model", null, null, 7, "IMAGE_FAILED"));
        System.Text.Json.JsonSerializer.Serialize(diagnostics).ShouldNotContain("private");
    }

    /// <summary>Reads historical single-call jobs without inventing elapsed time or an unknown token count.</summary>
    [Fact]
    public void Read_Should_PreserveMissingLegacyMeasurements()
    {
        var diagnostics = CertificateAiDiagnostics.Read("Gemini", "model", "v1", """{"totalTokenCount":12,"promptTokenCount":-1}""");

        diagnostics.ElapsedMs.ShouldBeNull();
        diagnostics.Calls.ShouldHaveSingleItem().ShouldBe(new OperationsAiCall("text", "Gemini", "model", null, null, 12, null));
    }

    /// <summary>Checks stable provider error codes without depending on the live provider's quota or error bodies.</summary>
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "AI_NOT_CONFIGURED")]
    [InlineData(HttpStatusCode.Forbidden, "AI_NOT_CONFIGURED")]
    [InlineData(HttpStatusCode.PaymentRequired, "AI_PROVIDER_QUOTA_EXCEEDED")]
    [InlineData(HttpStatusCode.TooManyRequests, "AI_PROVIDER_RATE_LIMITED")]
    [InlineData(HttpStatusCode.ServiceUnavailable, "AI_PROVIDER_FAILED")]
    public void EnsureProviderSuccess_Should_ClassifyFailure(HttpStatusCode status, string expected)
    {
        using var response = new HttpResponseMessage(status);

        Should.Throw<StudioException>(() => CertificateTextEditor.EnsureProviderSuccess(response)).Code.ShouldBe(expected);
    }

    /// <summary>Only the last technical export failure can produce a new attempt. A settled order can rebuild a missing ZIP.</summary>
    [Fact]
    public void CanRetryExport_Should_RespectSourceOrderAndSettlement()
    {
        var now = DateTime.UtcNow;
        var job = new CertificateRosterOperation { Kind = "export", Status = "partiallySucceeded", ResultJson = """{"retryableFailed":1}""" };
        var order = new CertificateOrder { LatestJobId = job.Id, Status = "authorized", DeadlineUtc = now.AddHours(1) };

        DeliveryCommands.CanRetryExport(order, job, now).ShouldBeTrue();
        DeliveryCommands.CanRetryExport(order, job, order.DeadlineUtc).ShouldBeFalse();
        job.ResultJson = """{"retryableFailed":0}""";
        DeliveryCommands.CanRetryExport(order, job, now).ShouldBeFalse();
        order.SettledAmountMinor = 0;
        job.ErrorCode = "ZIP_FAILED";
        DeliveryCommands.CanRetryExport(order, job, now).ShouldBeTrue();
        order.LatestJobId = Guid.NewGuid();
        DeliveryCommands.CanRetryExport(order, job, now).ShouldBeFalse();
    }

    /// <summary>Rejects whitespace-only or oversized explanations before persisting an operator receipt.</summary>
    [Fact]
    public void RetryValidator_Should_RequireBoundedReason()
    {
        var validator = new RetryCertificateOperationValidator();
        var retry = new RetryCertificateOperation(Guid.NewGuid(), null, "Storage restored");

        validator.Validate(retry).IsValid.ShouldBeTrue();
        validator.Validate(retry with { Reason = "  " }).IsValid.ShouldBeFalse();
        validator.Validate(retry with { Reason = new string('x', 501) }).IsValid.ShouldBeFalse();
    }
}
