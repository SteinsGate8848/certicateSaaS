using System.Text.Json;
using System.Text.Json.Nodes;
using FSH.Modules.Certificates.Features.v1;
using FSH.Modules.Certificates.Features.v1.Drafts;
using FSH.Modules.Certificates.Features.v1.Edits;
using Shouldly;
using Xunit;

namespace Certificates.Tests;

public sealed class EditProposalTests
{
    private const string Draft = """
        {
          "schemaVersion": 1,
          "page": {"widthMm":297,"heightMm":210,"backgroundColor":"#FFFFFF"},
          "fields": [],
          "elements": [
            {"id":"title","kind":"text","locked":false,"text":"Workshop","boxMm":[10,10,80,12],
             "style":{"fontId":"serif-v1","color":"#172C45","sizePt":30,"minSizePt":18,"align":"center","maxLines":1,"overflow":"shrink"}},
            {"id":"signature","kind":"image","locked":true,"role":"signature","fit":"contain",
             "fileAssetId":"e02bf23c-68a3-447d-9e70-04ce8a928a2c","boxMm":[175,160,57,18]}
          ]
        }
        """;

    [Fact]
    public void Merge_Should_OnlyChangeSelectedColor_AndPreserveOriginal()
    {
        var scene = JsonSerializer.Deserialize<JsonElement>(Draft);
        var proposal = Change("title", "style.color", "#B8860B");
        Guid candidate = Guid.NewGuid();

        var result = EditProposal.Merge(scene, 3, candidate, ["title"], proposal);

        JsonNode expected = JsonNode.Parse(Draft)!;
        expected["elements"]![0]!["style"]!["color"] = "#B8860B";
        JsonElement.DeepEquals(result.GetProperty("scene"), JsonSerializer.SerializeToElement(expected)).ShouldBeTrue();
        result.GetProperty("baseRevision").GetInt32().ShouldBe(3);
        result.GetProperty("candidateId").GetGuid().ShouldBe(candidate);
        result.GetProperty("changedElementIds").GetArrayLength().ShouldBe(1);
        result.GetProperty("changedElementIds")[0].GetString().ShouldBe("title");
        scene.GetProperty("elements")[0].GetProperty("style").GetProperty("color").GetString().ShouldBe("#172C45");
    }

    [Theory]
    [InlineData("signature", "text", "changed")]
    [InlineData("title", "locked", "false")]
    [InlineData("title", "fieldKey", "renamed")]
    [InlineData("title", "style.color", "gold")]
    [InlineData("title", "style.color", "#172C45")]
    public void Merge_Should_RejectChangesOutsideSelectionOrSchema(string id, string property, string value)
    {
        var scene = JsonSerializer.Deserialize<JsonElement>(Draft);
        var proposal = Change(id, property, value);

        Should.Throw<StudioException>(() => EditProposal.Merge(scene, 3, Guid.NewGuid(), ["title"], proposal));
    }

    [Fact]
    public void ValidateTransition_Should_RequireSeparateSave_WhenUnlocking()
    {
        var scene = JsonSerializer.Deserialize<JsonElement>(Draft);
        JsonNode edited = JsonNode.Parse(Draft)!;
        var signature = edited["elements"]![1]!;
        signature["locked"] = false;
        var unlocked = JsonSerializer.SerializeToElement(edited);
        signature["boxMm"]![0] = 180;
        var moved = JsonSerializer.SerializeToElement(edited);

        Should.Throw<StudioException>(() => SceneRules.ValidateTransition(scene, moved));
        SceneRules.ValidateTransition(scene, unlocked);
        SceneRules.ValidateTransition(unlocked, moved);
    }

    private static JsonElement Change(string elementId, string property, string value)
    {
        return JsonSerializer.SerializeToElement(new { outcome = "proposal", changes = new[] { new { elementId, property, value } } });
    }
}
