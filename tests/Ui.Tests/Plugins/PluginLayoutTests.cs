using System.Linq;
using CircuitRF.Design.Plugins;
using Xunit;

namespace CircuitRF.Ui.Tests.Plugins;

/// <summary>brief-plg-2 gate 1 — the layout tree: every validation refusal, the unknown kind that is NOT a refusal,
/// the per-placement size hint, and the default panel for a manifest with no <c>ui</c>.</summary>
public class PluginLayoutTests
{
    private const string Params = """
        "params": [
          { "name": "f0", "kind": "quantity", "unit": "Hz", "default": "1 GHz", "chars": 12 },
          { "name": "n",  "kind": "int", "default": 3 },
          { "name": "out", "kind": "readout" }
        ]
        """;

    private static string Manifest(string? ui) => $$"""
        { "apiVersion": 1, "id": "t.layout", "name": "Layout Test", "version": "1",
          "run": { "python": { "entry": "x.py" } }, "kind": "panel",
          {{Params}}{{(ui is null ? "" : ", \"ui\": " + ui)}} }
        """;

    private static PluginManifest Bare() => PluginManifestReader.Read(Manifest(null)).Manifest!;

    /// <summary>The manifest reader refuses the panel, and the refusal names the place in the tree.</summary>
    private static string Refused(string layout, string where)
    {
        var (manifest, d) = PluginManifestReader.Read(Manifest($$"""{ "layout": {{layout}} }"""));
        Assert.Null(manifest);
        var error = Assert.Single(d, x => x.IsError);
        Assert.StartsWith(where, error.Field);
        return error.Message;
    }

    [Fact]
    public void AParamLeafNamingNoDeclaredParameterIsRefused()
        => Assert.Contains("'f1' is not a declared parameter", Refused("""{ "column": [ { "param": "f1" } ] }""", "ui.layout.column[0].param"));

    [Fact]
    public void AParameterPlacedTwiceIsRefused()
        => Assert.Contains("placed twice", Refused("""{ "column": [ { "param": "n" }, { "param": "n" } ] }""", "ui.layout.column[1].param"));

    [Fact]
    public void AReadoutNamingAParameterThatIsNotAReadoutIsRefused()
        => Assert.Contains("not a readout", Refused("""{ "column": [ { "readout": "n" } ] }""", "ui.layout.column[0].readout"));

    [Fact]
    public void TwoViewsWithOneNameAreRefused()
        => Assert.Contains("view 'r' is placed twice",
            Refused("""{ "tabs": [ { "title": "A", "view": "r", "kind": "plot" }, { "title": "B", "view": "r", "kind": "smith" } ] }""", "ui.layout.tabs[1]"));

    [Fact]
    public void ASplitWhoseSizesDifferFromItsChildrenIsRefused()
        => Assert.Contains("2 sizes for 3 children",
            Refused("""{ "split": "horizontal", "sizes": [1, 2], "children": [ { "note": "a" }, { "note": "b" }, { "note": "c" } ] }""", "ui.layout.sizes"));

    [Theory]
    [InlineData("0")]
    [InlineData("2.5")]
    [InlineData("\"wide\"")]
    public void ACharsOnAParamLeafThatIsNotAWholeNumberFromOneIsRefused(string chars)
        => Assert.Contains("whole number", Refused($$"""{ "column": [ { "param": "f0", "chars": {{chars}} } ] }""", "ui.layout.column[0].chars"));

    [Fact]
    public void AnUnknownKindIsAnEmptyFrameNotARefusalOfThePanel()
    {
        var (manifest, d) = PluginManifestReader.Read(Manifest("""{ "layout": { "column": [ { "param": "f0" }, { "dial": "f0" }, { "view": "v", "kind": "hologram" } ] } }"""));
        Assert.NotNull(manifest);
        Assert.All(d, x => Assert.False(x.IsError));
        var (layout, _) = PluginLayoutReader.Read(manifest!);
        Assert.Equal("dial", Assert.Single(layout!.Nodes.OfType<PluginUnknownNode>()).What);
        Assert.False(Assert.Single(layout.Views).IsKnownKind);
    }

    [Fact]
    public void AParamLeafsCharsOverridesTheDeclarationsForThatPlacementOnly()
    {
        var (manifest, _) = PluginManifestReader.Read(Manifest("""{ "layout": { "column": [ { "param": "f0", "chars": 4 }, { "param": "n" } ] } }"""));
        var leaves = PluginLayoutReader.Read(manifest!).Layout!.Nodes.OfType<PluginParamLeaf>().ToList();
        Assert.Equal(4, leaves[0].ClampedChars);
        Assert.Equal(12, manifest!.Params[0].Chars);          // the declaration keeps its own
    }

    [Fact]
    public void WithNoUiTheDefaultPanelIsBuilt()
    {
        var (layout, d) = PluginLayoutReader.Read(Bare());
        Assert.Empty(d);
        Assert.True(layout!.IsDefault);
        var split = Assert.IsType<PluginSplitNode>(layout.Root);
        var column = Assert.IsType<PluginStackNode>(split.Children[0]);
        Assert.Collection(column.Children,
            n => Assert.Equal("f0", Assert.IsType<PluginParamLeaf>(n).Param.Name),
            n => Assert.Equal("n", Assert.IsType<PluginParamLeaf>(n).Param.Name),
            n => Assert.Equal("out", Assert.IsType<PluginReadoutLeaf>(n).Param.Name),
            n => Assert.IsType<PluginMessagesLeaf>(n),
            n => Assert.True(Assert.IsType<PluginButtonLeaf>(n).IsCommit));
        Assert.True(Assert.IsType<PluginTabsNode>(split.Children[1]).FromFirstReply);
    }

    [Fact]
    public void TheCalculatorExampleReadsAsAPanel()
    {
        var entry = PluginTestKit.Example("calculator");
        Assert.True(entry.Manifest is not null, string.Join("; ", entry.Diagnostics));
        var (layout, d) = PluginLayoutReader.Read(entry.Manifest!);
        Assert.Empty(d);
        Assert.False(layout!.IsDefault);
        Assert.Equal((460.0, 600.0), layout.Size);
    }

    private const string Version4 = """
        { "glyphs": { "wave": "M2,12 L22,12 L22,13 L2,13 Z" },
          "toolbar": [ { "param": "n" }, { "button": "Plan", "icon": "wave", "window": "plan" } ],
          "windows": [ { "id": "plan", "title": "Plan", "size": [400, 300], "layout": { "note": "x" } } ],
          "layout": { "tabs": [ { "title": "A", "icon": "wave", "view": "a", "kind": "plot" }, { "title": "B", "icon": "plot", "view": "b", "kind": "plot" } ], "as": "toolbar" } }
        """;

    /// <summary>Version 4: tabs on the toolbar with the plugin's own glyphs, a parameter beside them, and a button that opens a window.</summary>
    [Fact]
    public void TabsParametersAndWindowsGoOnTheToolbar_FromVersion4()
    {
        var (manifest, d) = PluginManifestReader.Read(Manifest(Version4).Replace("\"apiVersion\": 1", "\"apiVersion\": 4"));
        Assert.True(manifest is not null, string.Join("; ", d.Select(x => $"{x.Field}: {x.Message}")));
        var layout = PluginLayoutReader.Read(manifest!).Layout!;
        var tabs = Assert.IsType<PluginTabsNode>(layout.Root);
        Assert.True(tabs.InToolbar);
        Assert.Equal(["wave", "plot"], tabs.Tabs.Select(x => x.Icon));
        Assert.Equal("n", Assert.Single(layout.ToolbarParams).Param.Name);
        Assert.Equal("plan", Assert.Single(layout.Windows).Id);

        Assert.Null(PluginManifestReader.Read(Manifest(Version4)).Manifest);      // version 1 has none of it
    }

    private const string Typed = """
        { "apiVersion": 6, "id": "t.types", "name": "Types", "version": "1", "run": { "python": { "entry": "x.py" } }, "kind": "panel",
          "document": { "extension": ".ttt", "name": "T" },
          "params": [
            { "name": "second", "kind": "int", "default": 2, "for": { "kindOf": ["two"] } },
            { "name": "kindOf", "label": "Kind", "kind": "choice", "options": ["one", "two"], "default": "one", "documentType": true },
            { "name": "both", "kind": "int", "default": 1 } ],
          "ui": { "layout": { "steps": [
            { "id": "a", "title": "A", "column": [ { "param": "kindOf" }, { "param": "both" }, { "note": "x", "for": { "kindOf": ["one"] } } ] },
            { "id": "b", "title": "B", "group": "Second", "children": [ { "param": "second" } ] } ] } } }
        """;

    /// <summary>Version 6: what belongs to another document type is not in the panel, not in the file, and refused by name headless.</summary>
    [Fact]
    public void WhatBelongsToAnotherDocumentType_IsAbsent_AndRefusedHeadless()
    {
        var (m, d) = PluginManifestReader.Read(Typed);
        Assert.True(m is not null, string.Join("; ", d.Select(x => $"{x.Field}: {x.Message}")));
        var steps = Assert.IsType<PluginStepsNode>(PluginLayoutReader.Read(m!).Layout!.Root).Steps;
        Assert.Equal((true, true), (steps[1].Content.Belongs("two"), steps[1].Content.Depends));      // a step with nothing left in it goes with what it held
        Assert.False(steps[1].Content.Belongs("one"));
        Assert.Equal([true, true, false], PluginPanelLayout.Walk(steps[0].Content).Skip(1).Select(n => n.Belongs("two")));

        var (values, errors) = PluginHeadless.Resolve(m!, new Dictionary<string, string> { ["second"] = "5" }, null);
        Assert.Null(values);
        Assert.Contains("second: is not part of a design whose Kind is one, only of two", Assert.Single(errors));
        (values, errors) = PluginHeadless.Resolve(m!, new Dictionary<string, string> { ["second"] = "5", ["kindOf"] = "two" }, null);
        Assert.Empty(errors);
        Assert.Equal(5L, (long)values!["second"]!);
        Assert.Contains("second", PluginDocument.Serialize(m!, new Dictionary<string, string> { ["kindOf"] = "two" }, null));
        Assert.DoesNotContain("second", PluginDocument.Serialize(m!, new Dictionary<string, string> { ["second"] = "5" }, null));

        Assert.Null(PluginManifestReader.Read(Typed.Replace("\"apiVersion\": 6", "\"apiVersion\": 5")).Manifest);
    }

    [Theory]
    [InlineData("amp.cpa", "amp")]
    [InlineData("amp.cpa.cpa", "amp")]
    [InlineData("amp.v2", "amp.v2")]
    public void ADocumentsStemHasNoneOfItsExtensions(string name, string stem) => Assert.Equal(stem, PluginDocument.Stem(name, ".cpa"));
}
