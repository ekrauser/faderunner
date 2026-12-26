namespace Faderunner.App.Ui;

using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

/// <summary>The few building blocks the pages are made of, so that they look alike and stay short.</summary>
internal static class Parts
{
    public static T Coloured<T>(this T element, DependencyProperty property, string key)
        where T : FrameworkElement
    {
        element.SetResourceReference(property, key);
        return element;
    }

    public static T Named<T>(this T element, string name)
        where T : DependencyObject
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    public static T At<T>(this T element, int column, int row = 0)
        where T : UIElement
    {
        Grid.SetColumn(element, column);
        Grid.SetRow(element, row);
        return element;
    }

    /// <summary>Something to read. It is cut off with dots if it has no room, or goes on to the next line.</summary>
    public static TextBlock Text(string text = "", double size = 14, string colour = "Text", bool wrap = false)
    {
        TextBlock block = Read(text, Math.Max(size, 13), colour);
        if (wrap)
        {
            block.TextWrapping = TextWrapping.Wrap;
            block.TextTrimming = TextTrimming.None;
        }
        return block;
    }

    /// <summary>In the tube's reading letters, all of one width.</summary>
    public static TextBlock Read(string text = "", double size = 14, string colour = "Text") => Lettered(Theme.Read, FontWeights.Normal, text, size, colour);

    /// <summary>In the tube's block letters, for headings, names and large numbers.</summary>
    public static TextBlock Block(string text = "", double size = 24, string colour = "Text") => Lettered(Theme.Block, FontWeights.SemiBold, text, size, colour);

    private static TextBlock Lettered(FontFamily family, FontWeight weight, string text, double size, string colour)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = family,
            FontSize = size,
            FontWeight = weight,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextOptions.SetTextFormattingMode(block, TextFormattingMode.Ideal);
        return block.Coloured(TextBlock.ForegroundProperty, colour);
    }

    /// <summary>A small label over or beside something, in capitals; a screen reader is given the word as it is.</summary>
    public static TextBlock Label(string text) =>
        Read(text.ToUpper(System.Globalization.CultureInfo.CurrentCulture), 13, "Soft").Named(text);

    /// <summary>A section's heading, what there is to know about it, and what can be done with all of it.</summary>
    public static UIElement Heading(string text, string? note = null, FrameworkElement? beside = null)
    {
        Grid row = Columns("*", "auto");
        TextBlock word = Block(text.ToUpper(System.Globalization.CultureInfo.CurrentCulture), 17, "Bright").Named(text);
        AutomationProperties.SetHeadingLevel(word, AutomationHeadingLevel.Level2);
        StackPanel words = Stack(word);
        if (note is not null)
        {
            TextBlock more = Text(note, 13, "Soft", wrap: true);
            more.HorizontalAlignment = HorizontalAlignment.Left;
            more.MaxWidth = 760;
            more.Margin = new Thickness(0, 4, 0, 0);
            words.Children.Add(more);
        }
        row.Children.Add(words.At(0));
        if (beside is not null)
        {
            beside.VerticalAlignment = VerticalAlignment.Bottom;
            beside.Margin = new Thickness(16, 0, 0, 0);
            row.Children.Add(beside.At(1));
        }
        row.Margin = new Thickness(0, 24, 0, 10);
        return row;
    }

    public static Border Rule(string colour = "Line") =>
        new Border { Height = 1 }.Coloured(Border.BackgroundProperty, colour);

    /// <summary>A slab of the tube, lit a little, with a line along its top.</summary>
    public static Border Slab(UIElement child, double across = 14, double down = 10) =>
        new Border { Child = child, Padding = new Thickness(across, down, across, down), BorderThickness = new Thickness(0, 1, 0, 0) }
            .Coloured(Border.BackgroundProperty, "Slab")
            .Coloured(Border.BorderBrushProperty, "Faint");

    /// <summary>Two halves side by side, each as high as what is in it.</summary>
    public static Grid Halves(FrameworkElement left, FrameworkElement right)
    {
        Grid pair = Columns("*", "28", "*");
        left.VerticalAlignment = right.VerticalAlignment = VerticalAlignment.Top;
        pair.Children.Add(left.At(0));
        pair.Children.Add(right.At(2));
        return pair;
    }

    public static StackPanel Stack(params UIElement[] children)
    {
        var stack = new StackPanel();
        foreach (UIElement child in children)
        {
            stack.Children.Add(child);
        }
        return stack;
    }

    public static StackPanel Across(double gap, params UIElement[] children)
    {
        var stack = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (UIElement child in children)
        {
            if (stack.Children.Count > 0 && child is FrameworkElement element)
            {
                element.Margin = new Thickness(gap, element.Margin.Top, element.Margin.Right, element.Margin.Bottom);
            }
            stack.Children.Add(child);
        }
        return stack;
    }

    /// <summary>A grid of one row whose columns are given as "2*", "120" or "auto".</summary>
    public static Grid Columns(params string[] widths)
    {
        var grid = new Grid();
        foreach (string width in widths)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = width == "auto" ? GridLength.Auto
                    : width.EndsWith('*') ? new GridLength(width.Length > 1 ? double.Parse(width[..^1], System.Globalization.CultureInfo.InvariantCulture) : 1, GridUnitType.Star)
                    : new GridLength(double.Parse(width, System.Globalization.CultureInfo.InvariantCulture)),
            });
        }
        return grid;
    }

    public static Button Button(string text, Action pressed, bool primary = false)
    {
        var button = new Button { Content = text };
        if (primary)
        {
            button.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        }
        button.Click += (_, _) => pressed();
        return button;
    }

    /// <summary>One of a few, side by side. <paramref name="picked"/> is called for a person's choice only.</summary>
    public static ListBox Segments(string name, IEnumerable<string> choices, Action<int> picked)
    {
        var list = new ListBox();
        list.SetResourceReference(FrameworkElement.StyleProperty, "Segments");
        foreach (string choice in choices)
        {
            list.Items.Add(new ListBoxItem { Content = choice }.Named(choice));
        }
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex >= 0 && !IsBeingSet(list))
            {
                picked(list.SelectedIndex);
            }
        };
        return list.Named(name);
    }

    public static ComboBox Choice(string name, IEnumerable<string> choices, Action<int> picked)
    {
        var box = new ComboBox();
        foreach (string choice in choices)
        {
            box.Items.Add(choice);
        }
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0 && !IsBeingSet(box))
            {
                picked(box.SelectedIndex);
            }
        };
        return box.Named(name);
    }

    /// <summary>Shows a choice without it counting as a person's. An open list is left alone.</summary>
    public static void Set(this System.Windows.Controls.Primitives.Selector selector, int index)
    {
        if (selector.SelectedIndex == index || selector is ComboBox { IsDropDownOpen: true })
        {
            return;
        }
        selector.SetValue(BeingSet, true);
        selector.SelectedIndex = index;
        selector.SetValue(BeingSet, false);
    }

    public static CheckBox Switch(string text, Action<bool> changed)
    {
        var box = new CheckBox { Content = Text(text) }.Named(text);
        void Hear()
        {
            if (!IsBeingSet(box))
            {
                changed(box.IsChecked == true);
            }
        }
        box.Checked += (_, _) => Hear();
        box.Unchecked += (_, _) => Hear();
        return box;
    }

    /// <summary>Shows a switch's state without it counting as a person's.</summary>
    public static void Set(this CheckBox box, bool on)
    {
        box.SetValue(BeingSet, true);
        box.IsChecked = on;
        box.SetValue(BeingSet, false);
    }

    /// <summary>The same for a slider, whose page asks <see cref="IsBeingSet"/>.</summary>
    public static void Set(this Slider slider, double value)
    {
        slider.SetValue(BeingSet, true);
        slider.Value = value;
        slider.SetValue(BeingSet, false);
    }

    /// <summary>A text box that hands over what was typed on Enter or when it is left, and takes it back on Escape.</summary>
    public static TextBox Entry(string name, Action<string> entered)
    {
        var box = new TextBox().Named(name);
        string before = string.Empty;
        void Commit()
        {
            if (box.Text != before)
            {
                before = box.Text;
                entered(box.Text);
            }
        }
        box.GotKeyboardFocus += (_, _) =>
        {
            before = box.Text;
            box.SelectAll();
        };
        box.LostKeyboardFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Commit();
                box.SelectAll();
            }
            else if (e.Key == Key.Escape)
            {
                box.Text = before;
                box.SelectAll();
            }
        };
        return box;
    }

    /// <summary>Text set by the app: not while someone is typing.</summary>
    public static void Set(this TextBox box, string text)
    {
        if (!box.IsKeyboardFocused && box.Text != text)
        {
            box.Text = text;
        }
    }

    public static void Set(this TextBlock block, string text)
    {
        if (block.Text != text)
        {
            block.Text = text;
        }
    }

    public static void ShowIf(this UIElement element, bool shown) =>
        element.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private static readonly DependencyProperty BeingSet =
        DependencyProperty.RegisterAttached("BeingSet", typeof(bool), typeof(Parts));

    public static bool IsBeingSet(DependencyObject element) => (bool)element.GetValue(BeingSet);
}

/// <summary>
/// One page of the window. To add, move or drop one, change the list in ControlWindow.
/// </summary>
internal abstract class Page : ContentControl
{
    protected Page(string title)
    {
        Title = title;
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    public string Title { get; }

    /// <summary>About 30 times a second while the page is in front. Compare before touching anything.</summary>
    public abstract void Frame(double seconds, long milliseconds);

    /// <summary>The page is in front of someone, or no longer is.</summary>
    public virtual void Shown(bool shown)
    {
    }

    /// <summary>The colours are different. Only for a page with drawn parts.</summary>
    public virtual void Recolour()
    {
    }

    /// <summary>A settings page's frame: its sections under each other. The sheet it is on has its name.</summary>
    protected void Lay(params UIElement[] sections)
    {
        StackPanel all = Parts.Stack(sections);
        all.MaxWidth = 1040;
        all.HorizontalAlignment = HorizontalAlignment.Stretch;
        all.Margin = new Thickness(26, 0, 26, 24);
        Content = new ScrollViewer
        {
            Content = all,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
        };
    }
}
