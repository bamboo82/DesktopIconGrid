using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core.Plugins;
using DesktopIconGrid.Core.SpecialIcons;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Views;

/// <summary>
/// 核准插件 (0.21.0 plan 56): asks whether a plugin may run on this PC, with everything the approval covers. As in
/// <see cref="CommandApprovalWindow"/> 取消 is the default, and 核准 waits until the list of files was seen to its end; Enter never approves.
/// </summary>
public partial class PluginApprovalWindow : Window
{
    private const double LeastList = 110;

    /// <summary>How long a list that needs no scrolling is to be seen first (design 56).</summary>
    internal static TimeSpan ShortListTime { get; set; } = TimeSpan.FromSeconds(2);

    private readonly DispatcherTimer _wait = new() { Interval = ShortListTime };
    private bool _isWaitOver;

    public PluginApprovalWindow(PluginToApprove question)
    {
        ArgumentNullException.ThrowIfNull(question);
        InitializeComponent();
        DialogTheme.Apply(this);
        WorkAreaFit.Attach(this);
        var culture = CultureInfo.CurrentUICulture;
        var manifest = question.Manifest;
        var name = manifest.Name.For(culture);
        NameText.Text = name;
        LetterText.Text = StringInfo.GetNextTextElement(name).ToUpper(CultureInfo.CurrentCulture); // its own picture is not looked at before the approval
        LetterBox.Background = PluginsViewModel.BrushOf(manifest.Id);
        VersionText.Text = question.Before is not { } before || before == manifest.Version ? string.Format(question.Before is null ? Strings.Plugins_Version : Strings.Plugins_SameVersion, manifest.Version)
            : string.Format(before < manifest.Version ? Strings.Plugins_UpdateVersions : Strings.Plugins_OlderVersions, before, manifest.Version);
        AuthorText.Text = $"{Strings.Plugins_FactAuthor}: {string.Format(Strings.Plugins_SaysItself, manifest.Author)}";
        WarningRest.Text = Strings.Plugins_WarningRest;
        IdText.Text = manifest.Id;
        FromLabel.Text = question.IsFolder ? Strings.Plugins_FactFolder : Strings.Plugins_FactFrom;
        FromText.Text = Mended(question.From);
        FolderNote.Visibility = question.IsFolder ? Visibility.Visible : Visibility.Collapsed;
        SourceNote.Text = question.Note ?? string.Empty;
        SourceNote.Visibility = question.Note is null ? Visibility.Collapsed : Visibility.Visible;
        HashLabel.Visibility = HashPart.Visibility = question.IsFolder ? Visibility.Collapsed : Visibility.Visible;
        HashText.Text = question.Hash is { } hash ? PluginsViewModel.GroupsOf(hash) : string.Empty;
        UsesText.Text = PluginsViewModel.UsesText(manifest);
        foreach (var kind in manifest.Tiles)
        {
            var line = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4), Text = $"{kind.Name.For(culture)} – {(kind.Acts ? Strings.Plugins_KindActs : Strings.Plugins_KindShows)}" };
            if (kind.Acts)
            {
                line.SetResourceReference(TextBlock.ForegroundProperty, DialogTheme.WarningBrushKey);
            }

            KindList.Children.Add(line);
        }

        var here = question.Files.Where(file => file.Change != PluginFileChange.Gone).ToList();
        var changed = question.Files.Count(file => file.Change != PluginFileChange.None);
        FilesText.Text = string.Format(Strings.Plugins_Files, here.Count, PluginsViewModel.SizeText(here.Sum(file => file.Size)))
            + (question.Before is null ? string.Empty : " " + string.Format(Strings.Plugins_FilesChanged, changed, question.Before));
        FileList.Text = string.Join(Environment.NewLine, question.Files.Select(file => $"{MarkOf(file.Change)}{Mended(file.Path)}{(file.Change == PluginFileChange.Gone ? string.Empty : $"  {PluginsViewModel.SizeText(file.Size)}")}"));
        AutomationProperties.SetName(FileList, FilesText.Text);

        FileList.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) => UpdateApprovable()));
        Body.ScrollChanged += (_, _) => UpdateApprovable();
        Body.SizeChanged += (_, _) => FitList();
        _wait.Tick += (_, _) =>
        {
            _wait.Stop();
            _isWaitOver = true;
            UpdateApprovable();
        };
        Loaded += (_, _) =>
        {
            FitList();
            _wait.Start();
        };
        Closed += (_, _) => _wait.Stop();

        static string MarkOf(PluginFileChange change) => change switch
        {
            PluginFileChange.New => $"[{Strings.Plugins_FileNew}] ",
            PluginFileChange.Changed => $"[{Strings.Plugins_FileChanged}] ",
            PluginFileChange.Gone => $"[{Strings.Plugins_FileGone}] ",
            _ => string.Empty,
        };
    }

    private static string Mended(string text) => ShowableText.Mend(text, "\uFFFD");

    /// <summary>The list takes what the other parts leave of the window, and never less than a few lines; then the body scrolls.</summary>
    private void FitList()
    {
        if (!IsLoaded)
        {
            return;
        }

        var others = Parts.DesiredSize.Height - FileList.DesiredSize.Height;
        FileList.Height = Math.Max(LeastList, Body.ViewportHeight - others);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, UpdateApprovable);
    }

    private void UpdateApprovable()
    {
        if (ApproveButton.IsEnabled || !FileList.IsLoaded || FileList.ViewportHeight <= 0)
        {
            return;
        }

        var isShort = FileList.ExtentHeight <= FileList.ViewportHeight + 1;
        var isAtEnd = FileList.VerticalOffset + FileList.ViewportHeight >= FileList.ExtentHeight - 1;
        var bottom = FileList.TransformToAncestor(Body).Transform(new Point(0, FileList.ActualHeight)).Y;
        var isInView = bottom <= Body.ActualHeight + 1;
        ApproveButton.IsEnabled = isAtEnd && isInView && (!isShort || _isWaitOver);
        ScrollHint.Visibility = ApproveButton.IsEnabled || (isShort && isInView) ? Visibility.Hidden : Visibility.Visible; // its room stays, so nothing moves under the pointer
    }

    private void Approve_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
