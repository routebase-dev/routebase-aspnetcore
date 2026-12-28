using System.Text.Json;
using Routebase.AspNetCore.Tool;
using Routebase.AspNetCore.Tool.Push;

// rb-openapi <document.json>
// Writes <document>.yaml next to the JSON. Called by the Routebase.AspNetCore build targets once per
// generated document. Problems are reported as MSBuild warnings ("file(1,1): warning RB....: text") and
// the exit code stays 0: a missing YAML copy must never fail the customer's build.
// rb-openapi push --file-list … --spec … (see PushCommand) pushes a linked document.

if (args.Length > 0 && args[0] == "push")
    return await PushCommand.RunAsync(args[1..], Environment.GetEnvironmentVariable, Console.Out);

// rb-openapi links --file-list … --linked … --ignored … warns for documents no link pushes.
if (args.Length > 0 && args[0] == "links")
    return LinkCoverage.Run(args[1..], Console.Out);

// rb-openapi <document.json> [--yaml true|false] [--response-hint true|false]. Both default to
// true, so the plain one-argument call still writes the YAML.
// A flag takes the next argument as its value, so only the remaining arguments are documents.
var documentArgs = args.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || !args[i - 1].StartsWith("--", StringComparison.Ordinal))).ToList();
if (documentArgs.Count != 1)
{
    Console.Error.WriteLine("usage: rb-openapi <document.json> [--yaml true|false] [--response-hint true|false] | rb-openapi push --file-list <cache> --spec <name|id> --project <id> [...]");
    return 2;
}
bool Flag(string name) =>
    Array.IndexOf(args, name) is var i and >= 0 && i + 1 < args.Length ? !string.Equals(args[i + 1], "false", StringComparison.OrdinalIgnoreCase) : true;
var writeYaml = Flag("--yaml");
var responseHint = Flag("--response-hint");

// No failure of the tool may fail the customer's build, so whatever the catches below do not
// know becomes RB1002 too.
string? input = null;
try
{
    return await WriteYamlAsync();
}
catch (Exception e)
{
    Console.WriteLine($"{input ?? documentArgs[0]}(1,1): warning RB1002: The OpenAPI document could not be processed, no YAML was written. {e.Message}");
    return 0;
}

async Task<int> WriteYamlAsync()
{
    input = Path.GetFullPath(documentArgs[0]);
    string json;
    try
    {
        json = await File.ReadAllTextAsync(input);
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"{input}(1,1): warning RB1002: The OpenAPI document could not be read, no YAML was written. {e.Message}");
        return 0;
    }

    if (responseHint)
    {
        try
        {
            if (ResponseCoverage.Check(json, input) is { } warning)
                Console.WriteLine(warning);
        }
        catch (JsonException)
        {
            // Reported as RB1002 below when the YAML is written; without YAML an unreadable document stays silent here.
        }
    }

    if (!writeYaml)
        return 0;

    string yaml;
    try
    {
        yaml = JsonToYamlConverter.Convert(json);
    }
    catch (JsonException e)
    {
        Console.WriteLine($"{input}(1,1): warning RB1002: The OpenAPI document is not valid JSON, no YAML was written. {e.Message}");
        return 0;
    }

    var output = Path.ChangeExtension(input, ".yaml");
    try
    {
        // Unchanged content leaves the file alone, so an incremental build does not touch its timestamp.
        if (!File.Exists(output) || await File.ReadAllTextAsync(output) != yaml)
        {
            await File.WriteAllTextAsync(output, yaml);
            Console.WriteLine(BuildOutput.Message($"Routebase: wrote {output}"));
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        // Measured with a read-only YAML file, which ended the build with MSB3073.
        Console.WriteLine($"{output}(1,1): warning RB1002: The YAML copy could not be written. {e.Message}");
    }

    return 0;
}
