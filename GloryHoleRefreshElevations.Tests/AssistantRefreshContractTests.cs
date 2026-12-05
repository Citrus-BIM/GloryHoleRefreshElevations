using System;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace GloryHoleRefreshElevations.Tests;

public sealed class AssistantRefreshContractTests
{
    [Fact]
    public void Manifest_declares_existing_only_and_three_refresh_commands()
    {
        var manifest = JObject.Parse(AssistantRefreshContract.BuildManifestJson("R2024"));
        Assert.Equal("GloryHoleRefreshElevations", (string?)manifest["pluginId"]);
        Assert.Equal("existing_only", (string?)manifest["libraryPolicy"]);
        Assert.True((bool?)manifest["capabilities"]?["headlessPipeline"]);
        Assert.True((bool?)manifest["capabilities"]?["transactionalPreview"]);

        var commands = Assert.IsType<JArray>(manifest["commands"]);
        Assert.Equal(3, commands.Count);
        Assert.Equal("inspect_openings_refresh", (string?)commands[0]["name"]);
        Assert.True((bool?)commands[0]["readOnly"]);
        Assert.Equal("preview_openings_refresh", (string?)commands[1]["name"]);
        Assert.True((bool?)commands[1]["readOnly"]);
        Assert.Equal("apply_openings_refresh", (string?)commands[2]["name"]);
        Assert.False((bool?)commands[2]["readOnly"]);
        Assert.True((bool?)commands[2]["requiresConfirmation"]);
    }

    [Fact]
    public void Parser_validates_scope_manual_rebind_and_strict_json()
    {
        var inspectDefault = AssistantRefreshRequest.Parse(AssistantRefreshContract.Inspect, "{}");
        Assert.Equal("all_project", inspectDefault.Scope);
        Assert.False(inspectDefault.SelectedOnly);

        var previewManual = AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview,
            """{"scope":"selected","elementUniqueIds":["u1"],"rebindToLevels":true,"rebindToSelectedLevel":true,"targetLevelUniqueId":"lvl-2","roundElevation":true,"elevationStepMm":5,"roundLocation":true,"locationStepMm":10}""");
        Assert.True(previewManual.SelectedOnly);
        Assert.True(previewManual.RebindToLevels);
        Assert.True(previewManual.RebindToSelectedLevel);
        Assert.Equal("lvl-2", previewManual.TargetLevelUniqueId);

        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"scope":"all_project","elementUniqueIds":["u1"]}"""));
        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"scope":"selected"}"""));
        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"rebindToLevels":true,"rebindToSelectedLevel":true,"targetLevelUniqueId":"lvl-2"}"""));
        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"scope":"selected","elementUniqueIds":["u1"],"rebindToLevels":false,"rebindToSelectedLevel":true,"targetLevelUniqueId":"lvl-2"}"""));
        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"targetLevelUniqueId":"lvl-2"}"""));
        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"unknown":1}"""));
        Assert.ThrowsAny<JsonException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Preview, """{"scope":"all_project","scope":"selected"}"""));
    }

    [Fact]
    public void Apply_requires_expected_fingerprint_and_hash_changes_on_inputs()
    {
        Assert.Throws<ArgumentException>(() => AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Apply, """{"scope":"all_project"}"""));

        var apply = AssistantRefreshRequest.Parse(
            AssistantRefreshContract.Apply,
            """{"scope":"all_project","expectedFingerprint":"fp-1"}""");
        Assert.Equal("fp-1", apply.ExpectedFingerprint);

        string h1 = AssistantRefreshContract.ComputePlanFingerprint("docA", new[] { "x", "y" });
        string h2 = AssistantRefreshContract.ComputePlanFingerprint("docA", new[] { "x", "y" });
        string h3 = AssistantRefreshContract.ComputePlanFingerprint("docA", new[] { "x", "z" });
        Assert.Equal(64, h1.Length);
        Assert.Equal(h1, h2);
        Assert.NotEqual(h1, h3);
    }
}
