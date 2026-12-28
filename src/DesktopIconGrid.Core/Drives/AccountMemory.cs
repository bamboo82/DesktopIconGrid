using System.Text.Json;
using System.Text.Json.Nodes;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Sync;

namespace DesktopIconGrid.Core.Drives;

/// <summary>A remembered account. Its text never holds the password, so it cannot reach a log line or a message by accident.</summary>
public sealed record RememberedAccount(string User, string Password)
{
    public override string ToString() => nameof(RememberedAccount);
}

/// <summary>
/// The bar's own memory of accounts (0.20.0 plan 52 WP2), used instead of Windows' credential store, which is neither read
/// nor written. A target is what the account is for: for a network drive its server (<see cref="DrivePaths.ServerOf"/>).
/// </summary>
public interface IAccountMemory
{
    /// <summary>Keeps the account in place of the target's earlier one; false when it could not be kept.</summary>
    bool Remember(string target, string user, string password);

    /// <summary>The target's account; none when there is none or it cannot be read here (another Windows user or PC).</summary>
    RememberedAccount? Find(string target);

    /// <summary>False only when the entry is still there.</summary>
    bool Forget(string target);

    /// <summary>What is remembered, without any password: also an entry that cannot be read here, so it can be removed.</summary>
    IReadOnlyList<(string Target, string User)> List();
}

/// <summary>
/// <see cref="IAccountMemory"/> in <see cref="FileName"/> in the data folder, each password through
/// <see cref="ISecretProtector"/> (the app gives Windows' DPAPI for the current user). Never synced or imported. The file is
/// read at each use, so no password is held in memory between uses.
/// </summary>
public sealed class ProtectedAccountMemory(string filePath, ISecretProtector protector) : IAccountMemory
{
    public const string FileName = "accounts.json";
    public const int MaxAccounts = 256;
    private const long MaxFileBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly object _gate = new();

    public bool Remember(string target, string user, string password)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(password);
        string kept;
        try
        {
            kept = protector.Protect(password);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Accounts", $"A password could not be protected, so it is not kept: {ex.GetType().Name}");
            return false;
        }

        lock (_gate)
        {
            if (!Read(out var root))
            {
                return false;
            }

            var accounts = Accounts(root);
            foreach (var old in accounts.Where(node => IsOf(node, target)).ToList())
            {
                accounts.Remove(old);
            }

            if (accounts.Count >= MaxAccounts)
            {
                return false;
            }

            accounts.Add(new JsonObject { ["target"] = Key(target), ["user"] = user, ["password"] = kept });
            return Write(root);
        }
    }

    public RememberedAccount? Find(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (!Read(out var root) || Accounts(root).FirstOrDefault(node => IsOf(node, target)) is not { } node
                || Text(node, "user") is not { } user || Text(node, "password") is not { } kept)
            {
                return null;
            }

            try
            {
                return protector.Unprotect(kept) is { } password ? new RememberedAccount(user, password) : null;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                AppLog.Default.Debug("Accounts", $"A remembered password cannot be read here: {ex.GetType().Name}");
                return null;
            }
        }
    }

    public bool Forget(string target)
    {
        ArgumentNullException.ThrowIfNull(target);
        lock (_gate)
        {
            if (!Read(out var root))
            {
                return false;
            }

            var accounts = Accounts(root);
            var gone = accounts.Where(node => IsOf(node, target)).ToList();
            gone.ForEach(node => accounts.Remove(node));
            return gone.Count == 0 || Write(root);
        }
    }

    public IReadOnlyList<(string Target, string User)> List()
    {
        lock (_gate)
        {
            return Read(out var root)
                ? Accounts(root).Select(node => (Target: Text(node, "target"), User: Text(node, "user")))
                    .Where(entry => entry.Target is not null).Select(entry => (entry.Target!, entry.User ?? string.Empty)).ToList()
                : [];
        }
    }

    private static string Key(string target) => target.Trim().ToLowerInvariant();

    private static bool IsOf(JsonNode? node, string target) => Text(node, "target") is { } text && Key(text) == Key(target);

    private static string? Text(JsonNode? node, string member) =>
        node is JsonObject entry && entry[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonArray Accounts(JsonObject root)
    {
        if (root["accounts"] is not JsonArray accounts)
        {
            root["accounts"] = accounts = [];
        }

        return accounts;
    }

    /// <summary>False when the file is there and cannot be read just now: then it is not written over.</summary>
    private bool Read(out JsonObject root)
    {
        root = new JsonObject { ["version"] = 1 };
        try
        {
            var info = new FileInfo(filePath);
            if (!info.Exists)
            {
                return true;
            }

            if (info.Length <= MaxFileBytes)
            {
                try
                {
                    if (JsonNode.Parse(File.ReadAllBytes(filePath)) is JsonObject read && read["accounts"] is null or JsonArray)
                    {
                        foreach (var node in Accounts(read))
                        {
                            _ = Text(node, "target"); // a member named twice is found now
                        }

                        root = read;
                        return true;
                    }
                }
                catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
                {
                    AppLog.Default.Debug("Accounts", $"The account file is not the JSON this app writes: {ex.GetType().Name}");
                }
            }

            var aside = $"{filePath}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
            File.Move(filePath, aside);
            AppLog.Default.Warning("Accounts", $"The remembered accounts could not be read; the file is kept as {Path.GetFileName(aside)}");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Accounts", $"The remembered accounts cannot be read just now: {ex.GetType().Name}");
            return false;
        }
    }

    private bool Write(JsonObject root)
    {
        var temporary = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(filePath))!);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(JsonSerializer.SerializeToUtf8Bytes(root, Json));
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, filePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Accounts", $"The remembered accounts could not be written: {ex.GetType().Name}");
            try
            {
                File.Delete(temporary);
            }
            catch (Exception left) when (left is IOException or UnauthorizedAccessException)
            {
                AppLog.Default.Debug("Accounts", $"{Path.GetFileName(temporary)} could not be deleted");
            }

            return false;
        }
    }
}
