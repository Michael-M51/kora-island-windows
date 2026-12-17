using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using KoraIsland.App.Services;
using KoraIsland.Core;

namespace KoraIsland.App.ViewModels;

internal sealed partial class IslandViewModel
{
    private static Visibility Show(bool value) => value ? Visibility.Visible : Visibility.Collapsed;

    // Compact extras
    public Visibility MicDotVisibility => Show(App.Settings.MicIndicator && App.Mic.InUse && !Dictating);
    public string MicDotTip => "Microphone in use: " + string.Join(", ", App.Mic.Apps);
    private string WeatherShort => App.Settings.WeatherEnabled && App.WeatherNow is { } w ? w.Short : "";
    private string WeatherPrefix => WeatherShort.Length > 0 ? WeatherShort + " · " : "";
    // Hovered or opened, the header has a centered clock with seconds, so the tail drops its own.
    private bool CornerClock => App.State.Mode is IslandMode.Preview or IslandMode.Expanded;
    public Visibility ClockVisibility => Show(CornerClock);

    // Lyrics
    private int LyricIndex => App.CurrentLyrics.Count == 0 ? -1 : Lyrics.IndexAt(App.CurrentLyrics, TimeSpan.FromSeconds(Math.Max(0, _position - MediaMinimum)));
    public string CurrentLyric => LyricIndex >= 0 ? App.CurrentLyrics[LyricIndex].Text : "";
    public string NextLyric => LyricIndex + 1 < App.CurrentLyrics.Count ? App.CurrentLyrics[LyricIndex + 1].Text : "";
    public Visibility LyricsVisibility => Show(App.Settings.LyricsEnabled && App.CurrentLyrics.Count > 0);
    public Visibility MediaStatusVisibility => Show(LyricsVisibility != Visibility.Visible);

    // The recording pill (shown in the preview area while dictating). Meter, status and timer are drawn by the window.
    private bool HudShown => Dictating && App.State.Mode == IslandMode.Preview;
    public Visibility DictationHudVisibility => Show(HudShown);
    internal bool HasLandscape => App.Settings.Landscape != "Off";
    internal bool PreviewLake => App.State.Mode == IslandMode.Preview && HasLandscape && Alert is null && !Dictating
        && !PreviewMedia && !LiveCard;
    internal int PreviewHeight => LiveCard ? -1 : PreviewLake ? 158 : PreviewMedia ? 136 : LiveWords ? 156 : 124;
    public Visibility GenericPreviewVisibility => Show(!HudShown && !PreviewMedia && !LiveCard && !PreviewLake);
    public Visibility LakePreviewVisibility => Show(PreviewLake);
    public Visibility LakePlayerVisibility => Show(!Playing && HasLandscape);
    // A streaming model's words so far, at the top of the pill; the totals step aside for them. Other models send none.
    public bool LiveWords => HudShown && App.Dictation.LiveText.Length > 0;
    public Visibility LiveWordsVisibility => Show(LiveWords);
    public Visibility HudTotalsVisibility => Show(!LiveWords);
    public string LiveWordsText => DictationMessage.Tail(App.Dictation.LiveText, 160);

    // The translate shortcut's card: what the translator is doing, the words as they come, then Copy and Replace.
    public bool LiveCard => App.Live is not null && App.State.Mode == IslandMode.Preview && !Dictating;
    public Visibility LiveCardVisibility => Show(LiveCard);
    public string LiveLabel => App.Live?.Label ?? "";
    public string LiveTargetName => (TranslationLanguages.Find(App.Live?.Target) ?? App.TranslationTarget).Name;
    public bool CanChangeLiveTarget => App.TranslatorReady && App.Live is { Original.Length: > 0 };
    public string LiveStage => App.Live is { Status: TranslationStatus.Failed } ? "" : App.LiveStage;
    public Visibility LiveStageVisibility => Show(LiveStage.Length > 0);
    public string LiveText => App.Live switch { { Status: TranslationStatus.Failed, Error: var error } => error, { Text: var text } => text, _ => "" };
    public double LiveTextOpacity => App.Live is { Status: TranslationStatus.Failed } ? 0.75 : 1;
    public Visibility LiveWorkingVisibility => Show(App.Live is { Status: TranslationStatus.Working });
    public Visibility LiveActionsVisibility => Show(App.Live is { Status: TranslationStatus.Done });
    public string LiveCloseLabel => App.Live is { Status: TranslationStatus.Working } ? "Stop translating" : "Close the translation";

    // Hover preview while music plays: big cover, title, artist and the current lyric.
    public bool PreviewMedia => Alert is null && !Dictating && !Timing && Playing && App.Live is null;
    public Visibility PreviewMediaVisibility => Show(PreviewMedia);
    public Visibility PreviewLyricVisibility => Show(CurrentLyric.Length > 0);
    public Visibility HudListeningVisibility => Show(App.Dictation.State == DictationState.Listening);
    public Visibility HudWorkingVisibility => Show(App.Dictation.State is DictationState.Transcribing);
    public string HudWorkingLabel => "Transcribing…";
    public string HudWords => Voice is { } v ? HudFormat.Compact(v.Words) : "—";
    public string HudSaved => Voice is { } v ? HudFormat.Saved(v.Saved) : "—";
    public string HudDictations => Voice is { } v ? HudFormat.Compact(v.Dictations) : "—";

    // Dictation productivity, in the engine's own formats
    private DictationStats? Voice => App.Dictation.Stats;
    public Visibility VoiceStatsVisibility => Show(Voice is not null);
    public string VoiceWords => Voice?.Words.ToString("N0") ?? "";
    public string VoiceSaved => Voice is { } v ? DictationStats.Duration(v.Saved) : "";
    public string VoiceDictations => Voice?.Dictations.ToString("N0") ?? "";
    public string VoiceAverage => Voice?.AverageWords.ToString("0.#") ?? "";
    public string VoiceToday => Voice is { } t
        ? $"Today: {t.WordsToday:N0} words · {DictationStats.Duration(t.SavedToday)} saved · {t.DictationsToday:N0} dictations" : "";

    // Weather. The level bars take the clock's place while music plays, so hovering shows the temperature beside them.
    public string HoverWeather => App.WeatherNow?.Short ?? "";
    public Visibility HoverWeatherVisibility => Show(App.State.Mode == IslandMode.Preview && BarsVisibility == Visibility.Visible
        && App.Settings.WeatherEnabled && App.WeatherNow is not null);
    public Visibility WeatherVisibility => Show(App.WeatherNow is not null);
    internal int WeatherHeight => App.WeatherNow is null ? 330 : 560;
    public string WeatherTemp => App.WeatherNow is { } w ? $"{Math.Round(w.Temperature) + 0.0}{w.Unit}" : "";
    public string WeatherText => App.WeatherNow?.Condition.Text ?? "";
    public WeatherIcon? WeatherIcon => App.WeatherNow?.Condition.Icon;
    public string WeatherRange => App.WeatherNow is { } w ? $"High {Forecast.Degrees(w.High)} · Low {Forecast.Degrees(w.Low)}" : "";
    public string WeatherFeels => App.WeatherNow is { } w ? "Feels like " + Forecast.Degrees(w.FeelsLike) : "";
    public string WeatherPlace => App.WeatherNow?.Place ?? "";
    public string WeatherStatus => App.WeatherStatus;
    public IReadOnlyList<WeatherSnapshot> WeatherOthers => App.WeatherOthers;
    public Visibility WeatherOthersVisibility => Show(App.WeatherOthers.Count > 0);
    // The lists live in the snapshot, so bindings see the same instance until the next fetch and don't redraw each second.
    public IReadOnlyList<HourForecast> WeatherHours => App.WeatherNow?.Hours ?? Array.Empty<HourForecast>();
    public IReadOnlyList<DayForecast> WeatherDays => App.WeatherNow?.Days ?? Array.Empty<DayForecast>();
    public Visibility WeatherHoursVisibility => Show(WeatherHours.Count > 0);
    public Visibility WeatherDaysVisibility => Show(WeatherDays.Count > 0);

    public bool WeatherSelected => App.State.Module == IslandModule.Weather;
    public Visibility WeatherPanelVisibility => Panel(IslandModule.Weather);
}
