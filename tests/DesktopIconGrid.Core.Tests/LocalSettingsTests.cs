using System.Text.Json;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;

namespace DesktopIconGrid.Core.Tests;

/// <summary>
/// Review 27 B4: the voice hotkey and language are this PC's, in a file nothing synced or restored touches, one set per
/// PC (the review's answer on WP3).
/// </summary>
[Collection("This device")] // sets ThisDevice.Id, which is process-wide
public sealed class LocalSettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("dig-local-").FullName;
    private readonly string? _device = ThisDevice.Id;

    public LocalSettingsTests() => ThisDevice.Id = "pc-a";

    public void Dispose()
    {
        ThisDevice.Id = _device;
        ThisDevice.IsOfThisMachine = true;
        Directory.Delete(_folder, recursive: true);
    }

    private LocalSettingsStore Store() => new(Path.Combine(_folder, LocalSettings.FileName));

    [Fact]
    public void This_PCs_settings_round_trip_and_keep_what_a_newer_version_wrote()
    {
        var store = Store();
        Assert.Null(store.Load().VoiceHotkey); // no file yet

        File.WriteAllText(store.FilePath!, """{"pcs":{"pc-a":{"voiceHotkey":" Ctrl+Alt+V ","voiceLanguage":"zh-TW","futureSetting":42}},"futureTop":1}""");
        var settings = store.Load();
        Assert.Equal(("Ctrl+Alt+V", "zh-TW"), (settings.VoiceHotkey, settings.VoiceLanguage));

        settings.VoiceLanguage = null;
        Assert.True(store.Save(settings));
        var again = store.Load();
        Assert.Equal(("Ctrl+Alt+V", (string?)null), (again.VoiceHotkey, again.VoiceLanguage));
        Assert.Equal(42, again.ExtensionData!["futureSetting"].GetInt32());
        Assert.Contains("futureTop", File.ReadAllText(store.FilePath!));
    }

    [Fact]
    public void The_microphone_is_written_only_when_chosen_read_back_and_kept_by_an_older_version()
    {
        // 0.17.0 WP3: the endpoint id and its name beside the voice hotkey and language, this PC's own.
        var store = Store();
        Assert.True(store.Save(new LocalSettings { VoiceHotkey = "Ctrl+Alt+V" }));
        Assert.DoesNotContain("voiceMicrophone", File.ReadAllText(store.FilePath!), StringComparison.Ordinal);
        Assert.Null(store.Load().VoiceMicrophone);

        const string id = "{0.0.1.00000000}.{8a2f0c1e-5b6d-4c3a-9e7f-1d2b3c4d5e6f}";
        Assert.True(store.Save(new LocalSettings { VoiceMicrophone = id, VoiceMicrophoneName = "Microphone (USB Audio)" }));
        Assert.Contains("\"voiceMicrophone\"", File.ReadAllText(store.FilePath!), StringComparison.Ordinal);
        var back = store.Load();
        Assert.Equal((id, "Microphone (USB Audio)"), (back.VoiceMicrophone, back.VoiceMicrophoneName));
        Assert.Equal(id, back.Clone().VoiceMicrophone);

        // A version before 0.17.0 has no such fields: they stay in its extension data through its save.
        var older = JsonSerializer.Deserialize<OlderLocalSettings>(JsonSerializer.Serialize(back, new JsonSerializerOptions(JsonSerializerDefaults.Web)), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var kept = JsonSerializer.Deserialize<LocalSettings>(JsonSerializer.Serialize(older, new JsonSerializerOptions(JsonSerializerDefaults.Web)), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal((id, "Microphone (USB Audio)"), (kept.VoiceMicrophone, kept.VoiceMicrophoneName));
    }

    [Theory]
    [InlineData(" {0.0.1.00000000}.{a} ", " USB ", "{0.0.1.00000000}.{a}", "USB")]
    [InlineData("{0.0.1.00000000}.{a}", null, "{0.0.1.00000000}.{a}", null)]
    [InlineData("{0.0.1.00000000}.{a}", "", "{0.0.1.00000000}.{a}", null)]
    [InlineData(null, "USB", null, null)] // a name without an id
    [InlineData("  ", "USB", null, null)]
    public void The_microphone_is_normalised(string? id, string? name, string? keptId, string? keptName)
    {
        var settings = new LocalSettings { VoiceMicrophone = id, VoiceMicrophoneName = name };
        settings.Normalize();
        Assert.Equal((keptId, keptName), (settings.VoiceMicrophone, settings.VoiceMicrophoneName));
    }

    [Fact]
    public void A_microphone_id_or_name_over_200_characters_is_dropped_with_the_other()
    {
        var settings = new LocalSettings { VoiceMicrophone = new string('a', 201), VoiceMicrophoneName = "USB" };
        settings.Normalize();
        Assert.Equal(((string?)null, (string?)null), (settings.VoiceMicrophone, settings.VoiceMicrophoneName));

        settings = new LocalSettings { VoiceMicrophone = "{0.0.1.00000000}.{a}", VoiceMicrophoneName = new string('n', 201) };
        settings.Normalize();
        Assert.Equal(((string?)null, (string?)null), (settings.VoiceMicrophone, settings.VoiceMicrophoneName));

        settings = new LocalSettings { VoiceMicrophone = new string('a', 200), VoiceMicrophoneName = new string('n', 200) };
        settings.Normalize();
        Assert.Equal(200, settings.VoiceMicrophone!.Length);
        Assert.Equal(200, settings.VoiceMicrophoneName!.Length);
    }

    /// <summary>This PC's settings as 0.16.1 reads them: the hotkey and the language, and what it does not know kept.</summary>
    private sealed class OlderLocalSettings
    {
        public string? VoiceHotkey { get; set; }

        public string? VoiceLanguage { get; set; }

        [System.Text.Json.Serialization.JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    [Fact]
    public void Each_PC_that_uses_the_file_has_its_own_settings()
    {
        // A portable copy carried to another PC must not register its microphone hotkey there.
        var store = Store();
        Assert.True(store.Save(new LocalSettings { VoiceHotkey = "Ctrl+Alt+V" }));

        ThisDevice.Id = "pc-b";
        Assert.Null(store.Load().VoiceHotkey);
        Assert.True(store.Save(new LocalSettings { VoiceLanguage = "en-US" }));

        ThisDevice.Id = "pc-a";
        var mine = store.Load();
        Assert.Equal(("Ctrl+Alt+V", (string?)null), (mine.VoiceHotkey, mine.VoiceLanguage));
    }

    [Fact]
    public void Without_this_PCs_own_id_nothing_is_read_or_written()
    {
        var store = Store();
        store.Save(new LocalSettings { VoiceHotkey = "Ctrl+Alt+V" });

        ThisDevice.IsOfThisMachine = false; // the id is the data folder's, which travels: as approvals, this run only
        Assert.Null(store.Load().VoiceHotkey);
        Assert.False(store.Save(new LocalSettings { VoiceHotkey = "Ctrl+Alt+X" }));

        ThisDevice.IsOfThisMachine = true;
        Assert.Equal("Ctrl+Alt+V", store.Load().VoiceHotkey); // untouched
    }

    [Fact]
    public void A_broken_or_oversized_file_or_one_set_for_every_PC_reads_as_no_settings()
    {
        var store = Store();

        File.WriteAllText(store.FilePath!, "{ not json");
        Assert.Null(store.Load().VoiceHotkey);

        File.WriteAllText(store.FilePath!, "{\"pcs\":{\"pc-a\":{\"voiceHotkey\":\"Ctrl+V\"}},\"x\":\"" + new string('a', (int)LocalSettings.MaxFileBytes) + "\"}");
        Assert.Null(store.Load().VoiceHotkey);

        File.WriteAllText(store.FilePath!, "{\"pcs\":{\"pc-a\":{\"voiceHotkey\":\"" + new string('a', 101) + "\",\"voiceLanguage\":\"" + new string('b', 21) + "\"}}}");
        var odd = store.Load();
        Assert.Equal(((string?)null, (string?)null), (odd.VoiceHotkey, odd.VoiceLanguage));

        // A development build of 0.11.0 kept one set for every PC: it is no PC's, and goes at the next save.
        File.WriteAllText(store.FilePath!, """{"voiceHotkey":"Ctrl+V"}""");
        Assert.Null(store.Load().VoiceHotkey);
        Assert.True(store.Save(new LocalSettings()));
        Assert.DoesNotContain("voiceHotkey", File.ReadAllText(store.FilePath!));
    }

    [Fact]
    public void A_layout_that_carries_a_voice_hotkey_does_not_set_one()
    {
        // A synced or restored copy written by a development build of 0.11.0 had the hotkey in its settings.
        var settings = JsonSerializer.Deserialize<LauncherSettings>("""{"voiceHotkey":"Ctrl+V","voiceLanguage":"en-US"}""", LayoutStorage.JsonOptions)!;

        Assert.Null(typeof(LauncherSettings).GetProperty("VoiceHotkey"));
        Assert.True(settings.ExtensionData!.ContainsKey("voiceHotkey")); // kept as an unknown property, used by nothing
    }
}
