using System.Windows;
using DesktopIconGrid.ViewModels;

namespace DesktopIconGrid.Views;

public partial class NameTableWindow : Window
{
    public NameTableWindow()
    {
        InitializeComponent();
        DialogTheme.Apply(this);
        WorkAreaFit.Attach(this); // opens 1,230 wide, or as wide as the work area; then the user sizes it (release check U3)
    }

    private NameTableViewModel? ViewModel => DataContext as NameTableViewModel;

    /// <summary>
    /// Opened from Settings ▸ Voice (0.17.0 plan 41 WP6): the Also say (voice) column is brought into view and the
    /// keyboard focus is in its cell of the first row. From the menus the table opens as before.
    /// </summary>
    public bool StartInAlsoSay
    {
        get => _startInAlsoSay;
        init
        {
            _startInAlsoSay = value;
            if (value)
            {
                ContentRendered += (_, _) => FocusAlsoSay();
            }
        }
    }

    private readonly bool _startInAlsoSay;

    /// <summary>The first row's Also say cell, scrolled into view, current and focused (not in edit mode: typing starts it).</summary>
    internal void FocusAlsoSay()
    {
        if (Grid.Items.Count == 0)
        {
            return;
        }

        var first = Grid.Items[0];
        Grid.ScrollIntoView(first, AlsoSayColumn);
        Grid.UpdateLayout();
        Grid.SelectedItem = first;
        Grid.CurrentCell = new System.Windows.Controls.DataGridCellInfo(first, AlsoSayColumn);
        if (AlsoSayColumn.GetCellContent(first)?.Parent is System.Windows.Controls.DataGridCell cell)
        {
            cell.Focus();
        }
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        Grid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        DialogResult = true;
    }

    private void UseOriginal_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        Grid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
        foreach (var row in Grid.SelectedItems.OfType<NameRowViewModel>())
        {
            row.GivenName = row.OriginalName;
        }
    }
}
