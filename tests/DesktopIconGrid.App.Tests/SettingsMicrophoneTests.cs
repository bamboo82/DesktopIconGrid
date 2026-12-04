using System.Globalization;
using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.Storage;
using DesktopIconGrid.Core.Voice;
using DesktopIconGrid.Resources;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.App.Tests;

/// <summary>
/// 0.17.0 WP3: Settings ▸ Voice ▸ <em>Microphone</em> from a stand-in for Windows' recording devices. While tests run in
/// parallel only these change <see cref="SettingsViewModel.CaptureDevicesSource"/>; the Voice tab's fit tests change it
/// in the WPF windows collection, which runs alone.
/// </summary>
public sealed class SettingsMicrophoneTests
{
    private static readonly CaptureDevice Realtek = new("{0.0.1.00000000}.{aaaa}", "麥克風 (Realtek(R) Audio)");
    private static readonly CaptureDevice Headset = new("{0.0.1.00000000}.{bbbb}", "Headset Microphone (USB Audio)");
    private static readonly CaptureDevice Array = new("{0.0.1.00000000}.{cccc}", "Array Microphone (Intel® Smart Sound)");

    /// <summary>Windows' recording devices as a test sets them; a test changes them between two readings as a plug would.</summary>
    internal sealed class Devices : ICaptureDevices
    {
        public CaptureDevice? WindowsDefault { get; set; }

        public List<CaptureDevice> Connected { get; set; } = [];

        /// <summary>How many times the list was read.</summary>
        public int Reads { get; private set; }

        public CaptureDevice? Default() => WindowsDefault;

        public IReadOnlyList<CaptureDevice> Active()
        {
            Reads++;
            return [.. Connected];
        }

        public CaptureDevice? ActiveById(string id) => Connected.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Runs <paramref name="test"/> with <paramref name="devices"/> as Windows' and English as the UI's language (the order is by name in it).</summary>
    private static void With(Func<ICaptureDevices> devices, Action test)
    {
        var source = SettingsViewModel.CaptureDevicesSource;
        var languages = SettingsViewModel.InstalledVoiceLanguages;
        var culture = CultureInfo.CurrentUICulture;
        SettingsViewModel.CaptureDevicesSource = devices;
        SettingsViewModel.InstalledVoiceLanguages = () => ["en-US"];
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
        try
        {
            test();
        }
        finally
        {
            SettingsViewModel.CaptureDevicesSource = source;
            SettingsViewModel.InstalledVoiceLanguages = languages;
            CultureInfo.CurrentUICulture = culture;
        }
    }

    private static SettingsViewModel Settings(LocalSettings? local = null) => new(new LauncherSettings(), local ?? new LocalSettings());

    private static string Default(string name) => string.Format(CultureInfo.CurrentCulture, Strings.Settings_VoiceMicrophoneDefault, name);

    private static string NotConnected(string name) => string.Format(CultureInfo.CurrentCulture, Strings.Settings_VoiceMicrophoneNotConnected, name);

    [Fact]
    public void Windows_default_comes_first_with_its_name_then_the_devices_by_name()
    {
        var devices = new Devices { WindowsDefault = Realtek, Connected = [Realtek, Headset, Array] }; // Windows' own order
        With(() => devices, () =>
        {
            var settings = Settings();
            Assert.Equal([Strings.Settings_VoiceMicrophoneDefaultUnnamed], settings.Microphones.Select(m => m.Shown)); // nothing read before the tab shows
            Assert.Equal(0, devices.Reads);

            settings.ReadMicrophonesOnce();
            Assert.Equal([null, Array.Id, Headset.Id, Realtek.Id], settings.Microphones.Select(m => m.Id));
            Assert.Equal([Default(Realtek.Name), Array.Name, Headset.Name, Realtek.Name], settings.Microphones.Select(m => m.Shown));
            Assert.Equal(Realtek.Name, settings.Microphones[0].Name);
            Assert.Same(settings.Microphones[0], settings.SelectedMicrophone);
            Assert.All(settings.Microphones, m => Assert.True(m.IsConnected));
            Assert.False(settings.HasMissingMicrophone);
            Assert.False(settings.HasNoMicrophone);

            settings.ReadMicrophonesOnce(); // the tab shown again: the box reads it as it opens
            Assert.Equal(1, devices.Reads);

            devices.WindowsDefault = null; // Windows has no default to name
            settings.ReadMicrophones();
            Assert.Equal(Strings.Settings_VoiceMicrophoneDefaultUnnamed, settings.Microphones[0].Shown);
            Assert.Null(settings.Microphones[0].Name);
            Assert.Equal(Strings.Settings_VoiceMicrophoneDefaultUnnamed, settings.Microphones[0].ToString()); // what a screen reader and type-to-select read

            var local = settings.ToLocalSettings();
            Assert.Null(local.VoiceMicrophone);
            Assert.Null(local.VoiceMicrophoneName);
        });
    }

    [Fact]
    public void A_device_chosen_is_saved_with_its_id_and_name_and_Windows_default_with_neither()
    {
        var devices = new Devices { WindowsDefault = Realtek, Connected = [Realtek, Headset] };
        With(() => devices, () =>
        {
            var settings = Settings(new LocalSettings { VoiceHotkey = "Ctrl+Alt+V", VoiceLanguage = "en-US" });
            settings.ReadMicrophonesOnce();
            settings.SelectedMicrophone = settings.Microphones.Single(m => m.Id == Headset.Id);
            var local = settings.ToLocalSettings();
            Assert.Equal(Headset.Id, local.VoiceMicrophone);
            Assert.Equal(Headset.Name, local.VoiceMicrophoneName);
            Assert.Equal("Ctrl+Alt+V", local.VoiceHotkey); // the rest of this PC's settings as they were
            Assert.Equal("en-US", local.VoiceLanguage);

            settings.SelectedMicrophone = null!; // what a box says when it has no selection: Windows' default
            Assert.Same(settings.Microphones[0], settings.SelectedMicrophone);
            local = settings.ToLocalSettings();
            Assert.Null(local.VoiceMicrophone);
            Assert.Null(local.VoiceMicrophoneName);
        });
    }

    [Fact]
    public void The_saved_one_while_not_connected_stays_selected_with_its_warning_and_is_saved_as_it_was()
    {
        var devices = new Devices { WindowsDefault = Realtek, Connected = [Realtek] };
        With(() => devices, () =>
        {
            var settings = Settings(new LocalSettings { VoiceMicrophone = Headset.Id, VoiceMicrophoneName = Headset.Name });
            var saved = settings.SelectedMicrophone; // before anything is read: the saved one, by its saved name
            Assert.Equal(Headset.Id, saved.Id);
            Assert.Equal(Headset.Name, saved.Shown);

            settings.ReadMicrophonesOnce();
            Assert.Equal([null, Realtek.Id, Headset.Id], settings.Microphones.Select(m => m.Id)); // after the active ones
            Assert.Same(saved, settings.SelectedMicrophone);
            Assert.Equal(NotConnected(Headset.Name), saved.Shown);
            Assert.False(saved.IsConnected);
            Assert.True(settings.HasMissingMicrophone);
            Assert.False(settings.HasNoMicrophone);
            var local = settings.ToLocalSettings();
            Assert.Equal(Headset.Id, local.VoiceMicrophone);
            Assert.Equal(Headset.Name, local.VoiceMicrophoneName);

            devices.Connected = [Realtek, Headset]; // plugged in while Settings is open: the box reads the list as it opens
            settings.ReadMicrophones();
            Assert.Same(saved, settings.SelectedMicrophone);
            Assert.Equal([null, Headset.Id, Realtek.Id], settings.Microphones.Select(m => m.Id));
            Assert.Equal(Headset.Name, saved.Shown);
            Assert.True(saved.IsConnected);
            Assert.False(settings.HasMissingMicrophone);

            settings.SelectedMicrophone = settings.Microphones.Single(m => m.Id == Realtek.Id);
            devices.Connected = [Realtek]; // taken out again: the saved one stays in the list, to be chosen again
            settings.ReadMicrophones();
            Assert.Equal(Realtek.Id, settings.SelectedMicrophone.Id);
            Assert.Equal([null, Realtek.Id, Headset.Id], settings.Microphones.Select(m => m.Id));
            Assert.False(settings.HasMissingMicrophone);
        });
    }

    [Fact]
    public void A_saved_one_without_a_name_is_shown_by_its_id()
    {
        var devices = new Devices { WindowsDefault = null };
        With(() => devices, () =>
        {
            var settings = Settings(new LocalSettings { VoiceMicrophone = Headset.Id });
            settings.ReadMicrophonesOnce();
            Assert.Equal(NotConnected(Headset.Id), settings.SelectedMicrophone.Shown);
            var local = settings.ToLocalSettings();
            Assert.Equal(Headset.Id, local.VoiceMicrophone);
            Assert.Null(local.VoiceMicrophoneName);
        });
    }

    [Fact]
    public void No_device_at_all_leaves_Windows_default_and_says_so_until_one_comes()
    {
        var devices = new Devices();
        With(() => devices, () =>
        {
            var settings = Settings();
            settings.ReadMicrophonesOnce();
            var only = Assert.Single(settings.Microphones);
            Assert.Equal(Strings.Settings_VoiceMicrophoneDefaultUnnamed, only.Shown);
            Assert.Same(only, settings.SelectedMicrophone);
            Assert.True(settings.HasNoMicrophone);
            Assert.False(settings.HasMissingMicrophone);

            devices.WindowsDefault = Headset;
            devices.Connected = [Headset];
            settings.ReadMicrophones();
            Assert.False(settings.HasNoMicrophone);
            Assert.Equal([Default(Headset.Name), Headset.Name], settings.Microphones.Select(m => m.Shown));
            Assert.Same(only, settings.SelectedMicrophone);
        });
    }

    [Fact]
    public void A_reading_keeps_the_selection_though_the_box_lets_go_of_it_meanwhile()
    {
        var devices = new Devices { WindowsDefault = Realtek, Connected = [Realtek, Headset] };
        With(() => devices, () =>
        {
            var settings = Settings();
            settings.ReadMicrophonesOnce();
            var chosen = settings.Microphones.Single(m => m.Id == Headset.Id);
            settings.SelectedMicrophone = chosen;

            // While its list changes, a ComboBox may say it has no selection; that is not the user's choice.
            settings.Microphones.CollectionChanged += (_, _) => settings.SelectedMicrophone = null!;
            var said = new List<string?>();
            settings.PropertyChanged += (_, e) => said.Add(e.PropertyName);
            devices.Connected = [Array, new CaptureDevice(Headset.Id.ToUpperInvariant(), "Headset Microphone (USB Audio 2)"), Realtek]; // renamed, one more
            settings.ReadMicrophones();

            Assert.Same(chosen, settings.SelectedMicrophone);
            Assert.Equal("Headset Microphone (USB Audio 2)", chosen.Shown); // the same device, by its id in any case
            Assert.Equal([null, Array.Id, Headset.Id, Realtek.Id], settings.Microphones.Select(m => m.Id));
            Assert.Contains(nameof(SettingsViewModel.SelectedMicrophone), said); // said again, so the box shows it
        });
    }

    [Fact]
    public void A_list_that_cannot_be_read_leaves_Windows_default_and_the_saved_choice()
    {
        With(() => throw new COMException("The audio service is not running.", unchecked((int)0x80070426)), () =>
        {
            var settings = Settings(new LocalSettings { VoiceMicrophone = Headset.Id, VoiceMicrophoneName = Headset.Name });
            settings.ReadMicrophonesOnce();
            Assert.Equal([null, Headset.Id], settings.Microphones.Select(m => m.Id));
            Assert.Equal(Headset.Id, settings.SelectedMicrophone.Id);
            Assert.True(settings.HasMissingMicrophone);
            Assert.True(settings.HasNoMicrophone);
            Assert.Equal(Headset.Id, settings.ToLocalSettings().VoiceMicrophone);
        });
    }
}
