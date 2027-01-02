using System.Text.Json;
using System.Text.Json.Serialization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Models;

namespace DesktopIconGrid.Core.Storage;

/// <summary>
/// Settings that belong to this PC and never travel with the bar (review 27 B4). The voice hotkey takes a key
/// combination away from every program and opens the microphone, and the voice language names a recogniser of this PC,
/// so neither may arrive with a synced, restored or imported layout and act on its own. They are kept in a file of
/// their own next to the layout (<see cref="FileName"/>), which no sync, restore, import or layout history reads or
/// writes, one set per PC (<see cref="LocalSettingsStore"/>): a portable copy's file goes with the drive, but each PC
/// it is used on has its own.
/// </summary>
public sealed class LocalSettings
{
    public const string FileName = "this-pc.json";

    /// <summary>A file larger than this is no file of this app's and is not read.</summary>
    public const long MaxFileBytes = 1024 * 1024;

    /// <summary>The voice hotkey (<c>Ctrl+Alt+V</c>); <see langword="null"/> for none, the default.</summary>
    public string? VoiceHotkey { get; set; }

    /// <summary>The culture voice launch listens in (<c>zh-TW</c>); <see langword="null"/> follows the bar's language.</summary>
    public string? VoiceLanguage { get; set; }

    /// <summary>
    /// The microphone voice launch listens with (0.17.0 WP3): the recording device's endpoint id
    /// (<c>{0.0.1.00000000}.{…}</c>), which belongs to this PC; <see langword="null"/>, the default, is Windows' default
    /// recording device, as before.
    /// </summary>
    public string? VoiceMicrophone { get; set; }

    /// <summary>The chosen microphone's name when it was chosen, shown while it is not connected (0.17.0 WP3).</summary>
    public string? VoiceMicrophoneName { get; set; }

    /// <summary>The plugins that are not to run on this PC, by their ids (0.21.0 plan 56). Like the next three, a choice for this PC alone: what runs here is decided here.</summary>
    public List<string>? DisabledPlugins { get; set; }

    /// <summary>暫停所有插件: no plugin runs on this PC.</summary>
    public bool? PluginsPaused { get; set; }

    /// <summary>The folders looked into for plugins besides the sync place and what other PCs sent.</summary>
    public List<string>? PluginFolders { get; set; }

    /// <summary>The build folders plugins run from in 開發模式; each runs only while it is approved (<see cref="Plugins.PluginTrust"/>).</summary>
    public List<string>? PluginBuildFolders { get; set; }

    /// <summary>The size the window 插件 was left at; <see langword="null"/> is its own.</summary>
    public WindowSize? PluginsWindow { get; set; }

    /// <summary>Properties written by a newer version, kept through a save.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>What the window 插件 keeps here, as <paramref name="now"/> has it: for settings that were open beside it.</summary>
    public void TakePluginsFrom(LocalSettings now)
    {
        ArgumentNullException.ThrowIfNull(now);
        (DisabledPlugins, PluginsPaused, PluginFolders, PluginBuildFolders, PluginsWindow) = (now.DisabledPlugins, now.PluginsPaused, now.PluginFolders, now.PluginBuildFolders, now.PluginsWindow);
    }

    public LocalSettings Clone() => new()
    {
        VoiceHotkey = VoiceHotkey,
        VoiceLanguage = VoiceLanguage,
        VoiceMicrophone = VoiceMicrophone,
        VoiceMicrophoneName = VoiceMicrophoneName,
        DisabledPlugins = DisabledPlugins is null ? null : [.. DisabledPlugins],
        PluginsPaused = PluginsPaused,
        PluginFolders = PluginFolders is null ? null : [.. PluginFolders],
        PluginBuildFolders = PluginBuildFolders is null ? null : [.. PluginBuildFolders],
        PluginsWindow = PluginsWindow,
        ExtensionData = ExtensionData is null ? null : new Dictionary<string, JsonElement>(ExtensionData),
    };

    /// <summary>Whether both would be written the same.</summary>
    public bool IsSameAs(LocalSettings other) => JsonSerializer.Serialize(this) == JsonSerializer.Serialize(other);

    /// <summary>The longest microphone id or name kept; Windows' endpoint ids are about 55 characters.</summary>
    public const int MaxMicrophoneLength = 200;

    /// <summary>
    /// Trims, and drops what no version writes: a hotkey over 100 characters, a language over 20, a microphone id or name
    /// over <see cref="MaxMicrophoneLength"/> (both go together, and a name without an id), what is no plugin's id or no full
    /// path, and more of them than are used.
    /// </summary>
    public void Normalize()
    {
        VoiceHotkey = string.IsNullOrWhiteSpace(VoiceHotkey) || VoiceHotkey.Trim().Length > 100 ? null : VoiceHotkey.Trim();
        VoiceLanguage = string.IsNullOrWhiteSpace(VoiceLanguage) || VoiceLanguage.Trim().Length > 20 ? null : VoiceLanguage.Trim();
        var microphone = VoiceMicrophone?.Trim();
        var name = VoiceMicrophoneName?.Trim();
        if (string.IsNullOrEmpty(microphone) || microphone.Length > MaxMicrophoneLength || name?.Length > MaxMicrophoneLength)
        {
            microphone = null;
            name = null;
        }

        VoiceMicrophone = microphone;
        VoiceMicrophoneName = string.IsNullOrEmpty(name) ? null : name;
        DisabledPlugins = Kept(DisabledPlugins?.Where(Plugins.PluginManifest.IsId).Distinct(StringComparer.Ordinal), Plugins.PluginTrust.MaxEntries);
        PluginsPaused = PluginsPaused is true ? true : null;
        PluginFolders = Folders(PluginFolders, Plugins.PluginScan.MaxFolders);
        PluginBuildFolders = Folders(PluginBuildFolders, Plugins.PluginBuildFolder.MaxFolders);
        PluginsWindow = PluginsWindow is { Width: > 0 and <= 20000, Height: > 0 and <= 20000 } ? PluginsWindow : null;
    }

    private static List<string>? Folders(List<string>? folders, int most) =>
        Kept(folders?.Where(folder => folder is { Length: <= MaxFolderLength } && Path.IsPathFullyQualified(folder)).Distinct(StringComparer.OrdinalIgnoreCase), most);

    private static List<string>? Kept(IEnumerable<string>? entries, int most) => entries?.Take(most).ToList() is { Count: > 0 } kept ? kept : null;

    private const int MaxFolderLength = 1000;
}

/// <summary>A window's size in WPF's units, at the dialogs' text size 100 %.</summary>
public sealed record WindowSize(int Width, int Height);

/// <summary>
/// Reads and writes <see cref="LocalSettings"/>, one set per PC, by <see cref="ThisDevice.Id"/> as
/// <see cref="SpecialIcons.CommandTrust"/> keys its approvals (the review's answer on WP3): a portable copy carried to
/// another PC does not register its microphone hotkey there. Without this PC's own id
/// (<see cref="ThisDevice.IsOfThisMachine"/> false) nothing is read or written, and what is set holds until the
/// program ends, as approvals do.
/// </summary>
/// <param name="filePath">The file; <see langword="null"/> keeps the settings in memory only (tests).</param>
public sealed class LocalSettingsStore(string? filePath)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string? FilePath { get; } = filePath;

    public static string GetDefaultFilePath() => Path.Combine(Path.GetDirectoryName(LayoutStorage.GetDefaultFilePath())!, LocalSettings.FileName);

    /// <summary>This PC's settings; the defaults when the file is missing, too large or cannot be read, or has none for this PC.</summary>
    public LocalSettings Load()
    {
        if (FilePath is null || ThisPc() is not { } pc)
        {
            return new LocalSettings();
        }

        var (file, _) = Read();
        if (file?.Pcs is not null && file.Pcs.TryGetValue(pc, out var mine) && mine is not null)
        {
            mine.Normalize();
            return mine;
        }

        return new LocalSettings();
    }

    /// <summary>
    /// Saves this PC's settings beside the other PCs' (to a temporary file, then in its place). False when they are not
    /// kept past this run: the file could not be written, or this PC's own id is not known.
    /// </summary>
    public bool Save(LocalSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (FilePath is null)
        {
            return true;
        }

        if (ThisPc() is not { } pc)
        {
            AppLog.Default.Info("Settings", "This PC's own id could not be read: its voice settings hold until the program ends");
            return false;
        }

        var (file, readable) = Read();
        if (!readable)
        {
            return false; // the other PCs' settings are in it and could not be read: not written over
        }

        file ??= new LocalSettingsFile();
        file.Pcs ??= new Dictionary<string, LocalSettings?>(StringComparer.Ordinal);
        file.Pcs[pc] = settings;
        file.ExtensionData?.Remove("voiceHotkey"); // a development build of 0.11.0 kept one set for every PC
        file.ExtensionData?.Remove("voiceLanguage");
        var temporary = FilePath + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(file, Json));
            File.Move(temporary, FilePath, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Settings", $"This PC's settings could not be saved: {ex.Message}");
            return false;
        }
    }

    /// <summary>The key of this PC's settings, or <see langword="null"/> when this PC's own id is not known.</summary>
    private static string? ThisPc() => ThisDevice.IsOfThisMachine && !string.IsNullOrWhiteSpace(ThisDevice.Id) ? ThisDevice.Id : null;

    /// <summary>
    /// The file: <see langword="null"/> when it is missing, too large or not this app's (and then written anew), with
    /// <c>Readable</c> false only when it is there and could not be read now (a lock), so a save does not overwrite it.
    /// </summary>
    private (LocalSettingsFile? File, bool Readable) Read()
    {
        try
        {
            var info = new FileInfo(FilePath!);
            if (!info.Exists)
            {
                return (null, true);
            }

            if (info.Length > LocalSettings.MaxFileBytes)
            {
                AppLog.Default.Warning("Settings", $"This PC's settings file is {info.Length} bytes, more than any this app writes; it is not read");
                return (null, true);
            }

            return (JsonSerializer.Deserialize<LocalSettingsFile>(File.ReadAllBytes(FilePath!), Json), true);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            AppLog.Default.Warning("Settings", $"This PC's settings could not be read: {ex.Message}");
            return (null, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Default.Warning("Settings", $"This PC's settings could not be read: {ex.Message}");
            return (null, false);
        }
    }

    /// <summary>The file: each PC's settings by its id, and what a newer version wrote.</summary>
    private sealed class LocalSettingsFile
    {
        public Dictionary<string, LocalSettings?>? Pcs { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }
}
