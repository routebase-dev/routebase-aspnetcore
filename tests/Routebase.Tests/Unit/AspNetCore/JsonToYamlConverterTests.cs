using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Routebase.AspNetCore;
using Routebase.AspNetCore.Tool;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Routebase.Tests.Unit.AspNetCore;

/// <summary>
/// The YAML copy of a generated OpenAPI document is the same document, one to one.
/// The round trip reads the YAML back with YamlDotNet and resolves plain
/// scalars by the YAML 1.2 core schema, an independent definition from the quoting rules of the
/// converter. YAML 1.1 readers resolve more words, so those cases are checked on the text.
/// </summary>
[Trait("Category", "Unit")]
public class JsonToYamlConverterTests
{
    [Theory]
    [InlineData("microsoft-openapi-3.1.1.json")]
    [InlineData("swashbuckle-3.0.4.json")]
    [InlineData("nswag-3.0.0.json")]
    public void Convert_GeneratedDocument_RoundTripsToTheSameJson(string fixture)
    {
        var json = File.ReadAllText(Fixture(fixture));

        var yaml = JsonToYamlConverter.Convert(json);

        JsonNode.DeepEquals(ReadYaml(yaml), JsonNode.Parse(json)).Should().BeTrue();
    }

    [Fact]
    public void Convert_NswagDocument_KeepsVersionAndNullableThatTheOpenApiModelLost()
    {
        // Microsoft.OpenApi 3.x wrote 3.0.4 and dropped these two nullable flags.
        var yaml = JsonToYamlConverter.Convert(File.ReadAllText(Fixture("nswag-3.0.0.json")));

        yaml.Should().MatchRegex(@"(?m)^openapi: 3\.0\.0\r?$");
        Regex.Matches(yaml, @"nullable: true").Count
            .Should().Be(Regex.Matches(File.ReadAllText(Fixture("nswag-3.0.0.json")), "\"nullable\": true").Count);
    }

    [Fact]
    public void Convert_KeysAndValues_KeepTheirOrder()
    {
        var yaml = JsonToYamlConverter.Convert("""{"zeta":1,"alpha":{"list":[3,1,2],"beta":"x"}}""");

        yaml.Replace("\r\n", "\n").Should().Be("zeta: 1\nalpha:\n  list:\n  - 3\n  - 1\n  - 2\n  beta: x\n");
    }

    [Fact]
    public void Convert_KeyThatYaml11ReadsAsBoolean_IsQuoted()
    {
        // "y", "n", "on" and friends are booleans to YAML 1.1 readers, also as mapping keys.
        var yaml = JsonToYamlConverter.Convert("""{"y":1,"n":2,"on":3}""");

        yaml.Replace("\r\n", "\n").Should().Be("\"y\": 1\n\"n\": 2\n\"on\": 3\n");
    }

    [Theory]
    [InlineData("true")]
    [InlineData("False")]
    [InlineData("yes")]
    [InlineData("on")]
    [InlineData("OFF")]
    [InlineData("n")]
    [InlineData("null")]
    [InlineData("~")]
    [InlineData("<<")]
    [InlineData("=")]
    [InlineData("200")]
    [InlineData("-1")]
    [InlineData("1.0")]
    [InlineData("1e5")]
    [InlineData("0x1F")]
    [InlineData("0o17")]
    [InlineData("1_000")]
    [InlineData("1:30")]
    [InlineData(".inf")]
    [InlineData(".NaN")]
    [InlineData("2026-11-18")]
    [InlineData("2026-11-18T10:00:00Z")]
    [InlineData("")]
    [InlineData(" padded ")]
    public void Convert_StringThatAReaderCouldResolveOtherwise_IsQuoted(string value)
    {
        var json = new JsonObject { ["value"] = value, [value] = "key" }.ToJsonString();

        var yaml = JsonToYamlConverter.Convert(json);

        yaml.Should().Contain($"value: \"{value}\"");
        yaml.Should().Contain($"\"{value}\": key");
        ReadYaml(yaml)!["value"]!.GetValue<string>().Should().Be(value);
    }

    [Theory]
    [InlineData("3.1.1")]
    [InlineData("application/json")]
    [InlineData("#/components/schemas/Order")]
    [InlineData("- leading dash")]
    [InlineData("key: value")]
    [InlineData("Ünïcödé ✓")]
    [InlineData("{id}")]
    public void Convert_OrdinaryOrSpecialString_StaysTheSameString(string value)
    {
        var yaml = JsonToYamlConverter.Convert(new JsonObject { ["value"] = value }.ToJsonString());

        ReadYaml(yaml)!["value"]!.GetValue<string>().Should().Be(value);
    }

    [Fact]
    public void Convert_NumbersBooleansAndNull_StayPlainAndTyped()
    {
        const string json = """{"int":42,"neg":-7,"dec":1.5,"exp":1E+20,"yes_flag":true,"no_flag":false,"nothing":null,"empty":{},"list":[]}""";

        var yaml = JsonToYamlConverter.Convert(json);

        yaml.Should().Contain("int: 42").And.Contain("yes_flag: true").And.Contain("nothing: null");
        JsonNode.DeepEquals(ReadYaml(yaml), JsonNode.Parse(json)).Should().BeTrue();
    }

    [Fact]
    public void Convert_MultiLineDescription_RoundTrips()
    {
        var json = new JsonObject { ["description"] = "First line.\n\n- a list item\n  indented: text\nLast line." }.ToJsonString();

        var yaml = JsonToYamlConverter.Convert(json);

        JsonNode.DeepEquals(ReadYaml(yaml), JsonNode.Parse(json)).Should().BeTrue();
    }

    [Fact]
    public void Convert_MultiLineDescriptionWithCrLf_RoundTripsWithTheCarriageReturns()
    {
        // A literal block cannot carry \r, every YAML reader returns \n (the YAML is the
        // JSON one to one). Measured with a WithDescription in a CRLF file on Windows.
        var json = new JsonObject { ["description"] = "Line one\r\nLine two" }.ToJsonString();

        var yaml = JsonToYamlConverter.Convert(json);

        JsonNode.DeepEquals(ReadYaml(yaml), JsonNode.Parse(json)).Should().BeTrue();
    }

    [Fact]
    public void Convert_MultiLineDescriptionWithLf_StaysALiteralBlock()
    {
        var yaml = JsonToYamlConverter.Convert(new JsonObject { ["description"] = "Line one\nLine two" }.ToJsonString());

        yaml.Should().Contain("description: |");
    }

    [Fact]
    public void Convert_AnyDocument_WritesLfLineEndingsOnEverySystem()
    {
        // On Windows the YAML had CRLF while Microsoft's JSON next to it has LF.
        var yaml = JsonToYamlConverter.Convert(new JsonObject { ["a"] = "x", ["b"] = new JsonObject { ["c"] = "Line one\nLine two" } }.ToJsonString());

        yaml.Should().Contain("\n").And.NotContain("\r");
    }

    [Fact]
    public void Convert_InvalidJson_Throws()
    {
        var act = () => JsonToYamlConverter.Convert("{ not json");

        act.Should().Throw<System.Text.Json.JsonException>();
    }

    [Theory]
    [InlineData("GetDocument.Insider", true)]
    [InlineData("MyApi", false)]
    [InlineData("getdocument.insider", false)]
    [InlineData(null, false)]
    public void IsGenerationEntryAssembly_MatchesOnlyTheGenerationRun(string? name, bool expected)
    {
        RoutebaseOpenApi.IsGenerationEntryAssembly(name).Should().Be(expected);
    }

    [Fact]
    public void IsGeneratingDocument_InATestRun_IsFalse()
    {
        RoutebaseOpenApi.IsGeneratingDocument.Should().BeFalse();
    }

    private static string Fixture(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "Routebase.Tests", "TestData", "AspNetCore")))
            dir = dir.Parent;
        return Path.Combine(dir!.FullName, "Routebase.Tests", "TestData", "AspNetCore", name);
    }

    internal static JsonNode? ReadYaml(string yaml)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(yaml));
        return ToJson(stream.Documents[0].RootNode);
    }

    private static JsonNode? ToJson(YamlNode node) => node switch
    {
        YamlMappingNode map => new JsonObject(map.Children.Select(kv =>
            KeyValuePair.Create(((YamlScalarNode)kv.Key).Value!, ToJson(kv.Value)))),
        YamlSequenceNode seq => new JsonArray(seq.Children.Select(ToJson).ToArray()),
        YamlScalarNode scalar => ResolveCoreSchema(scalar),
        _ => throw new InvalidOperationException(node.GetType().Name),
    };

    // YAML 1.2.2, 10.3.2 core schema tag resolution for plain scalars; quoted scalars are strings.
    private static JsonNode? ResolveCoreSchema(YamlScalarNode scalar)
    {
        var value = scalar.Value ?? string.Empty;
        if (scalar.Style != ScalarStyle.Plain)
            return JsonValue.Create(value);
        if (Regex.IsMatch(value, "^(?:null|Null|NULL|~|)$"))
            return null;
        if (Regex.IsMatch(value, "^(?:true|True|TRUE|false|False|FALSE)$"))
            return JsonValue.Create(bool.Parse(value));
        if (Regex.IsMatch(value, "^[-+]?[0-9]+$"))
            return JsonValue.Create(long.Parse(value, CultureInfo.InvariantCulture));
        if (Regex.IsMatch(value, @"^[-+]?(?:\.[0-9]+|[0-9]+(?:\.[0-9]*)?)(?:[eE][-+]?[0-9]+)?$"))
            return JsonNode.Parse(value.TrimStart('+').StartsWith('.') ? "0" + value : value.EndsWith('.') ? value + "0" : value);
        return JsonValue.Create(value);
    }
}
