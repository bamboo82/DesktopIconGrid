using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Models;
using DesktopIconGrid.Core.SpecialItems;
using DesktopIconGrid.Resources;
using DesktopIconGrid.Services;
using DesktopIconGrid.SpecialIcons;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Views;

/// <summary>
/// A flowing grid of icons bound to an <see cref="ItemListViewModel"/>. Used for the bar itself and for
/// group popups. Handles clicks, keyboard shortcuts, drag-to-reorder, drops from Explorer and context menus.
/// </summary>
/// <remarks>
/// Drop rules for files from Explorer: a <b>right</b>-button drag always places shortcuts at the drop position
/// (into a group when dropped on one). A <b>left</b>-button drag dropped on a shortcut opens the files with that
/// shortcut's program; dropped on a group it moves them in; dropped on empty space it places shortcuts.
/// </remarks>
public partial class IconGridControl : UserControl
{
    private static readonly TimeSpan HoldDelay = TimeSpan.FromMilliseconds(300);

    private Point _dragStart;
    private ItemViewModel? _dragCandidate;
    private Button? _dragButton;
    private ItemViewModel? _hoveredItem;
    private DragDropKeyStates _lastDragButtons;
    private readonly DispatcherTimer _holdTimer;
    private ItemViewModel? _holdCandidate;
    private ItemViewModel? _holdActive;
    private bool _suppressNextClick;

    public IconGridControl()
    {
        InitializeComponent();
        _holdTimer = new DispatcherTimer(HoldDelay, DispatcherPriority.Input, OnHoldTimerTick, Dispatcher);
        _holdTimer.Stop();
        AddHandler(PreviewMouseWheelEvent, new MouseWheelEventHandler(Bar_PreviewMouseWheel), handledEventsToo: true);
    }

    private ItemListViewModel? List => DataContext as ItemListViewModel;

    public static readonly DependencyProperty OpensGroupsInPlaceProperty = DependencyProperty.Register(
        nameof(OpensGroupsInPlace), typeof(bool), typeof(IconGridControl), new PropertyMetadata(false));

    /// <summary>
    /// A click on a group raises <see cref="GroupOpening"/> instead of opening the bar's group popup, so a host with a
    /// window of its own (the Show-at-pointer window) can show the group's icons in place.
    /// </summary>
    public bool OpensGroupsInPlace
    {
        get => (bool)GetValue(OpensGroupsInPlaceProperty);
        set => SetValue(OpensGroupsInPlaceProperty, value);
    }

    /// <summary>A group was clicked while <see cref="OpensGroupsInPlace"/> is set.</summary>
    public event EventHandler<ItemViewModel>? GroupOpening;

    /// <summary>The panel the items are laid out in; made from the template on the first measure.</summary>
    internal FlowPanel? LayoutPanel
    {
        get
        {
            var queue = new Queue<DependencyObject>();
            queue.Enqueue(ItemsHost);
            while (queue.Count > 0)
            {
                var next = queue.Dequeue();
                if (next is FlowPanel panel)
                {
                    return panel;
                }

                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(next); i++)
                {
                    queue.Enqueue(VisualTreeHelper.GetChild(next, i));
                }
            }

            return null;
        }
    }

    internal enum DropAction
    {
        None,
        Insert,
        IntoGroup,
        OpenWith,
    }

    internal readonly record struct DropTarget(DragDropEffects Effects, DropAction Action, int Index, ItemViewModel? Item)
    {
        public static readonly DropTarget None = new(DragDropEffects.None, DropAction.None, 0, null);
    }

    // ----- activation -----------------------------------------------------------------------------

    private static ItemViewModel? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ItemViewModel;

    private void Item_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressNextClick)
        {
            _suppressNextClick = false;
            e.Handled = true;
            return;
        }

        if (ItemOf(sender) is not { } item || List is null)
        {
            return;
        }

        if (item.IsGroup && OpensGroupsInPlace)
        {
            GroupOpening?.Invoke(this, item);
            e.Handled = true;
            return;
        }

        var fromMouse = !IsKeyboardActivation(InputManager.Current.MostRecentInputDevice);
        if (fromMouse && !item.IsGroup && !item.IsSpecial && List.Root.DoubleClickToLaunch)
        {
            return; // handled by MouseDoubleClick in that mode; groups and special icons always act on one click
        }

        List.Root.Activate(item, sender, CurrentModifiers());
        e.Handled = true;
    }

    private void Item_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || ItemOf(sender) is not { IsGroup: false, IsSpecial: false } item || List is null)
        {
            return;
        }

        if (List.Root.DoubleClickToLaunch)
        {
            List.Root.Activate(item, sender, CurrentModifiers());
            e.Handled = true;
        }
    }

    /// <summary>A middle click on a shortcut starts another instance, whatever the click mode (as on the taskbar).</summary>
    private void Item_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || ItemOf(sender) is not { IsShortcut: true } item || List is null)
        {
            return;
        }

        List.Root.Activate(item, sender, CurrentModifiers() | ActivationModifiers.NewInstance);
        e.Handled = true;
    }

    /// <summary>
    /// Enter or Space on a focused icon must launch in both click modes, while a mouse click in double-click mode
    /// waits for the second click; the device that produced the Click event tells them apart.
    /// </summary>
    internal static bool IsKeyboardActivation(InputDevice? mostRecent) => mostRecent is KeyboardDevice;

    /// <summary>
    /// The modifier keys of a hotkey still held, which a click leaves out (0.15.0 WP2: while the key held to show the bar
    /// at the pointer is down, a click there is a plain click); the bar window sets it.
    /// </summary>
    internal static Func<ModifierKeys> HeldHotkeyModifiers { get; set; } = () => ModifierKeys.None;

    /// <summary>The modifier keys held now, as the launcher's activation flags, less those of a hotkey still held.</summary>
    internal static ActivationModifiers CurrentModifiers()
    {
        var modifiers = ActivationModifiers.None;
        var keys = Keyboard.Modifiers & ~HeldHotkeyModifiers();
        if (keys.HasFlag(ModifierKeys.Control))
        {
            modifiers |= ActivationModifiers.Control;
        }

        if (keys.HasFlag(ModifierKeys.Shift))
        {
            modifiers |= ActivationModifiers.Shift;
        }

        if (keys.HasFlag(ModifierKeys.Alt))
        {
            modifiers |= ActivationModifiers.Alt;
        }

        return modifiers;
    }

    private readonly Core.SpecialIcons.WheelGesture _wheel = new();

    /// <summary>
    /// Every wheel event on the bar, before the icon under the pointer gets it: one that is not over a tile taking the
    /// wheel scrolls the bar and ends a tile's gesture (review 27 G1).
    /// </summary>
    private void Bar_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!TakesWheel(ItemAt(e.OriginalSource as DependencyObject)))
        {
            _wheel.Elsewhere(DateTime.UtcNow);
        }
    }

    /// <summary>
    /// The icon an element belongs to: the first one up from it whose data is an icon. The element itself is not enough:
    /// a gauge's drawing has the gauge as its data (review 27 F1, which kept the wheel from ever reaching the volume
    /// tile), and a run of text is no visual, so the walk takes the logical parent where there is no visual one. It stops
    /// at a grid of icons, so a group's popup does not count as the group's icon.
    /// </summary>
    internal static ItemViewModel? ItemAt(DependencyObject? element)
    {
        for (var node = element; node is not null and not IconGridControl; node = ParentOf(node))
        {
            if (node is FrameworkElement { DataContext: ItemViewModel item })
            {
                return item;
            }

            if (node is FrameworkContentElement { DataContext: ItemViewModel content })
            {
                return content;
            }
        }

        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject node) =>
        (node is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(node) : null) ?? LogicalTreeHelper.GetParent(node);

    /// <summary>A special icon that uses the wheel (the volume tile); asking with 0 notches changes nothing.</summary>
    private static bool TakesWheel(ItemViewModel? item) => item is { Model: SpecialIconItem special } && item.SpecialHandler.Wheel(special, 0);

    /// <summary>
    /// The wheel over a special icon that uses it (the volume tile), in whole notches and only for a gesture that began
    /// on it (<see cref="Core.SpecialIcons.WheelGesture"/>); otherwise the bar scrolls as usual.
    /// </summary>
    private void Item_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var now = DateTime.UtcNow;
        if (e.Delta == 0 || ItemOf(sender) is not { Model: SpecialIconItem special } item || !TakesWheel(item))
        {
            _wheel.Elsewhere(now); // also for a group's popup, which is outside the bar's own tree
            return;
        }

        if (_wheel.OverTile(item.Id, e.Delta, now) is not { } notches)
        {
            return; // a scroll that began elsewhere on the bar goes on scrolling it
        }

        e.Handled = true;
        if (notches != 0)
        {
            item.SpecialHandler.Wheel(special, notches);
        }
    }

    /// <summary>The pointer left an icon: the rest of a notch over it is dropped.</summary>
    private void Item_MouseLeave(object sender, MouseEventArgs e)
    {
        if (ItemOf(sender) is { } item)
        {
            _wheel.Left(item.Id);
        }
    }

    private void Item_KeyDown(object sender, KeyEventArgs e)
    {
        if (ItemOf(sender) is not { } item)
        {
            return;
        }

        if (e.Key == Key.V && HotkeyGesture.HeldModifiers() == ModifierKeys.Control && item.Root.PasteOnto(item))
        {
            e.Handled = true; // a bucket uploads what the clipboard holds
            return;
        }

        // The settings' keys (WindowKeyMap): Delete and F2 unless changed there.
        switch (item.Root.Keys.ActionFor(e.Key == Key.System ? e.SystemKey : e.Key, HotkeyGesture.HeldModifiers()))
        {
            case WindowKeyAction.Remove:
                item.RemoveCommand.Execute(null);
                e.Handled = true;
                break;
            case WindowKeyAction.Properties:
                item.PropertiesCommand.Execute(null);
                e.Handled = true;
                break;
        }
    }

    // ----- drag source ----------------------------------------------------------------------------

    private void Item_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _suppressNextClick = false;
        _dragStart = e.GetPosition(this);
        _dragCandidate = ItemOf(sender);
        _dragButton = sender as Button;

        // Press-and-hold icons (e.g. the Sound Replayer) start their hold after a short delay.
        _holdCandidate = _dragCandidate is { Model: SpecialIconItem special } candidate && candidate.SpecialHandler.SupportsPressAndHold(special)
            ? candidate
            : null;
        _holdTimer.Stop();
        if (_holdCandidate is not null)
        {
            _holdTimer.Start();
        }
    }

    private void Item_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _dragCandidate = null;
        _dragButton = null;
        _holdTimer.Stop();
        _holdCandidate = null;

        if (_holdActive is { Model: SpecialIconItem special } active)
        {
            _holdActive = null;
            _suppressNextClick = true; // the release ends the hold; it is not a click
            active.SpecialHandler.HoldEnded(special);
        }
    }

    private void OnHoldTimerTick(object? sender, EventArgs e)
    {
        _holdTimer.Stop();
        var candidate = _holdCandidate;
        _holdCandidate = null;
        if (candidate is not { Model: SpecialIconItem special } || Mouse.LeftButton != MouseButtonState.Pressed || !ReferenceEquals(_dragCandidate, candidate))
        {
            return;
        }

        _dragCandidate = null; // holding, not dragging
        _dragButton = null;
        if (candidate.SpecialHandler.HoldStarted(special))
        {
            _holdActive = candidate;
        }
    }

    /// <summary>A dialog, Alt+Tab or another window can take the capture mid-press; end any hold so the grid never gets stuck.</summary>
    private void Item_LostMouseCapture(object sender, MouseEventArgs e)
    {
        _holdTimer.Stop();
        _holdCandidate = null;
        _dragCandidate = null;
        _dragButton = null;
        if (_holdActive is { Model: SpecialIconItem special } active)
        {
            _holdActive = null;
            active.SpecialHandler.HoldEnded(special);
        }
    }

    private void Item_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_holdActive is not null)
        {
            return; // a hold is in progress; moving does not start a drag
        }

        if (_dragCandidate is null || _dragButton is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var delta = e.GetPosition(this) - _dragStart;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var item = _dragCandidate;
        var button = _dragButton;
        _dragCandidate = null;
        _dragButton = null;
        _holdTimer.Stop();
        _holdCandidate = null;
        if (!MayMove(item))
        {
            button.ReleaseMouseCapture(); // as a drag would: the release that follows is no click
            return;
        }

        var data = new DataObject(DragState.ItemFormat, item.Id.ToString());
        DragState.Current = item;
        try
        {
            button.ReleaseMouseCapture();
            DragDrop.DoDragDrop(button, data, DragDropEffects.Move);
        }
        finally
        {
            DragState.Current = null;
            ClearDropFeedback();
        }
    }

    /// <summary>
    /// Whether <paramref name="item"/> may be dragged now: not while the grid is locked (0.15.0 WP1), whatever it is (an
    /// icon, a group, a special icon, any separator) and wherever it is (the bar, a group, the window at the pointer). A
    /// refusal is told to the bar, whose first one in a run says so in the notice row.
    /// </summary>
    internal static bool MayMove(ItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!item.Root.LockGrid)
        {
            return true;
        }

        item.Root.RefuseMove();
        return false;
    }

    // ----- drop target ----------------------------------------------------------------------------

    private void Surface_DragOver(object sender, DragEventArgs e)
    {
        var target = ResolveDropTarget(e);
        e.Effects = target.Effects;
        ShowDropFeedback(target);
        e.Handled = true;
    }

    private void Surface_DragLeave(object sender, DragEventArgs e)
    {
        ClearDropFeedback();
    }

    private void Surface_Drop(object sender, DragEventArgs e)
    {
        var target = ResolveDropTarget(e);
        ClearDropFeedback();
        _lastDragButtons = DragDropKeyStates.None;
        e.Handled = true;

        if (target.Action == DropAction.None || List is null)
        {
            return;
        }

        // Read the data now, but act after the OLE drop call has returned: dialogs opened from inside the
        // Drop callback would keep Explorer (the drag source) frozen until they are dismissed.
        var list = List;
        Guid? draggedId = e.Data.GetDataPresent(DragState.ItemFormat)
            && Guid.TryParse(e.Data.GetData(DragState.ItemFormat) as string, out var id)
            ? id
            : null;
        if (draggedId is null && target is { Action: DropAction.OpenWith, Item: { AcceptsDroppedText: true } taker } && !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            // A plugin's tile gets a text or a link as the text it is, not as a file to open (0.21.0 plan 56).
            if (GetDroppedText(e.Data) is { } text)
            {
                Dispatcher.BeginInvoke(DispatcherPriority.Input, () => list.Root.DropText(taker, text));
            }

            return;
        }

        var paths = draggedId is null ? GetDroppedPaths(e.Data) : [];

        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => CompleteDrop(list, target, draggedId, paths));
    }

    /// <summary>
    /// Acts on a drop once the OLE call has returned: moves one of the bar's items (<paramref name="draggedId"/>), unless
    /// the grid was locked since the drag began (0.15.0 WP1), or adds <paramref name="paths"/>, or opens them with an icon.
    /// </summary>
    internal static void CompleteDrop(ItemListViewModel list, DropTarget target, Guid? draggedId, IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(paths);
        var root = list.Root;
        if (draggedId is { } id)
        {
            if (root.LockGrid)
            {
                return;
            }

            if (target.Action == DropAction.IntoGroup && target.Item is not null)
            {
                root.MoveIntoGroup(id, target.Item);
            }
            else
            {
                root.MoveItem(id, list, target.Index);
            }

            return;
        }

        if (paths.Count == 0)
        {
            return;
        }

        switch (target.Action)
        {
            case DropAction.OpenWith when target.Item is not null:
                root.OpenWith(target.Item, paths);
                break;
            case DropAction.IntoGroup when target.Item?.Children is { } groupList:
                root.AddPaths(paths, groupList, int.MaxValue);
                break;
            default:
                root.AddPaths(paths, list, target.Index);
                break;
        }
    }

    private DropTarget ResolveDropTarget(DragEventArgs e)
    {
        if (List is null)
        {
            return DropTarget.None;
        }

        var isInternal = e.Data.GetDataPresent(DragState.ItemFormat);
        var isExternal = !isInternal && (e.Data.GetDataPresent(DataFormats.FileDrop) || TryGetLink(e.Data, out _));
        var isText = !isInternal && !isExternal && e.Data.GetDataPresent(DataFormats.UnicodeText); // only for a tile that takes one
        if ((!isInternal && !isExternal && !isText) || (isInternal && List.Root.LockGrid))
        {
            return DropTarget.None; // a locked grid (0.15.0 WP1) takes no item of the bar's, from any of its windows
        }

        var dragged = isInternal ? DragState.Current : null;
        if (isInternal && dragged is null)
        {
            return DropTarget.None;
        }

        // Which button drives the drag. At drop time the buttons may already read as released, so remember them.
        var buttons = e.KeyStates & (DragDropKeyStates.LeftMouseButton | DragDropKeyStates.RightMouseButton);
        if (buttons != DragDropKeyStates.None)
        {
            _lastDragButtons = buttons;
        }
        else
        {
            buttons = _lastDragButtons;
        }

        var rightButton = buttons.HasFlag(DragDropKeyStates.RightMouseButton);
        var (index, over) = HitTest(e.GetPosition(ItemsHost), dragged);

        if (isInternal)
        {
            if (over is { IsGroup: true } && dragged is { IsGroup: false })
            {
                return new DropTarget(DragDropEffects.Move, DropAction.IntoGroup, index, over);
            }

            if (dragged is { IsGroup: true } && !List.IsRoot)
            {
                return DropTarget.None; // groups cannot be nested
            }

            return new DropTarget(DragDropEffects.Move, DropAction.Insert, index, null);
        }

        if (isText)
        {
            return !rightButton && over is { AcceptsDroppedText: true } ? new DropTarget(DragDropEffects.Copy, DropAction.OpenWith, index, over) : DropTarget.None;
        }

        if (over is { IsGroup: true })
        {
            return new DropTarget(DragDropEffects.Copy, DropAction.IntoGroup, index, over);
        }

        // A link is no file: a plugin's tile has it as the text it is, or not at all.
        var isLink = isExternal && !e.Data.GetDataPresent(DataFormats.FileDrop);
        if (!rightButton && over is not null && (isLink && over.PluginLook is not null ? over.AcceptsDroppedText : over.AcceptsDroppedFiles))
        {
            return new DropTarget(DragDropEffects.Copy, DropAction.OpenWith, index, over);
        }

        return new DropTarget(DragDropEffects.Copy, DropAction.Insert, index, null);
    }

    /// <summary>
    /// Maps a point to the index to insert before (reading order) and, when the point is over the middle of an
    /// icon, that icon.
    /// </summary>
    private (int Index, ItemViewModel? Over) HitTest(Point position, ItemViewModel? dragged)
    {
        var count = ItemsHost.Items.Count;
        var insertIndex = count;

        for (var i = 0; i < count; i++)
        {
            if (ContainerAt(i) is not { } container)
            {
                continue;
            }

            var bounds = container.TransformToAncestor(ItemsHost).TransformBounds(new Rect(container.RenderSize));
            if (position.Y < bounds.Top)
            {
                insertIndex = i;
                break;
            }

            if (position.Y > bounds.Bottom)
            {
                insertIndex = i + 1;
                continue;
            }

            if (LiesAcross(i))
            {
                // A row line lies across the panel: its upper half is before it (the end of the row above), its lower half
                // after it (the start of the row under it). Nothing is dropped into it.
                return (position.Y < bounds.Top + bounds.Height / 2 ? i : i + 1, null);
            }

            if (position.X < bounds.Left)
            {
                insertIndex = i;
                break;
            }

            if (position.X > bounds.Right)
            {
                insertIndex = i + 1;
                continue;
            }

            ItemViewModel? over = null;
            if (ItemsHost.Items[i] is ItemViewModel item && !ReferenceEquals(item, dragged))
            {
                var zone = bounds.Width * 0.25;
                if (position.X >= bounds.Left + zone && position.X <= bounds.Right - zone)
                {
                    over = item;
                }
            }

            insertIndex = position.X < bounds.Left + bounds.Width / 2 ? i : i + 1;
            return (insertIndex, over);
        }

        return (insertIndex, null);
    }

    private FrameworkElement? ContainerAt(int index) =>
        ItemsHost.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;

    /// <summary>Whether the item at <paramref name="index"/> ends the row before it: a row line or a row-start line (0.14.0).</summary>
    private bool StartsRow(int index) => ItemsHost.Items[index] is ItemViewModel { Slot: FlowSlot.Row or FlowSlot.RowHead };

    /// <summary>Whether the item at <paramref name="index"/> is a row line, which lies across the panel (0.14.0).</summary>
    private bool LiesAcross(int index) => ItemsHost.Items[index] is ItemViewModel { Slot: FlowSlot.Row };

    private void ShowDropFeedback(DropTarget target)
    {
        if (target.Action == DropAction.None)
        {
            ClearDropFeedback();
            return;
        }

        if (target.Action is DropAction.IntoGroup or DropAction.OpenWith)
        {
            SetHoveredItem(target.Item);
            DropIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        SetHoveredItem(null);

        var count = ItemsHost.Items.Count;
        Rect anchor;
        var after = false;
        if (count == 0)
        {
            anchor = new Rect(ItemsHost.TranslatePoint(new Point(), Overlay), new Size(0, List?.Root.CellHeight ?? 48));
        }
        else
        {
            var index = Math.Min(target.Index, count - 1);
            after = target.Index >= count;
            if (!after && index > 0 && StartsRow(index) && !LiesAcross(index - 1))
            {
                // A row line or a row-start line ends the row before it, so what is dropped before it goes at the end of
                // that row: the marker is drawn there, after the item before it.
                index--;
                after = true;
            }

            if (ContainerAt(index) is not { } container)
            {
                DropIndicator.Visibility = Visibility.Collapsed;
                return;
            }

            anchor = container.TransformToVisual(Overlay).TransformBounds(new Rect(container.RenderSize));
            if (after && LiesAcross(index))
            {
                // After a row line the item starts the row under it, at its left.
                anchor = new Rect(anchor.Left, anchor.Bottom, 0, List?.Root.CellHeight ?? 48);
                after = false;
            }
        }

        Canvas.SetLeft(DropIndicator, after ? anchor.Right - 1 : anchor.Left - 2);
        Canvas.SetTop(DropIndicator, anchor.Top + 2);
        DropIndicator.Height = Math.Max(8, anchor.Height - 4);
        DropIndicator.Visibility = Visibility.Visible;
    }

    private void ClearDropFeedback()
    {
        DropIndicator.Visibility = Visibility.Collapsed;
        SetHoveredItem(null);
    }

    private void SetHoveredItem(ItemViewModel? item)
    {
        if (ReferenceEquals(_hoveredItem, item))
        {
            return;
        }

        if (_hoveredItem is not null)
        {
            _hoveredItem.IsDropTarget = false;
        }

        _hoveredItem = item;
        if (_hoveredItem is not null)
        {
            _hoveredItem.IsDropTarget = true;
        }
    }

    private static IReadOnlyList<string> GetDroppedPaths(IDataObject data)
    {
        if (data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] files)
        {
            return files.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        }

        return TryGetLink(data, out var link) ? [link] : [];
    }

    /// <summary>The text as it was dropped; a link's address where the data has no text.</summary>
    private static string? GetDroppedText(IDataObject data)
    {
        try
        {
            if (data.GetData(DataFormats.UnicodeText) is string { Length: > 0 } text)
            {
                return text;
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            // The program it came from gives it no more.
        }

        return TryGetLink(data, out var link) ? link : null;
    }

    private static bool TryGetLink(IDataObject data, out string link)
    {
        link = string.Empty;
        foreach (var format in new[] { "UniformResourceLocatorW", "UniformResourceLocator", DataFormats.UnicodeText, DataFormats.Text })
        {
            if (!data.GetDataPresent(format))
            {
                continue;
            }

            string? text;
            try
            {
                text = data.GetData(format) switch
                {
                    string s => s,
                    MemoryStream stream => ReadUrlStream(stream, format.EndsWith('W')),
                    _ => null,
                };
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException)
            {
                continue;
            }

            text = text?.Trim();
            if (!string.IsNullOrEmpty(text) && !text.Contains('\n') && LaunchPlanner.IsUri(text))
            {
                link = text;
                return true;
            }
        }

        return false;
    }

    private static string ReadUrlStream(MemoryStream stream, bool unicode)
    {
        var bytes = stream.ToArray();
        var text = unicode ? Encoding.Unicode.GetString(bytes) : Encoding.Default.GetString(bytes);
        return text.TrimEnd('\0');
    }

    // ----- context menus --------------------------------------------------------------------------

    private void SurfaceMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu && List is { } list)
        {
            PopulateWindowsItems(menu, definition => list.Root.AddSpecialItem(definition, list, int.MaxValue));
            PopulateSpecialIcons(menu, handler => list.Root.AddSpecialIcon(handler, list, int.MaxValue));
        }
    }

    private void ItemMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (sender is ContextMenu menu && menu.DataContext is ItemViewModel item)
        {
            PopulateWindowsItems(menu, definition => item.Root.AddSpecialItemAfter(definition, item));
            PopulateSpecialIcons(menu, handler => item.Root.AddSpecialIconAfter(handler, item));
            PopulateSpecialActions(menu, item);
            PopulateColorTags(menu, item);
            PopulateWorkspaces(menu, item);
        }
    }

    // ----- separators and colour tags ------------------------------------------------------------

    /// <summary>"Add separator ▸" on an icon: the separator goes right after it.</summary>
    private void AddSeparatorAfter_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string kind, DataContext: ItemViewModel item })
        {
            item.Root.AddSeparatorAfter(item, kind);
        }
    }

    /// <summary>"Add separator ▸" on empty space: the separator goes at the end.</summary>
    private void AddSeparator_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string kind } && List is { } list)
        {
            list.Root.AddSeparator(list, int.MaxValue, kind);
        }
    }

    private void SeparatorKind_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string kind, DataContext: ItemViewModel item })
        {
            item.Root.SetSeparatorKind(item, kind);
        }
    }

    /// <summary>"Text…" on a row line (0.14.0): its caption.</summary>
    private void SeparatorText_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: ItemViewModel item })
        {
            item.Root.EditSeparatorText(item);
        }
    }

    /// <summary>文字外觀… in a widget's menu (0.15.0 WP7b).</summary>
    private void TextLook_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: ItemViewModel item })
        {
            item.Root.EditTextLook(item);
        }
    }

    /// <summary>
    /// A double-click on a separator with a caption (a row line or a label) asks for its text, as the Properties key does
    /// (0.14.0); on the other kinds it does nothing, as before.
    /// </summary>
    private void Separator_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || ItemOf(sender) is not { } item || !(item.IsRowLineSeparator || item.IsLabelSeparator))
        {
            return;
        }

        _dragCandidate = null; // the question takes the button's release: no drag may start from this press
        _dragButton = null;
        item.Root.EditItem(item);
        e.Handled = true;
    }

    /// <summary>"Workspaces ▸": the bar's workspaces with this shortcut's ticked, and "New workspace…".</summary>
    private static void PopulateWorkspaces(ContextMenu menu, ItemViewModel item)
    {
        var host = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "workspaces"));
        if (host is null || !item.IsShortcut)
        {
            return;
        }

        host.Items.Clear();
        foreach (var name in item.Root.WorkspaceNames.Where(name => !Core.Launching.Workspaces.Same(name, Core.Launching.Workspaces.MultiLaunch)))
        {
            var entry = new MenuItem { Header = name.Replace("_", "__", StringComparison.Ordinal), IsChecked = item.Root.IsInWorkspace(item, name) };
            var workspace = name;
            entry.Click += (_, _) => item.Root.ToggleWorkspace(item, workspace);
            host.Items.Add(entry);
        }

        if (host.Items.Count > 0)
        {
            host.Items.Add(new Separator());
        }

        var add = new MenuItem { Header = Strings.Workspace_NewMenu };
        add.Click += (_, _) => item.Root.AddToNewWorkspace(item);
        host.Items.Add(add);
    }

    /// <summary>"Colour tag ▸": one entry per colour with its swatch, the current one checked, and None.</summary>
    private static void PopulateColorTags(ContextMenu menu, ItemViewModel item)
    {
        var host = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "color-tags"));
        if (host is null)
        {
            return;
        }

        host.Items.Clear();
        host.IsEnabled = !item.IsUnknown;
        foreach (var tag in ColorTags.All)
        {
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new System.Windows.Shapes.Rectangle
            {
                Width = 12,
                Height = 12,
                RadiusX = 2,
                RadiusY = 2,
                Margin = new Thickness(0, 0, 6, 0),
                Fill = ThemeManager.ToBrush(tag.Color),
                VerticalAlignment = VerticalAlignment.Center,
            });
            header.Children.Add(new TextBlock { Text = ColorTagNames.Of(tag.Name), VerticalAlignment = VerticalAlignment.Center });
            var entry = new MenuItem { Header = header, IsChecked = string.Equals(item.Model.ColorTag, tag.Name, StringComparison.Ordinal) };
            var name = tag.Name;
            entry.Click += (_, _) => item.Root.SetColorTag(item, name);
            host.Items.Add(entry);
        }

        host.Items.Add(new Separator());
        var none = new MenuItem { Header = Strings.Tag_None, IsChecked = ColorTags.Find(item.Model.ColorTag) is null };
        none.Click += (_, _) => item.Root.SetColorTag(item, null);
        host.Items.Add(none);
    }

    /// <summary>Inserts the special icon's own entries (e.g. "Browse…") above "Remove…".</summary>
    internal static void PopulateSpecialActions(ContextMenu menu, ItemViewModel item)
    {
        foreach (var stale in menu.Items.OfType<FrameworkElement>().Where(i => Equals(i.Tag, "special-action")).ToList())
        {
            menu.Items.Remove(stale);
        }

        var anchor = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "special-actions-anchor"));
        if (anchor is null || item.Model is not SpecialIconItem special)
        {
            return;
        }

        var actions = item.SpecialHandler.GetActions(special);
        if (actions.Count == 0)
        {
            return;
        }

        var index = menu.Items.IndexOf(anchor);
        ItemsControl place = menu;
        if (item.SpecialHandler.ActionsMenuName(special) is { } name)
        {
            // A plugin's lines are never beside the bar's own, whose words they could borrow (review 91 M1).
            place = new MenuItem { Header = name.Replace("_", "__", StringComparison.Ordinal), Tag = "special-action" };
            menu.Items.Insert(0, place);
            menu.Items.Insert(1, new Separator { Tag = "special-action" });
            index = 0;
        }

        foreach (var action in actions)
        {
            var entry = new MenuItem { Header = action.Header.Replace("_", "__", StringComparison.Ordinal), IsEnabled = action.IsEnabled, IsChecked = action.IsChecked, Tag = "special-action" };
            var execute = action.Execute;
            entry.Click += (_, _) => execute();
            place.Items.Insert(index++, entry);
        }

        if (place == menu)
        {
            menu.Items.Insert(index, new Separator { Tag = "special-action" });
        }
    }

    private void PopulateSpecialIcons(ContextMenu menu, Action<ISpecialIconHandler> onPick)
    {
        var host = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "special-icons"));
        if (host is null || List is null)
        {
            return;
        }

        host.Items.Clear();
        Add(host, List.Root.SpecialIcons.Handlers.Where(handler => handler.IsOffered));
#if DEBUG
        if (Services.PluginDevelopment.Folder is not null)
        {
            var development = new MenuItem { Header = Services.PluginDevelopment.MenuText };
            Add(development, List.Root.SpecialIcons.PluginKinds);
            development.IsEnabled = development.Items.Count > 0;
            host.Items.Add(development);
        }
#endif
        host.IsEnabled = host.Items.Count > 0;

        void Add(MenuItem menuItem, IEnumerable<ISpecialIconHandler> handlers)
        {
            foreach (var handler in handlers)
            {
                var entry = new MenuItem
                {
                    Header = handler.DisplayName.Replace("_", "__", StringComparison.Ordinal),
                    ToolTip = handler.Description,
                };
                var captured = handler;
                entry.Click += (_, _) => onPick(captured);
                menuItem.Items.Add(entry);
            }
        }
    }

    private void PopulateWindowsItems(ContextMenu menu, Action<SpecialItemDefinition> onPick)
    {
        var host = menu.Items.OfType<MenuItem>().FirstOrDefault(m => Equals(m.Tag, "windows-items"));
        if (host is null || List is null)
        {
            return;
        }

        host.Items.Clear();
        var root = List.Root;
        var first = true;
        foreach (var section in root.SpecialItemSections)
        {
            if (!first)
            {
                host.Items.Add(new Separator());
            }

            first = false;
            foreach (var definition in section.Items)
            {
                var entry = new MenuItem
                {
                    Header = definition.Name.Replace("_", "__", StringComparison.Ordinal),
                    Icon = CreateMenuIcon(root, definition),
                };
                var captured = definition;
                entry.Click += (_, _) => onPick(captured);
                host.Items.Add(entry);
            }
        }

        host.IsEnabled = host.Items.Count > 0;
    }

    /// <summary>The menu entry's icon, filled in when the icon worker has resolved it (twenty shell lookups must not block the UI thread).</summary>
    private static Image CreateMenuIcon(LauncherViewModel root, SpecialItemDefinition definition)
    {
        var image = new Image { Width = 16, Height = 16, Stretch = Stretch.Uniform };
        var source = definition.IconPath ?? definition.Location;
        IconWorker.Shared.RunAsync(() => root.Icons.GetIcon(source, 16), IconWorker.LookupTimeout, source)
            .ContinueWith(
                task => image.Source = task.IsCompletedSuccessfully ? task.Result : null,
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.FromCurrentSynchronizationContext());
        return image;
    }
}
