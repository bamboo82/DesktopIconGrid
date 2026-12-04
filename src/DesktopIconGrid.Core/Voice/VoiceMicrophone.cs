namespace DesktopIconGrid.Core.Voice;

/// <summary>
/// The microphone one listening uses (0.17.0 WP3), found before the window says it is listening so that it can name it.
/// <see cref="Id"/> is the chosen device's endpoint id, or <see langword="null"/> for Windows' default; <see cref="Name"/>
/// the name of the device in use when there is one to show; <see cref="NotFound"/> the chosen device's name when it is not
/// connected and Windows' default listens in its place.
/// </summary>
public sealed record VoiceMicrophone(string? Id, string? Name, string? NotFound = null)
{
    /// <summary>Windows' default, unnamed: what a listening uses when nothing could be read about the devices.</summary>
    public static VoiceMicrophone WindowsDefault { get; } = new(null, null);

    /// <summary>
    /// The chosen device when it is active now; else Windows' default, with the chosen one's name (its saved name, else its
    /// id) as <see cref="NotFound"/> when one was chosen.
    /// </summary>
    public static VoiceMicrophone Find(string? chosenId, string? chosenName, ICaptureDevices devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (!string.IsNullOrEmpty(chosenId) && devices.ActiveById(chosenId) is { } chosen)
        {
            return new VoiceMicrophone(chosen.Id, chosen.Name);
        }

        var fallback = devices.Default()?.Name;
        return string.IsNullOrEmpty(chosenId)
            ? new VoiceMicrophone(null, fallback)
            : new VoiceMicrophone(null, fallback, string.IsNullOrWhiteSpace(chosenName) ? chosenId : chosenName);
    }

    /// <summary>For the log: which device, and why that one. Nothing heard is ever logged.</summary>
    public string Described
    {
        get
        {
            var name = Name is null ? "(no name)" : $"\"{Name}\"";
            return (Id, NotFound) switch
            {
                (not null, _) => $"the chosen microphone {name}",
                (null, not null) => $"Windows' default microphone {name} in place of the chosen \"{NotFound}\", which is not connected",
                _ => $"Windows' default microphone {name}",
            };
        }
    }
}
