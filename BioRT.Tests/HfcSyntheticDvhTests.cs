using System.Text.Json.Nodes;
using BioRT.HfcSynthetic;
using Json.Schema;
using Xunit;

namespace BioRT.Tests;

public class HfcSyntheticDvhTests
{
    private static string Read(string filename) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "data", filename));

    private static JsonSchema Schema() =>
        JsonSchema.FromText(Read("hfc-dvh-context-v0.1.0.schema.json"));

    [Fact]
    public void ExportMatchesIndependentGoldenContextsAndPinnedHfcSchema()
    {
        var schema = Schema();
        var golden = JsonNode.Parse(Read("biort_dvh_context_v0_1.json"))!.AsObject();
        var actual = JsonNode.Parse(SyntheticDvhExport.Export())!.AsObject();
        Assert.Equal(9, actual.Count);
        Assert.Equal(golden.Count, actual.Count);
        foreach (var (id, context) in actual)
        {
            Assert.True(schema.Evaluate(context).IsValid, $"Schema rejected {id}");
            Assert.True(JsonNode.DeepEquals(golden[id], context), $"Golden mismatch for {id}");
        }
    }

    [Theory]
    [InlineData("class")]
    [InlineData("extra")]
    [InlineData("missing")]
    [InlineData("bin")]
    [InlineData("metric")]
    public void ContractRejectsUnsafeOrIncompletePayloads(string mutation)
    {
        var context = JsonNode.Parse(SyntheticDvhExport.Export())!["lung-v20"]!;
        switch (mutation)
        {
            case "class": context["dataClass"] = "patient"; break;
            case "extra": context["roi"]!["patientId"] = "forbidden"; break;
            case "missing": context["roi"]!.AsObject().Remove("sourceModelContour"); break;
            case "bin": context["measurement"]!["dvh"]!["doseBinWidthGy"] = 0; break;
            case "metric": context["measurement"]!["metric"]!["customLabel"] = "V(Rx dose)"; break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }
        Assert.False(Schema().Evaluate(context).IsValid);
    }
}
