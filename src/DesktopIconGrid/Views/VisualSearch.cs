using System.Windows;
using System.Windows.Media;

namespace DesktopIconGrid.Views;

/// <summary>Finds a part of a control's template that the code must measure, where the template is the look's, not ours.</summary>
internal static class VisualSearch
{
    /// <summary>The first <typeparamref name="T"/> under <paramref name="root"/>, breadth first, or null before the template is applied.</summary>
    public static T? FirstOf<T>(DependencyObject root)
        where T : DependencyObject
    {
        var waiting = new Queue<DependencyObject>();
        waiting.Enqueue(root);
        while (waiting.Count > 0)
        {
            var next = waiting.Dequeue();
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(next); i++)
            {
                var child = VisualTreeHelper.GetChild(next, i);
                if (child is T found)
                {
                    return found;
                }

                waiting.Enqueue(child);
            }
        }

        return null;
    }
}
