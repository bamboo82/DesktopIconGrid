using System.Windows;
using System.Windows.Controls;

namespace PluginSpike;

/// <summary>Started without arguments: a window that runs the check and shows its lines, to be copied from it.</summary>
internal static class CheckWindow
{
    public static int Show()
    {
        var text = new TextBox { IsReadOnly = true, AcceptsReturn = true, FontFamily = new("Consolas"), TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new(8) };
        var window = new Window { Title = "PluginSpike", Width = 1000, Height = 640, Content = text };
        window.Loaded += (_, _) => new Thread(() => new Check(line => window.Dispatcher.Invoke(() => text.AppendText(line + Environment.NewLine))).Run([])) { IsBackground = true }.Start();
        return new Application().Run(window);
    }
}
