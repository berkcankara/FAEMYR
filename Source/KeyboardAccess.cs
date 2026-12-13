using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Faemyr;
// Keyboard access for the main window: F6 / Shift+F6 jump between the main
// regions, Ctrl+P plays or pauses and Ctrl+Left/Right change track. The
// shortcuts leave text boxes alone, and plain Space keeps pressing the focused
// button, so keyboard users can always activate what has focus.
public partial class MainWindow
{
    sealed record KeyboardRegion(string Id, FrameworkElement Container, Func<FrameworkElement?> Target);
    void InitializeKeyboardAccess()
    {
        PreviewKeyDown += KeyboardShortcut;
        foreach (var gallery in new[] { Albums, Artists, PlaylistCards, BrowseEntries })
            gallery.PreviewKeyDown += GalleryKey;
    }
    // Gallery rows are virtualized, so the row below the last realized one has no
    // cards yet and WPF's arrow navigation stops there. The arrow keys, Home and
    // End scroll the target row into view first, then focus the card in the same
    // column (or the row's last card when it is shorter). Left and Right wrap to
    // the neighbouring row.
    void GalleryKey(object sender, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.Modifiers != ModifierKeys.None || sender is not ListBox gallery || gallery.Items.Count == 0)
            return;
        if (e.Key is not (Key.Up or Key.Down or Key.Left or Key.Right or Key.Home or Key.End))
            return;
        if (Keyboard.FocusedElement is not DependencyObject focused || Ancestor<ListBoxItem>(focused, gallery) is not { } row)
            return;
        int index = gallery.ItemContainerGenerator.IndexFromContainer(row);
        if (index < 0)
            return;
        int column = 0, width = 1;
        if (Descendant<ItemsControl>(row) is { } cards)
        { width = Math.Max(1, cards.Items.Count); if (cards.ContainerFromElement(focused) is { } card) column = Math.Max(0, cards.ItemContainerGenerator.IndexFromContainer(card)); }
        int target = e.Key switch { Key.Up => index - 1, Key.Down => index + 1, Key.Home => 0, Key.End => gallery.Items.Count - 1, _ => index };
        if (e.Key == Key.Right)
        { if (column + 1 < width) column++; else { target = index + 1; column = 0; } }
        else if (e.Key == Key.Left)
        { if (column > 0) column--; else { target = index - 1; column = int.MaxValue; } }
        e.Handled = true;
        if (target < 0 || target >= gallery.Items.Count || (target == index && e.Key is not (Key.Left or Key.Right)))
            return;
        if (target != index && Descendant<GalleryVirtualizingPanel>(gallery) is { } panel)
        { panel.BringIndexIntoViewPublic(target); gallery.UpdateLayout(); }
        if (gallery.ItemContainerGenerator.ContainerFromIndex(target) is not ListBoxItem next)
            return;
        FrameworkElement? focus = null;
        if (Descendant<ItemsControl>(next) is { Items.Count: > 0 } nextCards && nextCards.ItemContainerGenerator.ContainerFromIndex(Math.Min(column, nextCards.Items.Count - 1)) is DependencyObject nextCard)
            focus = FirstFocusable(nextCard);
        focus ??= FirstFocusable(next);
        if (focus != null && focus.Focus())
            focus.BringIntoView();
    }
    static T? Ancestor<T>(DependencyObject? node, DependencyObject stop) where T : DependencyObject
    {
        for (; node != null && !ReferenceEquals(node, stop); node = VisualTreeHelper.GetParent(node))
            if (node is T match)
                return match;
        return null;
    }
    static T? Descendant<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        { var child = VisualTreeHelper.GetChild(root, i); if (child is T match) return match; if (Descendant<T>(child) is { } found) return found; }
        return null;
    }
    static bool TypingText(object? focused) => focused is TextBoxBase or PasswordBox || focused is ComboBox { IsEditable: true };
    async void KeyboardShortcut(object sender, KeyEventArgs e)
    {
        if (e.Handled)
            return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (key == Key.F6 && !fullscreenPlayer && modifiers is ModifierKeys.None or ModifierKeys.Shift)
        { e.Handled = MoveToRegion(modifiers == ModifierKeys.Shift ? -1 : 1) != null; return; }
        if (modifiers != ModifierKeys.Control)
            return;
        if (key == Key.P)
        { e.Handled = true; await TogglePlayback(); }
        else if (key == Key.Right && !TypingText(Keyboard.FocusedElement))
        { e.Handled = true; await Advance(false); }
        else if (key == Key.Left && !TypingText(Keyboard.FocusedElement))
        { e.Handled = true; await PreviousTrack(); }
    }
    List<KeyboardRegion> KeyboardRegions()
    {
        var player = PlayerRegion();
        var regions = new List<KeyboardRegion>{
   new("sidebar",SidebarBorder,()=>new[]{NavAlbums,NavArtists,NavTracks,NavBrowse,NavFavorites,NavPlaylists,NavQueue,NavStats}.FirstOrDefault(b=>ReferenceEquals(b.Background,TryFindResource("Accent")))??NavAlbums),
   new("top",TopNavigation,()=>Search.IsVisible?Search:BackButton.IsEnabled?BackButton:null),
   new("content",MainContent,ContentFocusTarget)};
        if (DetailPanel.IsVisible)
            regions.Add(new("details", DetailPanel, () => FirstFocusable(DetailPanel)));
        if (player != null)
            regions.Add(new("player", player, () => PlayButton));
        return regions.Where(r => r.Container.IsVisible).ToList();
    }
    // The part of the window that holds the transport controls: the ancestor of
    // the play button that sits directly in the window's layout root.
    FrameworkElement? PlayerRegion()
    {
        DependencyObject? node = PlayButton;
        while (node != null)
        { var parent = VisualTreeHelper.GetParent(node); if (ReferenceEquals(parent, WindowRoot)) return node as FrameworkElement; node = parent; }
        return null;
    }
    internal string? MoveToRegion(int direction)
    {
        var regions = KeyboardRegions();
        if (regions.Count == 0)
            return null;
        int count = regions.Count, current = regions.FindIndex(r => r.Container.IsKeyboardFocusWithin);
        int start = current >= 0 ? current : direction > 0 ? -1 : count;
        for (int step = 1; step <= count; step++)
        {
            var region = regions[((start + direction * step) % count + count) % count];
            if (region.Target() is { } target && FocusElement(target))
                return region.Id;
        }
        return null;
    }
    FrameworkElement? ContentFocusTarget()
    {
        if (Tracks.IsVisible && Tracks.Items.Count > 0)
            return Tracks;
        return FirstFocusable(MainContent);
    }
    static FrameworkElement? FirstFocusable(DependencyObject root)
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement { IsVisible: true, IsEnabled: true, Focusable: true } element && (element is not Control control || control.IsTabStop) && element is not ScrollViewer)
                return element;
            if (child is UIElement { IsVisible: false })
                continue;
            if (FirstFocusable(child) is { } found)
                return found;
        }
        return null;
    }
    // A list gets focus on its selected (or first) row, so arrow keys and Enter
    // work at once; anything else simply takes keyboard focus.
    bool FocusElement(FrameworkElement target)
    {
        if (target is DataGrid grid)
        {
            if (grid.SelectedIndex < 0)
                grid.SelectedIndex = 0;
            var item = grid.SelectedItem;
            grid.ScrollIntoView(item);
            grid.UpdateLayout();
            if (grid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row && FirstFocusable(row) is { } cell && cell.Focus())
                return true;
            return grid.Focus();
        }
        return target.Focus();
    }
}
