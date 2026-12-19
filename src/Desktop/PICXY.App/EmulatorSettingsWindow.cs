using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using PICXY.App.Services;
using PICXY.App.Views;
using PICXY.Core.Models;
using Windows.Graphics;

namespace PICXY.App;

/// <summary>
/// PICXY's emulator-settings window — a real, sized, resizable window (not a cramped dialog) that
/// stands in for the emulator's stock Extended Controls window. It hosts
/// <see cref="EmulatorExtendedPanel"/> and gives it the room it needs: the full list of sections
/// (Displays, Battery, Location, Fingerprint, Virtual sensors, Snapshots, Phone, Bug report &amp; help)
/// is laid out top to bottom in a scrollable column so nothing is clipped or collapsed.
/// </summary>
public sealed class EmulatorSettingsWindow : Window
{
    public EmulatorSettingsWindow(AppServices services, Instance instance)
    {
        Title = "Emulator settings — " + instance.Name;
        try
        {
            var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "picxy.ico");
            if (File.Exists(icon)) AppWindow.SetIcon(icon);
        }
        catch { /* cosmetic */ }

        AppWindow.Resize(new SizeInt32(760, 900));

        var root = new Grid { Background = (Brush)Application.Current.Resources["PicxyBackgroundBrush"] };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Header
        var header = new StackPanel { Padding = new Thickness(24, 20, 24, 12), Spacing = 4 };
        header.Children.Add(new TextBlock
        {
            Text = "Emulator settings",
            Style = (Style)Application.Current.Resources["PicxyDisplayText"]
        });
        header.Children.Add(new TextBlock
        {
            Text = $"{instance.Name} · Android 14 · {instance.Width}×{instance.Height} @ {instance.Dpi} dpi",
            Style = (Style)Application.Current.Resources["PicxyCaptionText"]
        });
        root.Children.Add(header);

        // Body: the full panel, scrollable, with a fixed width so the rows never squeeze.
        var scroller = new ScrollViewer
        {
            Padding = new Thickness(24, 0, 24, 16),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = EmulatorExtendedPanel.Create(services, instance)
        };
        Grid.SetRow(scroller, 1);
        root.Children.Add(scroller);

        // Footer
        var footer = new Grid
        {
            Padding = new Thickness(24, 10, 24, 18),
            ColumnSpacing = 8,
            BorderBrush = (Brush)Application.Current.Resources["PicxyHairlineBrush"],
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var close = new Button
        {
            Content = "Close",
            Style = (Style)Application.Current.Resources["PicxySecondaryButtonStyle"]
        };
        close.Click += (_, _) => Close();
        Grid.SetColumn(close, 1);
        footer.Children.Add(close);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
    }
}
