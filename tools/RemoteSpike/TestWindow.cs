namespace RemoteSpike;

/// <summary>The normal window the input goes into: what arrived can be read back, so nobody has to look.</summary>
internal sealed class TestWindow : Form
{
    private readonly TextBox _box = new() { Dock = DockStyle.Top, Font = new Font("Segoe UI", 14) };
    private readonly Button _button = new() { Dock = DockStyle.Fill, Text = "RemoteSpike" };
    private int _clicks;

    private TestWindow()
    {
        Text = "RemoteSpike";
        ClientSize = new Size(420, 220);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        Controls.Add(_button);
        Controls.Add(_box);
        ActiveControl = _box;
        _button.Click += (_, _) => _clicks++;
    }

    /// <summary>Its own thread, as a program of its own has.</summary>
    public static Task<TestWindow> OpenAsync()
    {
        var opened = new TaskCompletionSource<TestWindow>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var window = new TestWindow();
            window.Shown += (_, _) => opened.TrySetResult(window);
            Application.Run(window);
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return opened.Task;
    }

    public T Ask<T>(Func<TestWindow, T> question) => Invoke(() => question(this));

    public int Clicks => _clicks;

    public string Typed => _box.Text;

    public Point ButtonOnScreen => _button.PointToScreen(new Point(_button.Width / 2, _button.Height / 2));

    public void FocusTheBox()
    {
        _box.Clear();
        _box.Focus();
    }

    public void End() => BeginInvoke(Close);
}
