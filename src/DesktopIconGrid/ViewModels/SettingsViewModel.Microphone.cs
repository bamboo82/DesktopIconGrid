using System.Collections.ObjectModel;
using System.Globalization;
using DesktopIconGrid.Core.Diagnostics;
using DesktopIconGrid.Core.Voice;
using DesktopIconGrid.Infrastructure;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;

namespace DesktopIconGrid.ViewModels;

/// <summary>
/// One item of Settings ▸ Voice ▸ Microphone (0.17.0 WP3): Windows' default (<see cref="Id"/> <see langword="null"/>), a
/// recording device that is active now, or the chosen one while it is not connected. A device keeps its object for as
/// long as the dialog is open, so reading the list again keeps the box's selection.
/// </summary>
public sealed class MicrophoneOption(string? id) : ObservableObject
{
    private string? _name;
    private string _shown = string.Empty;
    private bool _isConnected = true;

    /// <summary>The device's endpoint id; <see langword="null"/> for Windows' default.</summary>
    public string? Id { get; } = id;

    /// <summary>The name Windows' sound settings show (for Windows' default, the default device's), when known.</summary>
    public string? Name
    {
        get => _name;
        set => SetProperty(ref _name, value);
    }

    /// <summary>What the box shows for it.</summary>
    public string Shown
    {
        get => _shown;
        set => SetProperty(ref _shown, value ?? string.Empty);
    }

    /// <summary>False only for a chosen device that is not connected now.</summary>
    public bool IsConnected
    {
        get => _isConnected;
        set => SetProperty(ref _isConnected, value);
    }

    /// <summary>The item's text, for the box's type-to-select and for screen readers.</summary>
    public override string ToString() => Shown;
}

/// <summary>
/// Settings ▸ Voice ▸ <em>Microphone</em> (0.17.0 WP3): which recording device voice launch listens with, this PC's own
/// (<c>voiceMicrophone</c> and <c>voiceMicrophoneName</c> in <c>this-pc.json</c>, never synced). The list is read when
/// the tab is first shown and each time the box opens; reading it reads names and states only, and no device is ever
/// opened here.
/// </summary>
public sealed partial class SettingsViewModel
{
    private MicrophoneOption _selectedMicrophone = null!; // InitMicrophones, from the constructor
    private bool _microphonesRead;
    private bool _readingMicrophones;
    private bool _hasNoMicrophone;

    /// <summary>Windows' recording devices; tests give their own.</summary>
    internal static Func<ICaptureDevices> CaptureDevicesSource { get; set; } = () => new CaptureDevices();

    /// <summary>Windows' default first, then the active devices by name in the UI's language, then the chosen one while it is not connected.</summary>
    public ObservableCollection<MicrophoneOption> Microphones { get; } = [];

    public MicrophoneOption SelectedMicrophone
    {
        get => _selectedMicrophone;
        set
        {
            if (value is null && _readingMicrophones)
            {
                return; // the box between two states of its list; the selection is said again once the list is read
            }

            if (SetProperty(ref _selectedMicrophone, value ?? Microphones[0]))
            {
                OnPropertyChanged(nameof(HasMissingMicrophone));
            }
        }
    }

    /// <summary>The chosen device is not connected: until it is, voice launch listens with Windows' default.</summary>
    public bool HasMissingMicrophone => _selectedMicrophone is { Id: not null, IsConnected: false };

    /// <summary>The last reading found no active recording device.</summary>
    public bool HasNoMicrophone
    {
        get => _hasNoMicrophone;
        private set => SetProperty(ref _hasNoMicrophone, value);
    }

    /// <summary>The saved choice before anything is read: the box has its item, and Save keeps it as it was.</summary>
    private void InitMicrophones()
    {
        var windowsDefault = new MicrophoneOption(null) { Shown = Strings.Settings_VoiceMicrophoneDefaultUnnamed };
        Microphones.Add(windowsDefault);
        _selectedMicrophone = windowsDefault;
        if (!string.IsNullOrEmpty(_originalLocal.VoiceMicrophone))
        {
            var saved = new MicrophoneOption(_originalLocal.VoiceMicrophone) { Name = _originalLocal.VoiceMicrophoneName };
            saved.Shown = saved.Name ?? _originalLocal.VoiceMicrophone;
            Microphones.Add(saved);
            _selectedMicrophone = saved;
        }
    }

    /// <summary>Reads the list the first time the tab is shown; later readings come from the box opening.</summary>
    public void ReadMicrophonesOnce()
    {
        if (!_microphonesRead)
        {
            ReadMicrophones();
        }
    }

    /// <summary>
    /// Reads Windows' recording devices again: a headset plugged in since shows up, one taken out goes, unless it is the
    /// chosen one, which stays as not connected. The items keep their objects, so the selection stays.
    /// </summary>
    public void ReadMicrophones()
    {
        CaptureDevice? windowsDefault;
        IReadOnlyList<CaptureDevice> active;
        try
        {
            var devices = CaptureDevicesSource();
            windowsDefault = devices.Default();
            active = devices.Active();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Default.Warning("Voice", $"The recording devices could not be listed: {ex.Message}");
            windowsDefault = null;
            active = [];
        }

        var byName = StringComparer.Create(CultureInfo.CurrentUICulture, ignoreCase: true);
        var wanted = new List<(string? Id, string? Name, string Shown, bool Connected)>
        {
            (null, windowsDefault?.Name, windowsDefault is null
                ? Strings.Settings_VoiceMicrophoneDefaultUnnamed
                : string.Format(CultureInfo.CurrentCulture, Strings.Settings_VoiceMicrophoneDefault, windowsDefault.Name), true),
        };
        foreach (var device in active.OrderBy(d => d.Name, byName).ThenBy(d => d.Id, StringComparer.Ordinal))
        {
            if (!wanted.Exists(w => SameDevice(w.Id, device.Id)))
            {
                wanted.Add((device.Id, device.Name, device.Name, true));
            }
        }

        void KeepNotConnected(string? id, string? name)
        {
            if (!string.IsNullOrEmpty(id) && !wanted.Exists(w => SameDevice(w.Id, id)))
            {
                var shown = string.IsNullOrWhiteSpace(name) ? id : name;
                wanted.Add((id, name, string.Format(CultureInfo.CurrentCulture, Strings.Settings_VoiceMicrophoneNotConnected, shown), false));
            }
        }

        KeepNotConnected(_selectedMicrophone.Id, _selectedMicrophone.Name);
        KeepNotConnected(_originalLocal.VoiceMicrophone, _originalLocal.VoiceMicrophoneName);

        _readingMicrophones = true;
        try
        {
            for (var i = 0; i < wanted.Count; i++)
            {
                var (id, name, shown, connected) = wanted[i];
                var at = -1;
                for (var j = i; j < Microphones.Count; j++)
                {
                    if (SameDevice(Microphones[j].Id, id))
                    {
                        at = j;
                        break;
                    }
                }

                MicrophoneOption option;
                if (at < 0)
                {
                    option = new MicrophoneOption(id);
                    Microphones.Insert(i, option);
                }
                else
                {
                    option = Microphones[at];
                    if (at != i)
                    {
                        Microphones.Move(at, i);
                    }
                }

                option.Name = name;
                option.Shown = shown;
                option.IsConnected = connected;
            }

            while (Microphones.Count > wanted.Count)
            {
                Microphones.RemoveAt(Microphones.Count - 1); // never the chosen one: it is in the list above
            }
        }
        finally
        {
            _readingMicrophones = false;
        }

        _microphonesRead = true;
        HasNoMicrophone = active.Count == 0;
        OnPropertyChanged(nameof(SelectedMicrophone));
        OnPropertyChanged(nameof(HasMissingMicrophone));
        AppLog.Default.Debug("Voice", $"Settings listed {active.Count} active recording device(s){(windowsDefault is null ? ", and no default" : string.Empty)}");
    }

    /// <summary>Two endpoint ids name one device; Windows' default only matches itself.</summary>
    private static bool SameDevice(string? one, string? other) =>
        one is null || other is null ? one is null && other is null : string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
