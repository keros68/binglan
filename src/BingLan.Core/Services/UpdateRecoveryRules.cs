namespace BingLan.Core.Services;

public static class UpdateRecoveryRules
{
    public const string ReadyArgumentPrefix = "--update-ready-event=";
    public const string ReadyEventPrefix = @"Local\BingLan.Update.Ready.";

    public static string? ReadyEventName(IEnumerable<string> arguments)
    {
        var argument = arguments.FirstOrDefault(value => value.StartsWith(ReadyArgumentPrefix, StringComparison.Ordinal));
        var name = argument?[ReadyArgumentPrefix.Length..];
        return name is not null && name.StartsWith(ReadyEventPrefix, StringComparison.Ordinal)
            && name.Length == ReadyEventPrefix.Length + 64
            && name[ReadyEventPrefix.Length..].All(char.IsAsciiHexDigit)
                ? name : null;
    }

    // Install logs can contain file paths and command lines. Export only these fixed outcomes.
    public static string ExportStatus(string? contents)
    {
        var allowed = new[] { "started", "prepare-failed", "files-verified", "startup-confirmed", "startup-unconfirmed", "startup-save-failed", "files-invalid", "rollback-restored", "rollback-failed" };
        return allowed.Contains(contents?.Trim(), StringComparer.Ordinal)
            ? contents!.Trim() : "unavailable";
    }
}
