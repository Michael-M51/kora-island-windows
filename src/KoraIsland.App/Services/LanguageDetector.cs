using System;
using System.Linq;
using KoraIsland.Core;
using Panlingo.LanguageIdentification.FastText;

namespace KoraIsland.App.Services;

/// <summary>
/// Names the language of copied text with fastText's compact language-ID model (lid.176, under 1 MB, in the app).
/// Loaded on first use; detection is in-process and takes well under a millisecond.
/// </summary>
internal sealed class LanguageDetector : IDisposable
{
    private readonly object _lock = new();
    private FastTextDetector? _detector;
    private bool _failed;

    public LanguageGuess? Detect(string text)
    {
        lock (_lock)
        {
            if (_failed) return null;
            try
            {
                if (_detector is null)
                {
                    _detector = new FastTextDetector();
                    _detector.LoadDefaultModel();
                }
                // fastText reads one line at a time.
                var line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
                var top = _detector.Predict(line, count: 1).FirstOrDefault();
                return top is null ? null : new LanguageGuess(top.Label.Replace("__label__", ""), top.Probability);
            }
            catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or InvalidOperationException or System.IO.IOException)
            {
                // Without detection the Translate button still works; only automatic translation stops.
                _failed = true; AppLog.Write("Translator.Detector", e);
                return null;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock) { _detector?.Dispose(); _detector = null; }
    }
}
