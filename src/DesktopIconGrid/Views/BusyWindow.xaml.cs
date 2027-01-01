using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using DesktopIconGrid.Resources;

namespace DesktopIconGrid.Views;

/// <summary>
/// A small "working…" window with a Cancel button for an awaited operation: cancelling signals the
/// <see cref="CancellationTokenSource"/>, and the caller closes the window with <see cref="Finish"/>.
/// </summary>
public partial class BusyWindow : Window
{
    private readonly CancellationTokenSource _cancellation;
    private bool _finished;

    public BusyWindow(CancellationTokenSource cancellation)
    {
        _cancellation = cancellation;
        InitializeComponent();
        DialogTheme.Apply(this);
    }

    /// <summary>Shows the window (not modal) over <paramref name="owner"/>, which is disabled until <see cref="Finish"/>.</summary>
    public static BusyWindow Open(Window owner, string title, string message, CancellationTokenSource cancellation)
    {
        ArgumentNullException.ThrowIfNull(owner);
        var window = new BusyWindow(cancellation) { Title = title, Owner = owner };
        window.MessageText.Text = message;
        owner.IsEnabled = false;
        window.Show();
        return window;
    }

    /// <summary>
    /// Does <paramref name="work"/> on another thread before there is a bar, with a window that says so once it takes longer than a
    /// blink (review 85 L9). It cannot be cancelled.
    /// </summary>
    /// <returns>What it came to; <see langword="null"/> when Windows ended the session meanwhile, which closes the window and the app.</returns>
    public static T? Wait<T>(string title, string message, Func<T> work)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(work);
        if (Dispatcher.CurrentDispatcher.HasShutdownStarted)
        {
            return null;
        }

        var task = Task.Run(work);
        if (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(300))
        {
            using var none = new CancellationTokenSource();
            var window = new BusyWindow(none) { Title = title, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowInTaskbar = true };
            window.MessageText.Text = message;
            window.CancelButton.Visibility = Visibility.Collapsed;
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            window.Show();
            Dispatcher.PushFrame(frame);
            if (window.Dispatcher.HasShutdownStarted)
            {
                return null; // nobody waits for it now, and no window may be made any more (review 86 S13)
            }

            window.Finish();
        }

        return task.GetAwaiter().GetResult();
    }

    /// <summary>Closes the window and re-enables the owner.</summary>
    public void Finish()
    {
        if (_finished)
        {
            return;
        }

        _finished = true;
        if (Owner is { } owner)
        {
            owner.IsEnabled = true;
        }

        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        MessageText.Text = Strings.Common_Cancelling;
        _cancellation.Cancel();
    }

    private void Window_Closing(object sender, CancelEventArgs e)
    {
        if (!_finished)
        {
            // Closing with Esc or the title bar is a cancel; the caller closes the window when the work ends.
            e.Cancel = true;
            if (CancelButton.Visibility != Visibility.Visible)
            {
                return;
            }

            Cancel_Click(sender, new RoutedEventArgs());
        }
    }
}
