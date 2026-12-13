using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Faemyr;
// Building blocks of the settings window. Every setting is a row in a rounded
// card: name and a one-line summary on the left, the control on the right.
// Longer explanations (privacy, bit-perfect notes) stay one click away under
// "Details". A section builder returns its groups in a panel; the settings
// window moves each group to the category it names, and groups marked
// Advanced go into that category's collapsed "Advanced" part.
public sealed class SettingsGroup : StackPanel
{
    public string Category { get; }
    public string Key { get; }
    public bool Advanced { get; }
    public string Title { get; }
    internal readonly TextBlock? Heading;
    internal readonly StackPanel Rows = new();
    public SettingsGroup(string category, string title, bool advanced = false, string key = "")
    {
        Category = category;
        Title = title;
        Advanced = advanced;
        Key = key;
        Margin = new Thickness(0, 0, 0, 20);
        if (title.Length > 0)
        { Heading = new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 0, 0, 8), TextWrapping = TextWrapping.Wrap }; Heading.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); AutomationProperties.SetHeadingLevel(Heading, AutomationHeadingLevel.Level2); Children.Add(Heading); }
        Children.Add(SettingsKit.Card(Rows, new Thickness(18, 0, 18, 0)));
    }
    public T Add<T>(T element) where T : FrameworkElement { Rows.Children.Add(element is SettingsRow row ? row : new SettingsRow(element)); UpdateDividers(); return element; }
    public SettingsRow Row(string title, string summary, FrameworkElement? control, string details = "", bool below = false) => Add(new SettingsRow(title, summary, control, details, below));
    public SettingsRow Add(SettingsRow row) { Rows.Children.Add(row); UpdateDividers(); return row; }
    // A thin line separates visible rows; the first visible one has none.
    internal void UpdateDividers() { bool first = true; foreach (var row in Rows.Children.OfType<SettingsRow>()) { if (row.Visibility != Visibility.Visible) continue; row.BorderThickness = new Thickness(0, first ? 0 : 1, 0, 0); first = false; } }
    internal bool HasVisibleRows => Rows.Children.OfType<SettingsRow>().Any(r => r.Visibility == Visibility.Visible);
}
public sealed class SettingsRow : Border
{
    public string SearchText { get; private set; }
    readonly Grid grid = new();
    public SettingsRow(FrameworkElement content) { SearchText = SettingsKit.TextOf(content); Child = content; Setup(); }
    public SettingsRow(string title, string summary, FrameworkElement? control, string details = "", bool below = false)
    {
        SearchText = title + "\n" + summary;
        Child = grid;
        Setup();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foreach (var _ in new[] { 0, 1, 2 })
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        grid.Children.Add(text);
        var name = new TextBlock { Text = title, FontSize = 14, TextWrapping = TextWrapping.Wrap };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        text.Children.Add(name);
        if (summary.Length > 0)
        { var line = new TextBlock { Text = summary, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) }; line.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); text.Children.Add(line); }
        TextPanel = text;
        this.title = title;
        if (details.Length > 0)
            AttachDetails(new TextBlock { Text = details });
        if (control != null)
        {
            if (below)
            { control.Margin = new Thickness(0, 12, 0, 0); Grid.SetRow(control, 1); Grid.SetColumnSpan(control, 2); }
            else
            {
                control.VerticalAlignment = VerticalAlignment.Center;
                Place(control, false);
                // In a narrow window a wide control (slider, list, button) moves under the
                // name so the name and summary keep a readable line length. Switches stay.
                if (control is not CheckBox)
                    SizeChanged += (_, e) => { bool narrow = e.NewSize.Width < 520; if (narrow != stacked) Place(control, narrow); };
            }
            grid.Children.Add(control);
            SearchText += "\n" + SettingsKit.TextOf(control);
            if (control is Control { } c && string.IsNullOrEmpty(AutomationProperties.GetName(c)))
                AutomationProperties.SetName(c, title);
        }
    }
    void Setup() { Padding = new Thickness(0, 14, 0, 14); SetResourceReference(BorderBrushProperty, "Line"); }
    bool stacked;
    void Place(FrameworkElement control, bool under)
    {
        stacked = under;
        Grid.SetRow(control, under ? 1 : 0);
        Grid.SetColumn(control, under ? 0 : 1);
        Grid.SetColumnSpan(control, under ? 2 : 1);
        control.Margin = under ? new Thickness(0, 10, 0, 0) : new Thickness(20, 0, 0, 0);
        control.HorizontalAlignment = under ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
    }
    // The name and summary column, for rows that show extra live text there.
    public StackPanel? TextPanel { get; }
    // Live status text under the summary, above the "Details" link.
    public TextBlock AddStatus(TextBlock status)
    {
        if (TextPanel == null)
            return status;
        status.Margin = new Thickness(0, 3, 0, 0);
        int link = TextPanel.Children.OfType<UIElement>().ToList().FindIndex(e => e is Button);
        TextPanel.Children.Insert(link < 0 ? TextPanel.Children.Count : link, status);
        return status;
    }
    readonly string title = "";
    // A closed explanation under the row, opened by its "Details" link. The text
    // block may be updated later (for example a service description).
    public SettingsRow AttachDetails(TextBlock body)
    {
        if (TextPanel == null)
            return this;
        body.FontSize = 12;
        body.LineHeight = 19;
        body.TextWrapping = TextWrapping.Wrap;
        body.Margin = new Thickness(0, 8, 0, 2);
        body.Visibility = Visibility.Collapsed;
        body.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetRow(body, 2);
        Grid.SetColumnSpan(body, 2);
        grid.Children.Add(body);
        var toggle = SettingsKit.Link(L.T("Ayrıntılar"));
        toggle.Margin = new Thickness(0, 5, 0, 0);
        AutomationProperties.SetHelpText(toggle, title);
        TextPanel.Children.Add(toggle);
        toggle.Click += (_, _) => { bool open = body.Visibility != Visibility.Visible; body.Visibility = open ? Visibility.Visible : Visibility.Collapsed; toggle.Content = L.T(open ? "Ayrıntıları gizle" : "Ayrıntılar"); AutomationProperties.SetItemStatus(toggle, open ? L.T("açık") : ""); };
        SearchText += "\n" + body.Text;
        return this;
    }
}
// The closed "Advanced" part at the end of a category.
public sealed class SettingsAdvanced : StackPanel
{
    public readonly StackPanel Body = new() { Visibility = Visibility.Collapsed, Margin = new Thickness(0, 14, 0, 0) };
    readonly Button header; readonly TextBlock chevron;
    public bool Expanded { get => Body.Visibility == Visibility.Visible; set { Body.Visibility = value ? Visibility.Visible : Visibility.Collapsed; Sync(); } }
    public SettingsAdvanced(string summary)
    {
        Margin = new Thickness(0, 0, 0, 20);
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var name = new TextBlock { Text = L.T("Gelişmiş"), FontSize = 14 };
        name.SetResourceReference(TextBlock.ForegroundProperty, "Ink");
        text.Children.Add(name);
        var line = new TextBlock { Text = summary, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };
        line.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        text.Children.Add(line);
        grid.Children.Add(text);
        chevron = new TextBlock { Text = "⌄", FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, -6, 0, 0) };
        chevron.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Grid.SetColumn(chevron, 1);
        grid.Children.Add(chevron);
        header = new Button { Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(18, 14, 18, 14), Margin = new Thickness(0), Height = double.NaN, Background = Brushes.Transparent };
        AutomationProperties.SetName(header, L.T("Gelişmiş") + ": " + summary);
        header.Click += (_, _) => Expanded = !Expanded;
        Children.Add(SettingsKit.Card(header, new Thickness(0)));
        Children.Add(Body);
        Sync();
    }
    void Sync() { chevron.Text = Expanded ? "⌃" : "⌄"; AutomationProperties.SetItemStatus(header, L.T(Expanded ? "açık" : "kapalı")); }
}
public static class SettingsKit
{
    // The rounded panel a group sits in: the app's panel surface with a hairline,
    // so controls (on the control surface) stand out and OLED keeps its edges.
    public static Border Card(UIElement child, Thickness padding) { var card = new Border { Padding = padding, Child = child, BorderThickness = new Thickness(1) }; card.SetResourceReference(Border.BackgroundProperty, "Surface"); card.SetResourceReference(Border.BorderBrushProperty, "Line"); card.SetResourceReference(Border.CornerRadiusProperty, "UiCardRadius"); return card; }
    public static CheckBox Switch(bool? value) { var c = new CheckBox { IsChecked = value, Style = (Style)Application.Current.FindResource("AppearanceSwitch"), VerticalAlignment = VerticalAlignment.Center }; return c; }
    public static ComboBox Choice() { var c = new ComboBox { MinWidth = 220, MaxWidth = 320 }; return c; }
    public static Button Link(string text)
    {
        var template = new ControlTemplate(typeof(Button));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        template.VisualTree = presenter;
        var b = new Button { Content = text, Template = template, Cursor = Cursors.Hand, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(0), Margin = new Thickness(0), Height = double.NaN, Background = Brushes.Transparent, FocusVisualStyle = (Style)Application.Current.FindResource("FocusRing") };
        b.SetResourceReference(Control.ForegroundProperty, "Accent");
        return b;
    }
    // A slider with its value at the right, sized to sit beside a setting's name.
    public static FrameworkElement SliderBox(Slider slider, TextBlock value, double width = 260)
    {
        var dock = new DockPanel { Width = width };
        value.MinWidth = 56;
        value.TextAlignment = TextAlignment.Right;
        value.VerticalAlignment = VerticalAlignment.Center;
        value.FontSize = 12;
        value.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        DockPanel.SetDock(value, Dock.Right);
        dock.Children.Add(value);
        slider.Margin = new Thickness(0);
        slider.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(slider);
        return dock;
    }
    public static WrapPanel Buttons(params Button[] buttons) { var panel = new WrapPanel(); foreach (var b in buttons) { b.Margin = new Thickness(0, 0, 8, 8); if (b.Padding.Left < 10) b.Padding = new Thickness(14, 7, 14, 7); panel.Children.Add(b); } panel.Margin = new Thickness(0, 0, 0, -8); return panel; }
    public static TextBlock Note(string text = "", double size = 12) { var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap }; t.SetResourceReference(TextBlock.ForegroundProperty, "Muted"); return t; }
    // Detaches the groups a section builder returned, so they can be placed elsewhere.
    public static List<SettingsGroup> TakeGroups(FrameworkElement view) { var list = new List<SettingsGroup>(); if (view is Panel holder) foreach (var group in holder.Children.OfType<SettingsGroup>().ToList()) { holder.Children.Remove(group); list.Add(group); } return list; }
    public static StackPanel Stack(params UIElement[] children) { var s = new StackPanel(); foreach (var c in children) s.Children.Add(c); return s; }
    internal static string TextOf(DependencyObject node)
    {
        var parts = new List<string>();
        void Walk(DependencyObject n)
        { if (n is TextBlock t) parts.Add(t.Text); else if (n is ContentControl { Content: string s }) parts.Add(s); if (n is FrameworkElement e && AutomationProperties.GetName(e) is { Length: > 0 } name) parts.Add(name); foreach (var child in LogicalTreeHelper.GetChildren(n).OfType<DependencyObject>()) Walk(child); }
        Walk(node);
        return string.Join("\n", parts);
    }
}
