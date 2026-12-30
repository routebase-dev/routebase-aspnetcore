using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Routebase.AspNetCore.Tool;

/// <summary>
/// Writes a JSON document as YAML, one to one. No OpenAPI object model in
/// between: reading through Microsoft.OpenApi rewrote the patch version
/// (3.1.1 to 3.1.2) and dropped <c>nullable: true</c> on schemas without a type.
/// Order, values and types stay exactly as in the JSON.
/// </summary>
internal static partial class JsonToYamlConverter
{
    public static string Convert(string json)
    {
        using var document = JsonDocument.Parse(json);
        using var writer = new StringWriter();
        // LF on every system, like the JSON Microsoft's generator writes; on Windows the YAML
        // had CRLF next to a JSON with LF.
        var emitter = new Emitter(writer, new EmitterSettings().WithBestWidth(int.MaxValue).WithNewLine("\n"));

        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart(null, null, true));
        Write(emitter, document.RootElement);
        emitter.Emit(new DocumentEnd(true));
        emitter.Emit(new StreamEnd());

        return writer.ToString();
    }

    private static void Write(IEmitter emitter, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                emitter.Emit(new MappingStart(null, null, true, MappingStyle.Block));
                foreach (var property in element.EnumerateObject())
                {
                    WriteString(emitter, property.Name);
                    Write(emitter, property.Value);
                }
                emitter.Emit(new MappingEnd());
                break;
            case JsonValueKind.Array:
                emitter.Emit(new SequenceStart(null, null, true, SequenceStyle.Block));
                foreach (var item in element.EnumerateArray())
                    Write(emitter, item);
                emitter.Emit(new SequenceEnd());
                break;
            case JsonValueKind.String:
                WriteString(emitter, element.GetString()!);
                break;
            case JsonValueKind.Number:
                WritePlain(emitter, element.GetRawText());
                break;
            case JsonValueKind.True:
                WritePlain(emitter, "true");
                break;
            case JsonValueKind.False:
                WritePlain(emitter, "false");
                break;
            default:
                WritePlain(emitter, "null");
                break;
        }
    }

    private static void WritePlain(IEmitter emitter, string value) =>
        emitter.Emit(new Scalar(null, null, value, ScalarStyle.Plain, true, false));

    /// <summary>
    /// A string stays a string for every YAML reader: anything a resolver could read as a bool,
    /// null, number or timestamp (YAML 1.1 and 1.2, "200" status keys, "3.1.1" stays plain since no
    /// schema reads it as a number) is double-quoted. Multi-line text goes as a literal block when the
    /// emitter allows it; otherwise it picks a quoted style itself. Text with a carriage
    /// return is double-quoted, because a literal block cannot carry <c>\r</c> and every reader
    /// returns <c>\n</c> (the YAML is the JSON one to one).
    /// </summary>
    private static void WriteString(IEmitter emitter, string value)
    {
        var style = NeedsQuotes(value) || value.Contains('\r')
            ? ScalarStyle.DoubleQuoted
            : value.Contains('\n') ? ScalarStyle.Literal : ScalarStyle.Any;
        emitter.Emit(new Scalar(null, null, value, style, true, true));
    }

    internal static bool NeedsQuotes(string value) =>
        value.Length == 0
        || value != value.Trim()
        || ReservedWord().IsMatch(value)
        || NumberLike().IsMatch(value)
        || TimestampLike().IsMatch(value);

    // YAML 1.1 booleans and nulls (the widest set any common reader resolves), and its merge and value keys:
    // PyYAML fails on a plain << or =.
    [GeneratedRegex("^(?:y|Y|yes|Yes|YES|n|N|no|No|NO|true|True|TRUE|false|False|FALSE|on|On|ON|off|Off|OFF|~|null|Null|NULL|<<|=)$")]
    private static partial Regex ReservedWord();

    // Integers (decimal, 0x, 0o, 0b, YAML 1.1 octal, underscores, sexagesimal) and floats incl. .inf/.nan.
    [GeneratedRegex(@"^(?:[-+]?(?:[0-9][0-9_]*(?::[0-5]?[0-9])*|0x[0-9a-fA-F_]+|0o[0-7_]+|0b[01_]+)|[-+]?(?:[0-9][0-9_]*)?\.[0-9_]*(?:[eE][-+]?[0-9]+)?|[-+]?[0-9][0-9_]*(?:\.[0-9_]*)?[eE][-+]?[0-9]+|[-+]?\.(?:inf|Inf|INF)|\.(?:nan|NaN|NAN))$")]
    private static partial Regex NumberLike();

    // YAML 1.1 timestamps ("2026-11-18", "2026-11-18T10:00:00Z").
    [GeneratedRegex(@"^[0-9]{4}-[0-9]{1,2}-[0-9]{1,2}(?:(?:[Tt]|[ \t]+)[0-9]{1,2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]*)?(?:[ \t]*(?:Z|[-+][0-9]{1,2}(?::[0-9]{2})?))?)?$")]
    private static partial Regex TimestampLike();
}
