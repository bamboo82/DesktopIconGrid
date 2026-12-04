using System.Windows;
using DesktopIconGrid.Core.Voice;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Views;

namespace DesktopIconGrid.App.Tests;

/// <summary>0.17.0 WP3: the voice window names the microphone it listens with, and the chosen one that is not connected.</summary>
[Collection(WpfWindowsCollection.Name)]
public sealed class VoiceWindowTests(WpfThread wpf)
{
    [Fact]
    public void While_listening_it_names_the_microphone_and_a_chosen_one_that_is_not_connected()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        wpf.Invoke(() =>
        {
            var window = new VoiceWindow();
            try
            {
                // Windows' default in place of the chosen headset: both named, the second line in the warning colour.
                window.Listening("zh-TW", new VoiceMicrophone(null, "麥克風 (Realtek(R) Audio)", "Headset Microphone (USB Audio)"), () => { });
                window.UpdateLayout();
                Assert.Equal(string.Format(Strings.Voice_ListeningIn, "zh-TW"), window.DetailText.Text);
                Assert.Equal(string.Format(Strings.Voice_Microphone, "麥克風 (Realtek(R) Audio)"), window.MicrophoneText.Text);
                Assert.Equal(string.Format(Strings.Voice_MicrophoneMissing, "Headset Microphone (USB Audio)"), window.MicrophoneMissingText.Text);
                Assert.True(window.MicrophoneText.IsVisible && window.MicrophoneMissingText.IsVisible);
                Assert.Same(window.FindResource(DialogTheme.WarningBrushKey), window.MicrophoneMissingText.Foreground);
                Assert.True(window.MicrophoneText.TranslatePoint(default, window).Y > window.DetailText.TranslatePoint(default, window).Y); // under the language

                // The chosen one, connected: its name only.
                window.Listening("en-US", new VoiceMicrophone("{0.0.1.00000000}.{bbbb}", "Headset Microphone (USB Audio)"), () => { });
                Assert.Equal(string.Format(Strings.Voice_Microphone, "Headset Microphone (USB Audio)"), window.MicrophoneText.Text);
                Assert.Equal(Visibility.Visible, window.MicrophoneText.Visibility);
                Assert.Equal(Visibility.Collapsed, window.MicrophoneMissingText.Visibility);

                // Nothing to name (no default device, or none could be read): no line.
                window.Listening("en-US", VoiceMicrophone.WindowsDefault, () => { });
                Assert.Equal(Visibility.Collapsed, window.MicrophoneText.Visibility);
                Assert.Equal(Visibility.Collapsed, window.MicrophoneMissingText.Visibility);

                // A last word: the listening's lines go with it.
                window.Listening("en-US", new VoiceMicrophone(null, "Mic", "Headset"), () => { });
                window.Say(Strings.Voice_NotHeard);
                Assert.Equal(Visibility.Collapsed, window.MicrophoneText.Visibility);
                Assert.Equal(Visibility.Collapsed, window.MicrophoneMissingText.Visibility);
            }
            finally
            {
                window.CloseForGood();
            }
        });
    }
}
