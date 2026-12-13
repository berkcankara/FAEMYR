using System.Windows;

namespace Faemyr;

public partial class MainWindow
{
    void InitializePlayerBoxAlignment()
    {
        SidebarBorder.SizeChanged += (_, _) => UpdatePlayerBoxAlignment();
        DetailPanel.SizeChanged += (_, _) => UpdatePlayerBoxAlignment();
        PlayerPanel.SizeChanged += (_, _) => UpdatePlayerBoxAlignment();
    }

    // Box widths of the windowed player, kept when it moves into fullscreen.
    double windowedTransportWidth, windowedSignalWidth;
    void UpdatePlayerBoxAlignment()
    {
        var preferences = InterfaceSettings.Current;
        double leftWidth, rightWidth;
        // Fullscreen keeps the windowed player's gutter, box widths and padding,
        // so the module looks the same in both views; only the visualizer box
        // takes the remaining width.
        const double gutter = 8;
        var edge = PlayerPanel.BorderThickness;
        PlayerPanel.Padding = new Thickness(Math.Max(0, gutter - edge.Left), Math.Max(0, gutter - edge.Top), Math.Max(0, gutter - edge.Right), Math.Max(0, gutter - edge.Bottom));
        TransportBox.Padding = new Thickness(6, 6, 6, 6);
        VolumeControls.Margin = new Thickness(0, 1, 0, 0);
        if (fullscreenPlayer && windowedTransportWidth > 0 && windowedSignalWidth > 0)
        { leftWidth = windowedTransportWidth; rightWidth = windowedSignalWidth; }
        else
        {
            // The side boxes line up with the sidebar and the right panel.
            leftWidth = !fullscreenPlayer && SidebarBorder.ActualWidth > 0 ? SidebarBorder.ActualWidth : preferences.SidebarWidth - SidebarBorder.Margin.Left - SidebarBorder.Margin.Right;
            double maximum = Math.Clamp((ActualWidth > 0 ? ActualWidth : Width) - preferences.SidebarWidth - 500, 280, 640);
            rightWidth = !fullscreenPlayer && DetailPanel.IsVisible && !detailsSliding && DetailPanel.ActualWidth > 0 ? DetailPanel.ActualWidth :
             Math.Clamp(preferences.RightPanelWidth ?? panelPreferences.Width, 280, maximum) - DetailPanel.Margin.Left - DetailPanel.Margin.Right;
            if (!fullscreenPlayer)
            { windowedTransportWidth = leftWidth; windowedSignalWidth = rightWidth; }
        }
        SetWidth(TransportColumn, Math.Max(0, leftWidth));
        SetWidth(SignalColumn, preferences.ShowSignal ? Math.Max(0, rightWidth) : 0);
        static void SetWidth(System.Windows.Controls.ColumnDefinition column, double width)
        {
            if (!column.Width.IsAbsolute || Math.Abs(column.Width.Value - width) > .1)
                column.Width = new GridLength(width);
        }
    }
}
