using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Automator.Integrations.GatherBuddy;
using Xunit;

namespace Automator.Tests;

public class GatherBuddyFilesTests
{
    private const string Array = """
        [
          {
            "Name": "Second", "Description": "", "FolderPath": "", "Order": 2,
            "ItemIds": [5111], "Quantities": null, "EnabledItems": null
          },
          {
            "Name": "First", "Description": "Ore and logs", "FolderPath": "Basics", "Order": 1,
            "ItemIds": [5106, 5380, 5271],
            "Quantities": { "5106": 30, "5380": 12 },
            "EnabledItems": { "5106": true, "5380": false }
          },
          { "Name": "", "Order": 0, "ItemIds": [5106] },
          { "Name": "Empty", "ItemIds": null }
        ]
        """;

    private static T Parse<T>(string json, Func<JsonElement, T> parse)
    {
        using var doc = JsonDocument.Parse(json);
        return parse(doc.RootElement);
    }

    private static IReadOnlyList<GatherList> Lists(string json) => Parse(json, GatherBuddyFiles.ParseLists);

    private static bool? Materia(string json) => Parse(json, GatherBuddyFiles.ParseExtractsMateria);

    [Theory]
    [InlineData(Array)]
    [InlineData("{ \"Version\": 1, \"Data\": " + Array + " }")]
    [InlineData("{ \"Version\": 7, \"Data\": " + Array + " }")]
    public void BothLayoutsReadTheSame(string json)
    {
        var lists = Lists(json);

        Assert.Equal(["First", "Second", "Empty"], lists.Select(l => l.Name));
        var first = lists[0];
        Assert.Equal("Ore and logs", first.Description);
        Assert.Equal("Basics", first.Folder);
        Assert.Equal(1, first.Order);
        // 5380 is switched off; 5271 has no quantity, so 1.
        Assert.Equal([new GatherTarget(5106, 30), new GatherTarget(5271, 1)], first.Targets);
        Assert.Equal([new GatherTarget(5111, 1)], lists[1].Targets);
        Assert.Empty(lists[2].Targets);
        Assert.Equal(int.MaxValue, lists[2].Order);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("{ \"Version\": 1, \"Data\": [] }")]
    public void NoListsIsNotAnError(string json) => Assert.Empty(Lists(json));

    [Theory]
    [InlineData("\"lists\"")]
    [InlineData("{ \"Lists\": [] }")]
    [InlineData("{ \"Data\": {} }")]
    [InlineData("[ { \"Title\": \"Renamed field\" } ]")]
    [InlineData("{ \"Version\": 1, \"Data\": [ 5106 ] }")]
    public void UnknownShapesThrow(string json) => Assert.Throws<FormatException>(() => Lists(json));

    [Fact]
    public void TheErrorSaysTheVersionFound()
    {
        var error = Assert.Throws<FormatException>(() => Lists("{ \"Version\": 2, \"Items\": [] }"));
        Assert.Contains("Version 2", error.Message);
    }

    [Theory]
    [InlineData("""{ "Format": 1, "Nodes": { "autogather": { "Version": 1, "Values": { "DoMaterialize": true } } } }""", true)]
    [InlineData("""{ "Format": 1, "Nodes": { "autogather": { "Version": 1, "Values": { "DoMaterialize": false } } } }""", false)]
    [InlineData("""{ "Format": 1, "Nodes": { "autogather": { "Version": 1, "Values": {} } } }""", false)]
    [InlineData("""{ "Format": 1, "Nodes": {} }""", false)]
    [InlineData("""{ "AutoGatherConfig": { "DoMaterialize": true } }""", true)]
    [InlineData("""{ "AutoGatherConfig": {} }""", false)]
    public void ReadsMateriaExtraction(string json, bool expected) => Assert.Equal(expected, Materia(json));

    [Theory]
    [InlineData("""{ "Format": 2, "Settings": {} }""")]
    [InlineData("""{ "Nodes": [] }""")]
    [InlineData("[]")]
    public void MateriaExtractionInAnUnknownLayoutIsNull(string json) => Assert.Null(Materia(json));
}
