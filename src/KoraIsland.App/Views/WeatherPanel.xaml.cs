using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace KoraIsland.App.Views;

/// <summary>The Weather tab: current conditions, the next 24 hours, the week and other places. Binds to the island's view model.</summary>
public partial class WeatherPanel : UserControl
{
    private AppController? _app;

    public WeatherPanel() => InitializeComponent();

    internal void Attach(AppController app) => _app = app;

    internal void RefreshScene()
    {
        if (_app is null) return;
        var current = _app.WeatherNow;
        bool show = _app.ViewModel.HasLandscape && current is not null;
        IllustratedWeather.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        PlainWeather.Visibility = !show && current is not null ? Visibility.Visible : Visibility.Collapsed;
        if (show && current is not null)
        {
            var vm = _app.ViewModel;
            WeatherLake.ShowScene(_app, current.Place, vm.WeatherTemp, current.Condition.Text);
            WeatherLake.ToolTip = $"{current.Place} · {vm.WeatherRange} · {vm.WeatherFeels}";
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e) => _app?.OpenSettings("Weather");

    // A collapsed tab can finish creating its hourly cells after the nested scroller measured an empty row.
    private void Hours_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0 && Hours.DesiredSize.Height == 0) Hours.InvalidateMeasure();
    }

    /// <summary>The hourly strip scrolls sideways with an ordinary mouse wheel.</summary>
    private void Hours_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        HourScroller.ScrollToHorizontalOffset(HourScroller.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }
}
