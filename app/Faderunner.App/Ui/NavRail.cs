namespace Faderunner.App.Ui;

using System.Globalization;
using System.Windows;
using System.Windows.Controls;

/// <summary>The pages, as a column of lit caps in the metal beside the glass, one word under each. Ctrl and a number does the same.</summary>
internal sealed class NavRail : Grid
{
    private readonly ListBox list = new();

    public NavRail(IEnumerable<string> pages, Action<int> picked)
    {
        foreach (string page in pages)
        {
            // There is room for one word. A screen reader says the whole name.
            list.Items.Add(new ListBoxItem { Content = page.Split(' ')[0].ToUpper(CultureInfo.CurrentCulture) }.Named(page));
        }
        list.SetResourceReference(StyleProperty, "Caps");
        list.Named("Pages");
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0)
            {
                picked(list.SelectedIndex);
            }
        };
        Children.Add(list);
    }

    public int Selected
    {
        get => list.SelectedIndex;
        set => list.SelectedIndex = value;
    }
}
