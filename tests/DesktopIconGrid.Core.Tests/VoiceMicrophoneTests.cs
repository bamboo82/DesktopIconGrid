using DesktopIconGrid.Core.Voice;

namespace DesktopIconGrid.Core.Tests;

/// <summary>0.17.0 WP3: which microphone a listening uses, found before the window says it is listening.</summary>
public class VoiceMicrophoneTests
{
    /// <summary>Windows' devices as a test says they are.</summary>
    internal sealed class FakeDevices(CaptureDevice? windowsDefault, params CaptureDevice[] active) : ICaptureDevices
    {
        public CaptureDevice? Default() => windowsDefault;

        public IReadOnlyList<CaptureDevice> Active() => active;

        public CaptureDevice? ActiveById(string id) => active.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly CaptureDevice Realtek = new("{0.0.1.00000000}.{aaaa}", "麥克風 (Realtek(R) Audio)");
    private static readonly CaptureDevice Headset = new("{0.0.1.00000000}.{bbbb}", "Headset Microphone (USB Audio)");

    [Fact]
    public void None_chosen_is_Windows_default_with_its_name()
    {
        var microphone = VoiceMicrophone.Find(null, null, new FakeDevices(Realtek, Realtek, Headset));
        Assert.Equal(new VoiceMicrophone(null, Realtek.Name), microphone);
        Assert.Equal($"Windows' default microphone \"{Realtek.Name}\"", microphone.Described);

        Assert.Equal(new VoiceMicrophone(null, null), VoiceMicrophone.Find(string.Empty, "ignored", new FakeDevices(null)));
        Assert.Equal("Windows' default microphone (no name)", VoiceMicrophone.WindowsDefault.Described);
    }

    [Fact]
    public void The_chosen_one_when_it_is_active()
    {
        var microphone = VoiceMicrophone.Find(Headset.Id.ToUpperInvariant(), "an old name", new FakeDevices(Realtek, Realtek, Headset));
        Assert.Equal(new VoiceMicrophone(Headset.Id, Headset.Name), microphone); // the name Windows has now
        Assert.Equal($"the chosen microphone \"{Headset.Name}\"", microphone.Described);
    }

    [Fact]
    public void A_chosen_one_that_is_not_connected_gives_way_to_Windows_default_and_is_named()
    {
        var microphone = VoiceMicrophone.Find(Headset.Id, Headset.Name, new FakeDevices(Realtek, Realtek));
        Assert.Equal(new VoiceMicrophone(null, Realtek.Name, Headset.Name), microphone);
        Assert.Equal(
            $"Windows' default microphone \"{Realtek.Name}\" in place of the chosen \"{Headset.Name}\", which is not connected",
            microphone.Described);

        // Without a saved name, its id stands for it; with no device at all, the default has no name.
        Assert.Equal(new VoiceMicrophone(null, null, Headset.Id), VoiceMicrophone.Find(Headset.Id, " ", new FakeDevices(null)));
    }
}
