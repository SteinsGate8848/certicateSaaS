using System.Text.Json;
using System.Text.Json.Nodes;
using FSH.Modules.Certificates.Contracts;
using FSH.Modules.Certificates.Domain;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Drafts;
using FSH.Modules.Certificates.Features.v1.Edits;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class TemplateGenerationTests
{
    private const string Layout = """
        {"title":"Workshop completion","paperColor":"#FFFFFF","inkColor":"#172C45","fontId":"serif-v1","titleTop":0.2,"nameTop":0.5,"decoration":"Navy border"}
        """;

    [Fact]
    public void Generate_Should_PreserveLockedSignatureAndEditableRecipient_WhenAddingBackground()
    {
        var seed = JsonSerializer.SerializeToNode(new CertificateDraft().ToDto().Scene)!;
        var signature = new JsonObject
        {
            ["id"] = "signature", ["kind"] = "image", ["role"] = "signature", ["fit"] = "contain",
            ["locked"] = true, ["fileAssetId"] = Guid.NewGuid(), ["boxMm"] = new JsonArray(100, 100, 35, 15)
        };
        seed["elements"]!.AsArray().Add(signature.DeepClone());
        JsonElement original = JsonSerializer.SerializeToElement(seed);
        var scene = LayoutProposal.Compose(original, JsonSerializer.Deserialize<JsonElement>(Layout));

        LayoutProposal.CanPlaceBackground(scene).ShouldBeTrue();
        LayoutProposal.PlaceBackground(scene, Guid.NewGuid());
        var candidate = JsonSerializer.SerializeToElement(scene);
        SceneRules.Validate(candidate);
        SceneRules.ValidateTransition(original, candidate, allowNewBackground: true);
        JsonNode.DeepEquals(scene["elements"]![1], signature).ShouldBeTrue();
        scene["fields"]![0]!["key"]!.GetValue<string>().ShouldBe("recipientName");
        Should.Throw<StudioException>(() => SceneRules.ValidateTransition(original, candidate));
        LayoutProposal.CanPlaceBackground(scene).ShouldBeFalse();
    }

    [Fact]
    public void Copy_Should_StartAtRevisionOne_AndKeepPublishedSceneImmutable()
    {
        var scene = new CertificateDraft().Scene;
        var version = new CertificateTemplateVersion { Scene = scene };
        var copy = CertificateDraft.FromVersion(version);
        var draft = copy.ToDto();
        draft.FromTemplateVersionId.ShouldBe(version.Id);
        draft.Revision.ShouldBe(1);
        var edited = JsonNode.Parse(scene)!;
        edited["page"]!["backgroundColor"] = "#FAFAFA";
        copy.Save(JsonSerializer.SerializeToElement(edited));
        copy.Revision.ShouldBe(2);
        version.Scene.ShouldBe(scene);
    }

    [Fact]
    public void Generate_Should_RejectUnsupportedGeometry_BeforePurchasingAnImage()
    {
        var plan = JsonNode.Parse(Layout)!;
        plan["titleTop"] = 0.9m;
        var error = Should.Throw<StudioException>(() => LayoutProposal.Compose(new CertificateDraft().ToDto().Scene, JsonSerializer.SerializeToElement(plan)));
        error.Code.ShouldBe("AI_OUTPUT_INVALID");
    }

    [Fact]
    public void Generate_Should_NormalizeModelColors_AndRejectOutOfRangeChannels()
    {
        var plan = JsonNode.Parse(Layout)!;
        plan["paperColor"] = new JsonArray(255, 250, 240);
        plan["inkColor"] = new JsonArray(0, 26, 128);
        var saved = new CertificateDraft().ToDto().Scene;

        var scene = LayoutProposal.Compose(saved, JsonSerializer.SerializeToElement(plan));
        scene["page"]!["backgroundColor"]!.GetValue<string>().ShouldBe("#FFFAF0");
        scene["elements"]![0]!["style"]!["color"]!.GetValue<string>().ShouldBe("#001A80");

        plan["paperColor"] = new JsonArray(256, 250, 240);
        var error = Should.Throw<StudioException>(() => LayoutProposal.Compose(saved, JsonSerializer.SerializeToElement(plan)));
        error.Field.ShouldBe("paperColor");
    }

    [Fact]
    public void Retry_Should_OnlySelectImageGeneration_ForAnExplicitBackgroundRequest()
    {
        var edit = new ReviseRequest(1, "revise", "Change only the title to gold.", ["title"], []);
        LayoutProposal.IsBackgroundOnly(edit).ShouldBeFalse();
        LayoutProposal.IsBackgroundOnly(edit with { BackgroundOnly = true }).ShouldBeTrue();
        LayoutProposal.IsBackgroundOnly(edit with { Mode = "generate", BackgroundOnly = true }).ShouldBeFalse();
    }
}
