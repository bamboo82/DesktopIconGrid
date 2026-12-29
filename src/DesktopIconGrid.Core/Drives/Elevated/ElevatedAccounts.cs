using System.Text.Json;
using System.Text.Json.Nodes;

namespace DesktopIconGrid.Core.Drives.Elevated;

/// <summary>
/// The remembered password of a mapping from <c>accounts.json</c>'s bytes, by the account memory's rule: the server's
/// entry, for the mapping's own user (0.20.0 plan 53). The file is any program's to write: what does not fit is no password.
/// </summary>
public static class ElevatedAccounts
{
    public static string? PasswordOf(byte[]? file, DriveMapping mapping, Func<string, string?> unprotect)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(unprotect);
        if (file is null || DrivePaths.ServerOf(mapping.Path) is not { } server)
        {
            return null;
        }

        try
        {
            var entry = (JsonNode.Parse(file)?["accounts"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(node => string.Equals(DriveListJson.TextOf(node["target"])?.Trim(), server, StringComparison.OrdinalIgnoreCase));
            return entry is not null
                && string.Equals(DriveListJson.TextOf(entry["user"]), mapping.User, StringComparison.OrdinalIgnoreCase)
                && DriveListJson.TextOf(entry["password"]) is { } kept
                    ? unprotect(kept)
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>This PC's list from <c>drives.json</c>'s bytes: none for a file that is not one, an empty list when it has none for this PC.</summary>
    public static DriveList? ListOf(byte[]? file, string? pc)
    {
        if (file is null || string.IsNullOrEmpty(pc))
        {
            return null;
        }

        try
        {
            return JsonNode.Parse(file) is JsonObject root && root["pcs"] is null or JsonObject ? DriveListJson.ListOf(root["pcs"]?[pc] as JsonObject) : null;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}
