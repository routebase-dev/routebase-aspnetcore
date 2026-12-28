using System.Text.Json.Serialization;

namespace Routebase.ApiClient;

// Wire records of the spec list and the spec push, shared by the CLI and
// the build tool of Routebase.AspNetCore.

public record CliSpecListResult(IReadOnlyList<CliSpecDto> Items);

public record CliSpecDto(Guid Id, string Name);

public record CliSpecVersionListResult(IReadOnlyList<CliSpecVersionDto> Items);

public record CliSpecVersionDto(Guid Id, string VersionNumber, string Status);

/// <param name="OnBreaking">
/// <see cref="SpecPushOnBreaking.Refuse"/> turns the breaking-change gate on for this push,
/// <see cref="SpecPushOnBreaking.Accept"/> takes the breaking changes on purpose. Null leaves the field
/// out of the request, which keeps the behaviour of a client that never knew the gate (the rule of the
/// spec decides alone). <c>routebase spec push</c> 3.0.0 sends it on every real push.
/// </param>
/// <param name="Line">
/// The major version line to push into, instead of <paramref name="VersionId"/>. Left out of
/// the request when null, so a push without a line sends the same body as before.
/// </param>
public record CliSpecDraftPushRequest(
    string Content,
    string? Format = null,
    Guid? VersionId = null,
    bool? Overwrite = null,
    bool? CreateFoldersFromTags = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OnBreaking = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Line = null);

/// <summary>The values of <c>onBreaking</c> on the push route.</summary>
public static class SpecPushOnBreaking
{
    public const string Refuse = "refuse";
    public const string Accept = "accept";
}

public record CliSpecDraftPushResult(
    bool Success,
    bool Applied,
    Guid SpecPublicId,
    Guid? SpecVersionPublicId,
    IReadOnlyList<CliSpecDraftPushMessage>? Errors,
    IReadOnlyList<CliSpecDraftPushMessage>? Warnings,
    IReadOnlyList<CliSpecDraftPushChange>? Changes,
    IReadOnlyList<CliSpecDraftPushConflict>? Conflicts,
    bool BaselineMissing,
    string? DocumentHash,
    CliSpecDraftPushSummary? Summary,
    string? CreatedVersionNumber = null);

public record CliSpecDraftPushMessage(string Path, string Message);

public record CliSpecDraftPushChange(
    string ItemKind,
    string Key,
    Guid? EntityPublicId,
    string ChangeType,
    IReadOnlyList<string>? ChangedFields,
    bool IsBreaking,
    IReadOnlyList<string>? BreakingReasons);

public record CliSpecDraftPushConflict(
    string EntityType,
    Guid? EntityPublicId,
    string EntityName,
    string? Field,
    string? CurrentValue,
    string? FileValue,
    string Reason);

public record CliSpecDraftPushSummary(int Added, int Modified, int Removed, int Breaking, int Conflicts);
