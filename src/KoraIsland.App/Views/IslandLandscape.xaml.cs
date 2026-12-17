using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.Views;

// Every scene uses the same pair of frozen prints. The clock, weather and timers already notify the window.
public partial class IslandLandscape : UserControl
{
    private static readonly Lazy<ImageBrush> Day = new(() => Load("Day"));
    private static readonly Lazy<ImageBrush> Night = new(() => Load("Night"));
    private (bool Night, WeatherIcon? Icon, bool Twilight)? _sky;
    private (string Label, string Title, string Detail) _words;
    private double? _crossing;

    public IslandLandscape() => InitializeComponent();

    internal static bool IsNight(string mode, int hour) =>
        mode == "Night" || mode == "Auto" && (hour < 6 || hour >= 18);

    internal static ImageBrush Artwork(bool night) => (night ? Night : Day).Value;

    private static ImageBrush Load(string name)
    {
        var source = new BitmapImage();
        source.BeginInit();
        source.UriSource = new Uri($"pack://application:,,,/KoraIsland;component/Assets/Lake/{name}.png");
        source.DecodePixelWidth = 1152;
        source.CacheOption = BitmapCacheOption.OnLoad;
        source.EndInit();
        source.Freeze();
        var print = new ImageBrush(source) { Stretch = Stretch.UniformToFill, AlignmentX = AlignmentX.Right };
        print.Freeze();
        return print;
    }

    internal void ShowIdle(AppController app)
    {
        var now = DateTime.Now;
        var weather = app.Settings.WeatherEnabled ? app.WeatherNow : null;
        string detail = weather is null ? now.Hour switch { < 6 => "Night", < 12 => "Morning", < 17 => "Afternoon", _ => "Evening" }
            : $"{weather.Short}  ·  {weather.Condition.Text}";
        string label = now.ToString("MMMM d", CultureInfo.CurrentCulture);
        ShowScene(app, label, now.ToString("dddd", CultureInfo.CurrentCulture), detail);
        // The selected companion is a resting sprite. This never starts the desktop companion renderer.
        var service = app.Companions;
        var pet = service.Enabled && !service.Hidden && !service.ReadOnly && !service.Runtime.Suppressed
            && !app.State.Suppressed && !app.Mic.InUse && !app.Dictation.Active
            ? service.Collection.Pets.FirstOrDefault(p => p.Id == service.Collection.SelectedPetId && p.Species != PetSpecies.Unknown)
            : null;
        if (pet is not null)
        {
            Pet.Source = CompanionArt.GetPetFrame(pet.SpeciesId, pet.ColorId, "idle", 0);
            Pet.Visibility = Visibility.Visible;
        }
    }

    internal void ShowTimer(AppController app, TimerEntry timer, DateTimeOffset now)
    {
        string label = timer.Phase switch
        {
            FocusPhase.Work => "Focus", FocusPhase.Break => "Break", FocusPhase.LongBreak => "Long break",
            _ => string.IsNullOrWhiteSpace(timer.Label) ? "Timer" : timer.Label
        };
        string status = timer.State == TimerState.Paused ? "Paused" : "Remaining";
        var progress = timer.ProgressAt(now);
        string detail = timer.Phase == FocusPhase.None ? status
            : timer.State == TimerState.Paused ? $"Paused  ·  {(int)(progress * 100)}%" : $"{(int)(progress * 100)}% complete";
        ShowScene(app, label, TimerInput.Format(timer.RemainingAt(now)), detail, progress);
    }

    internal void ShowScene(AppController app, string label, string title, string detail, double? crossing = null)
    {
        var settings = app.Settings;
        var icon = settings.WeatherEnabled ? app.WeatherNow?.Condition.Icon : null;
        int hour = DateTime.Now.Hour;
        var sky = (Night: IsNight(settings.Landscape, hour), Icon: icon, Twilight: settings.Landscape == "Auto" && hour is 6 or 7 or 16 or 17);
        if (_sky != sky)
        {
            _sky = sky;
            Paint(sky.Night, sky.Icon, sky.Twilight);
        }
        if (_words != (label, title, detail))
        {
            _words = (label, title, detail);
            Eyebrow.Text = label.ToUpper(CultureInfo.CurrentCulture);
            SceneText.Text = title;
            Detail.Text = detail;
            AutomationProperties.SetName(this, $"{label}, {title}, {detail}");
        }
        Pet.Visibility = Visibility.Collapsed;
        if (crossing == _crossing) return;
        _crossing = crossing;
        Copy.Margin = crossing.HasValue ? new Thickness(16,0,0,16) : new Thickness(16,0,0,2);
        Boat.Visibility = crossing.HasValue ? Visibility.Visible : Visibility.Collapsed;
        Position();
    }

    private void Paint(bool night, WeatherIcon? icon, bool twilight)
    {
        Print.Background = Artwork(night);
        var ground = ThemeManager.Parse(night ? "#071D2C" : "#FFE7B9");
        Scene.Background = new SolidColorBrush(ground);
        var stops = new GradientStopCollection
        {
            new(ground, 0.29), new(Color.FromArgb(200,ground.R,ground.G,ground.B),0.40),
            new(Color.FromArgb(0,ground.R,ground.G,ground.B),0.59)
        };
        Veil.Fill = new LinearGradientBrush(stops, 0);
        var ink = new SolidColorBrush(ThemeManager.Parse(night ? "#FFF3D5" : "#183C32"));
        SceneText.Foreground = Detail.Foreground = ink;
        Eyebrow.Foreground = new SolidColorBrush(ThemeManager.Parse(night ? "#FFD39E" : "#933E28"));
        string wash = icon switch
        {
            WeatherIcon.Storm => "#83405068",
            WeatherIcon.Cloud or WeatherIcon.Rain or WeatherIcon.Drizzle => "#54536D82",
            WeatherIcon.Snow => "#547F9FB5", WeatherIcon.Fog => "#64D9E0D8",
            WeatherIcon.PartlySunny or WeatherIcon.PartlyCloudyNight => "#23567885",
            _ => twilight ? "#2AFC6C3F" : "#00000000"
        };
        Sky.Fill = new SolidColorBrush(ThemeManager.Parse(wash));
        Mist.Fill = icon switch
        {
            WeatherIcon.Rain or WeatherIcon.Storm or WeatherIcon.Drizzle => Precipitation(false, night),
            WeatherIcon.Snow => Precipitation(true, night),
            WeatherIcon.Fog => new LinearGradientBrush(Colors.Transparent, Color.FromArgb(145,242,240,220),90),
            _ => null
        };
    }

    // Fine, still hatch marks keep the weather legible even with reduced motion or an inactive desktop.
    private static Brush Precipitation(bool snow, bool night)
    {
        var pattern = new DrawingGroup();
        using (var dc = pattern.Open())
        {
            var color = new SolidColorBrush(night || snow ? Color.FromArgb(194,248,249,249) : Color.FromArgb(145,37,70,87));
            var pen = new Pen(color, 0.8);
            var random = new Random(17);
            for (int i = 0; i < 42; i++)
            {
                var start = new Point(5 + random.Next(174), random.Next(92));
                double r = random.NextDouble() + 0.45;
                if (snow) dc.DrawEllipse(color, null, start, r, r);
                else dc.DrawLine(pen, start, start + new Vector(-2 * r, 7 * r));
            }
        }
        var brush = new DrawingBrush(pattern)
        {
            TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0,0,180,100)
        };
        brush.Freeze();
        return brush;
    }

    private void Scene_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        SceneText.FontSize = e.NewSize.Height >= 140 ? 34 : 25;
        Scene.Clip = new RectangleGeometry(new Rect(e.NewSize), 14, 14);
        Print.Width = Math.Min(e.NewSize.Width, e.NewSize.Height * 3.25);
        Position();
    }

    private void Position()
    {
        var printWidth = Math.Max(ActualWidth, ActualHeight * 3);
        Canvas.SetLeft(Pet, ActualWidth - Math.Min(printWidth, ActualHeight * 3.25) * 0.24 - 17);
        Canvas.SetTop(Pet, ActualHeight * 0.81 - 30);
        if (_crossing is not { } progress) return;
        Canvas.SetLeft(Boat, 18 + progress * (ActualWidth * 0.76 - 29));
        Canvas.SetTop(Boat, ActualHeight * 0.91 - 17);
    }
}
