using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using KoraIsland.Core;

namespace KoraIsland.App.Views.Voice;

/// <summary>Every speech model: download with progress, cancel, delete, choose; plus acceleration and memory.</summary>
internal sealed class VoiceModelsPage : VoicePage
{
    private readonly Dictionary<string, (ProgressBar Bar, TextBlock Status)> _progress = new();
    private readonly DispatcherTimer _refresh;
    private StackPanel _list = null!;
    private Border _firstRun = null!;
    private SettingRow _loaded = null!;
    private ComboBox _accelerator = null!, _gpu = null!, _ort = null!, _unload = null!;

    public VoiceModelsPage()
    {
        // Download, extract and verify events arrive in bursts; redraw at most every 400 ms while they do.
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _refresh.Tick += async (_, _) => { _refresh.Stop(); await ReloadAsync(); };
    }

    public override string Title => "Models";
    public override string Subtitle => "Speech models run on this PC. Bigger models are more accurate and slower. Only the model you choose is downloaded.";

    protected override void Build()
    {
        var f = Form;
        var welcome = new TextBlock { Text = "Pick a model to start dictating. Parakeet is a good first choice: fast and accurate for English and 25 European languages.", TextWrapping = TextWrapping.Wrap };
        welcome.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        _firstRun = f.Add(new Border { Child = welcome, Margin = new Thickness(0, 0, 0, 18), Visibility = Visibility.Collapsed });
        VoiceForm.Use(_firstRun, "Banner");
        f.Section("Speech models");
        _list = f.Add(new StackPanel());
        var rescan = f.Add(new Button { Content = "Look for new models on disk", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(4, 2, 0, 0) });
        VoiceForm.Use(rescan, "LinkButton");
        rescan.Click += (_, _) => _ = RescanAsync();

        f.Section("Performance");
        _accelerator = f.Choice("Whisper-family models run on", id => Apply("change_transcribe_accelerator_setting", new { accelerator = id }, reload: true));
        _gpu = f.Choice("Graphics card", id => Apply("change_transcribe_gpu_device", new { device = int.Parse(id, CultureInfo.InvariantCulture) }));
        _ort = f.Choice("Other models run on", id => Apply("change_ort_accelerator_setting", new { accelerator = id }),
            "Parakeet, Moonshine, SenseVoice and the like. Auto picks the fastest available.");
        _unload = f.Choice("Free the model's memory", id => Apply("set_model_unload_timeout", new { timeout = id }),
            "Keeping it loaded makes the next dictation start instantly; unloading gives the memory back.");
        _unload.ItemsSource = VoiceForm.Options(("never", "Never"), ("immediately", "Right after each dictation"), ("sec_15", "After 15 seconds"),
            ("min_2", "After 2 minutes"), ("min_5", "After 5 minutes"), ("min_10", "After 10 minutes"), ("min_15", "After 15 minutes"), ("hour_1", "After 1 hour")).ToList();
        var unload = new Button { Content = "Unload now" };
        unload.Click += (_, _) => Apply("unload_model_manually", reload: true);
        _loaded = f.Row("Model in memory", unload);
    }

    protected override async Task FillAsync()
    {
        var models = await TryAsync(Api.ModelsAsync) ?? new();
        _firstRun.Visibility = models.Any(m => m.IsDownloaded) ? Visibility.Collapsed : Visibility.Visible;
        _list.Children.Clear(); _progress.Clear();
        var ordered = models.OrderByDescending(m => m.Id == Settings.SelectedModel).ThenByDescending(m => m.IsDownloaded)
            .ThenByDescending(m => m.IsRecommended).ThenBy(m => m.SizeMb);
        foreach (var model in ordered) _list.Children.Add(Card(model));

        var accelerators = await TryAsync(Api.AcceleratorsAsync) ?? new();
        _accelerator.ItemsSource = accelerators.Transcribe.Select(a => new Option(a, Accelerator(a))).ToList();
        _accelerator.SelectedValue = Settings.TranscribeAccelerator;
        _gpu.ItemsSource = new[] { new Option("-1", "Automatic") }
            .Concat(accelerators.GpuDevices.Select(g => new Option(g.Id.ToString(CultureInfo.InvariantCulture), $"{g.Name} · {g.TotalVramMb / 1024.0:0.#} GB"))).ToList();
        _gpu.SelectedValue = Settings.TranscribeGpuDevice.ToString(CultureInfo.InvariantCulture);
        _gpu.IsEnabled = Settings.TranscribeAccelerator != "cpu" && accelerators.GpuDevices.Count > 1;
        _ort.ItemsSource = accelerators.Ort.Select(a => new Option(a, Accelerator(a))).ToList();
        _ort.SelectedValue = Settings.OrtAccelerator;
        _unload.SelectedValue = Settings.ModelUnloadTimeout;
        var status = await TryAsync(Api.ModelLoadStatusAsync);
        _loaded.Description = status is { IsLoaded: true, CurrentModel: { } id }
            ? $"{models.FirstOrDefault(m => m.Id == id)?.Name ?? id} is loaded." : "No model is loaded right now.";
    }

    private static string Accelerator(string id) => id switch
    {
        "auto" => "Automatic", "cpu" => "Processor (CPU)", "gpu" => "Graphics card (Vulkan)", "cuda" => "NVIDIA CUDA",
        "directml" => "DirectML", "rocm" => "AMD ROCm", _ => id
    };

    private Border Card(VoiceModel model)
    {
        bool active = model.Id == Settings.SelectedModel;
        var body = new StackPanel();
        var header = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var title = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = model.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        if (active) title.Children.Add(Pill("In use"));
        header.Children.Add(title);
        body.Children.Add(header);

        var tags = new List<string>();
        if (model.IsRecommended) tags.Add("Recommended");
        if (model.SupportsStreaming) tags.Add("Live words");
        if (model.SupportsTranslation) tags.Add("Translates");
        tags.Add(model.SupportedLanguages.Count > 1 ? $"{model.SupportedLanguages.Count} languages" : model.SupportedLanguages.Count == 1 ? LanguageLabel(model.SupportedLanguages[0]) : "");
        tags.Add(Size(model.SizeMb));
        body.Children.Add(new TextBlock
        {
            Text = string.Join(" · ", tags.Where(t => t.Length > 0)),
            Foreground = (Brush)Application.Current.FindResource("Muted"), FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0)
        });
        if (model.Description.Length > 0)
            body.Children.Add(new TextBlock { Text = model.Description, Style = (Style)Application.Current.FindResource("MutedText"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        body.Children.Add(Scores(model));

        if (model.IsDownloading)
        {
            var bar = new ProgressBar { Margin = new Thickness(0, 8, 0, 2), Value = model.SizeMb > 0 ? Math.Clamp(model.PartialSize / (model.SizeMb * 1024 * 1024), 0, 1) : 0 };
            var status = new TextBlock { Text = "Downloading…", Style = (Style)Application.Current.FindResource("MutedText"), FontSize = 11 };
            body.Children.Add(bar); body.Children.Add(status);
            _progress[model.Id] = (bar, status);
            actions.Children.Add(Action("Cancel", () => Apply("cancel_download", new { modelId = model.Id }, reload: true)));
        }
        else if (!model.IsDownloaded)
            actions.Children.Add(Action("Download", () => _ = DownloadAsync(model), accent: true));
        else
        {
            if (!active) actions.Children.Add(Action("Use", () => _ = UseAsync(model), accent: true));
            // Switch to another model before deleting the one in use.
            if (!active) actions.Children.Add(Action("Delete", () => _ = DeleteAsync(model)));
        }
        var card = new Border { Child = body, Padding = new Thickness(16, 14, 16, 14), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
        card.SetResourceReference(Border.BackgroundProperty, "Surface");
        if (active) card.SetResourceReference(Border.BorderBrushProperty, "Accent"); else card.BorderBrush = Brushes.Transparent;
        return card;
    }

    private static Border Pill(string text)
    {
        var label = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
        label.SetResourceReference(TextBlock.ForegroundProperty, "OnAccent");
        var pill = new Border { Child = label, CornerRadius = new CornerRadius(8), Padding = new Thickness(7, 1, 7, 2), Margin = new Thickness(8, 1, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        pill.SetResourceReference(Border.BackgroundProperty, "Accent");
        return pill;
    }

    private static string LanguageLabel(string code) => VoiceGeneralPage.LanguageName(code);

    private static string Size(double mb) => mb >= 1024 ? $"{mb / 1024:0.0} GB" : $"{mb:0} MB";

    private static FrameworkElement Scores(VoiceModel model)
    {
        var grid = new Grid { Margin = new Thickness(0, 10, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(Score("Accuracy", model.AccuracyScore, 0));
        grid.Children.Add(Score("Speed", model.SpeedScore, 1));
        return grid;

        static FrameworkElement Score(string label, double value, int column)
        {
            var panel = new StackPanel { Margin = new Thickness(column == 0 ? 0 : 8, 0, column == 0 ? 8 : 0, 0) };
            panel.Children.Add(new TextBlock { Text = label, Style = (Style)Application.Current.FindResource("MutedText"), FontSize = 10 });
            panel.Children.Add(new ProgressBar { Value = Math.Clamp(value, 0, 1), Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(panel, column);
            return panel;
        }
    }

    private static Button Action(string text, Action click, bool accent = false)
    {
        var button = new Button { Content = text, Margin = new Thickness(6, 0, 0, 0) };
        VoiceForm.Use(button, accent ? "SmallAccentButton" : "SmallButton");
        button.Click += (_, _) => click();
        return button;
    }

    private async Task DownloadAsync(VoiceModel model)
    {
        Report("");
        // The request returns when the download ends; progress arrives as events meanwhile.
        var download = TryAsync(() => Api.DownloadModelAsync(model.Id));
        _refresh.Start();
        // A first download becomes the model in use, so dictation works straight away.
        if (await download && string.IsNullOrEmpty(Settings.SelectedModel))
            await TryAsync(() => Api.SetActiveModelAsync(model.Id));
        await ReloadAsync();
    }

    private async Task UseAsync(VoiceModel model)
    {
        Report($"Loading {model.Name}…");
        if (await TryAsync(() => Api.SetActiveModelAsync(model.Id))) await ReloadAsync();
    }

    private async Task DeleteAsync(VoiceModel model)
    {
        var answer = MessageBox.Show(Window.GetWindow(this), $"Delete {model.Name}? You can download it again later.", "Kora Voice",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        if (await TryAsync(() => Api.SetAsync("delete_model", new { modelId = model.Id }))) await ReloadAsync();
    }

    private async Task RescanAsync()
    {
        if (await TryAsync(() => Api.SetAsync("rescan_local_models"))) await ReloadAsync();
    }

    public override void OnEngineEvent(string name, JsonElement payload)
    {
        if (name == "model-download-progress" && VoiceJson.Read<DownloadProgress>(payload) is { } progress
            && _progress.TryGetValue(progress.ModelId, out var row))
        {
            row.Bar.Value = Math.Clamp(progress.Percentage / 100, 0, 1);
            row.Status.Text = progress.Total > 0
                ? $"{progress.Percentage:0}% · {Size(progress.Downloaded / 1048576.0)} of {Size(progress.Total / 1048576.0)}"
                : $"{Size(progress.Downloaded / 1048576.0)}";
            return;
        }
        if (name == "model-download-failed" && payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("error", out var error))
            Report("The download failed: " + error.GetString());
        // Anything else about models (including progress for a card still drawn without a bar) redraws the list.
        if (name.StartsWith("model", StringComparison.Ordinal) && !_refresh.IsEnabled) _refresh.Start();
    }
}
