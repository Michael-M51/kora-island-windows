using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using KoraIsland.Core;

static class TranslationTests
{
    private static void Equal<T>(T expected, T actual)
    { if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}"); }
    private static void True(bool value, string what = "Expected true") { if (!value) throw new Exception(what); }
    private static TranslationLanguage Lang(string code) => TranslationLanguages.Find(code) ?? throw new Exception("No language " + code);
    private static TranslationSkip Gate(string text, string? guess, double probability = 0.95, string target = "en") =>
        TranslationGate.Check(text, guess is null ? null : new LanguageGuess(guess, probability), Lang(target));

    public static void Register(Action<string, Action> test)
    {
        test("translation languages cover the major languages once each", () =>
        {
            Equal(20, TranslationLanguages.All.Count);
            Equal(TranslationLanguages.All.Count, TranslationLanguages.All.Select(l => l.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
            foreach (var code in new[] { "en", "es", "fr", "de", "it", "pt", "nl", "pl", "ru", "uk", "tr", "ar", "hi", "zh-Hans", "zh-Hant", "ja", "ko", "vi", "id", "th" })
                True(TranslationLanguages.Find(code) is not null, "Missing " + code);
        });
        test("language lookup accepts regional and detector codes", () =>
        {
            Equal("pt", Lang("pt-BR").Code); Equal("en", Lang("EN-gb").Code); Equal("zh-Hans", Lang("zh").Code);
            Equal("zh-Hans", Lang("zh-CN").Code); Equal("zh-Hant", Lang("zh-TW").Code); Equal("zh-Hant", Lang("zh-HK").Code);
            Equal("id", Lang("in").Code); True(TranslationLanguages.Find("xx") is null); True(TranslationLanguages.Find("") is null); True(TranslationLanguages.Find(null) is null);
        });
        test("the default target follows the Windows display language", () =>
        {
            Equal("de", TranslationLanguages.Resolve("", new CultureInfo("de-AT")).Code);
            Equal("zh-Hant", TranslationLanguages.Resolve("", new CultureInfo("zh-TW")).Code);
            Equal("en", TranslationLanguages.Resolve("", new CultureInfo("sw-KE")).Code);
            Equal("ja", TranslationLanguages.Resolve("ja", new CultureInfo("de-DE")).Code);
            Equal("en", TranslationLanguages.Resolve("nonsense", new CultureInfo("sw-KE")).Code);
        });
        test("foreign prose is translated automatically", () =>
        {
            Equal(TranslationSkip.None, Gate("¿Me pasas la sal, por favor?", "es"));
            Equal(TranslationSkip.None, Gate("Hola", "es", 0.81));
            Equal(TranslationSkip.None, Gate("谢谢你的帮助", "zh"));
            Equal(TranslationSkip.None, Gate("Thanks for the help", "en", 0.96, target: "de"));
        });
        test("text already in the target language is left alone", () =>
        {
            Equal(TranslationSkip.AlreadyTarget, Gate("Thanks for the help yesterday", "en"));
            Equal(TranslationSkip.AlreadyTarget, Gate("Danke für die Hilfe", "de", target: "de"));
            Equal(TranslationSkip.AlreadyTarget, Gate("Obrigado pela ajuda", "pt", target: "pt"));
        });
        test("simplified and traditional chinese are told apart", () =>
        {
            Equal(TranslationSkip.AlreadyTarget, Gate("这个方案有点悬，我们再讨论一下吧。", "zh", target: "zh-Hans"));
            Equal(TranslationSkip.None, Gate("這個方案有點懸，我們再討論一下吧。", "zh", target: "zh-Hans"));
            Equal(TranslationSkip.AlreadyTarget, Gate("請於週五前回覆這封郵件。", "zh", target: "zh-Hant"));
            Equal(TranslationSkip.None, Gate("请于周五前回复这封邮件。", "zh", target: "zh-Hant"));
            Equal(ChineseScript.Simplified, TranslationGate.Script("这是我们的会议"));
            Equal(ChineseScript.Traditional, TranslationGate.Script("這是我們的會議"));
            Equal(ChineseScript.Unknown, TranslationGate.Script("好"));
        });
        test("unsure, unsupported and missing guesses are skipped", () =>
        {
            Equal(TranslationSkip.Unsure, Gate("merci", "fr", 0.32));
            Equal(TranslationSkip.Unsure, Gate("Bom dia", null));
            Equal(TranslationSkip.Unsupported, Gate("Kiitos avusta, nähdään huomenna.", "fi"));
        });
        test("urls, paths, code, numbers and secrets are not prose", () =>
        {
            foreach (var text in new[] {
                "https://example.com/path?q=1", "www.example.com/hola", "someone@example.com", @"C:\Users\Sample\Documents\informe.docx", "/usr/local/bin/script.sh",
                "const x = foo(bar);", "if (a) { b(); }", "<div class=\"hola\">", "SELECT * FROM users;", "48213", "+1 (555) 010-2233", "12.5%",
                "hT9#kq2!Zx", "ghp_8sd7f6g5h4j3k2l1", "a3f9c2e1b7d84f00", "OK", "#", "" })
                Equal(TranslationSkip.NotProse, Gate(text, "es"));
        });
        test("too long text waits for the translate button", () =>
        {
            var text = string.Concat(Enumerable.Repeat("Hola, ¿cómo estás? ", 200));
            True(text.Length > TranslationGate.MaxAutoLength);
            Equal(TranslationSkip.TooLong, Gate(text, "es"));
            Equal(TranslationSkip.None, TranslationGate.CheckManual(text));
            Equal(TranslationSkip.TooLong, TranslationGate.CheckManual(new string('a', TranslationGate.MaxManualLength + 1)));
            Equal(TranslationSkip.NotProse, TranslationGate.CheckManual("   "));
        });
        test("the reply budget fits the model's context even for the longest text", () =>
        {
            Equal(128, TranslationGate.MaxReplyTokens("Hola"));
            foreach (var length in new[] { 100, 2000, TranslationGate.MaxManualLength })
            {
                var text = new string('字', length);
                int reply = TranslationGate.MaxReplyTokens(text);
                True(reply >= Math.Min(length * 2 + 64, 512), $"Reply budget {reply} for {length} characters is too small");
                True(length * 2 + 256 + reply <= TranslationGate.ContextTokens, $"{length} characters overflow the context");
            }
        });
        test("short phrases are always marked as possibly ambiguous", () =>
        {
            Equal(TranslationQuality.ShortPhrase, TranslationConfidence.Assess("banco", new[] { -0.01, -0.02 }));
            Equal(TranslationQuality.ShortPhrase, TranslationConfidence.Assess("Bom dia", new[] { -0.01 }));
            Equal(TranslationQuality.ShortPhrase, TranslationConfidence.Assess("谢谢", new[] { -0.01 }));
        });
        test("low model confidence asks for a check", () =>
        {
            var sentence = "Estoy hasta las narices de esta lluvia y quiero irme a casa.";
            Equal(TranslationQuality.Good, TranslationConfidence.Assess(sentence, new[] { -0.01, -0.2, -0.05, -0.3 }));
            Equal(TranslationQuality.Check, TranslationConfidence.Assess(sentence, new[] { -0.01, TranslationConfidence.WeakToken - 0.1, -0.05 }));
            Equal(TranslationQuality.Check, TranslationConfidence.Assess(sentence, Enumerable.Repeat(TranslationConfidence.WeakMean - 0.05, 12).ToArray()));
            Equal(TranslationQuality.Check, TranslationConfidence.Assess(sentence, Array.Empty<double>()));
        });
        test("the prompt names both languages and carries the text untouched", () =>
        {
            var prompt = TranslationPrompt.Build("  Hola {name}\n¿Qué tal?  ", Lang("es"), Lang("en"));
            True(prompt.Contains("西班牙语") && prompt.Contains("英语"), prompt);
            True(prompt.EndsWith("Hola {name}\n¿Qué tal?"), prompt);
            var auto = TranslationPrompt.Build("Hola", null, Lang("zh-Hant"));
            True(auto.Contains("繁体中文") && !auto.Contains("西班牙语"), auto);
        });
        test("the model's answer is cleaned of thinking and wrapping", () =>
        {
            Equal("Hello", TranslationPrompt.Clean("<think>\n\n</think>\n\nHello"));
            Equal("Hello", TranslationPrompt.Clean("  Hello \n"));
            Equal("Hello", TranslationPrompt.Clean("<think>Let me see</think>Hello"));
            Equal("", TranslationPrompt.Clean("<think>unfinished"));
        });
        test("clip translations keep the newest result per clip", () =>
        {
            var book = TranslationBook.Empty;
            var working = book.Start("c1", "es", "en");
            Equal(TranslationStatus.Working, working.Get("c1")!.Status);
            True(book.Get("c1") is null, "The original book must not change");
            var done = working.Finish("c1", "Hello", TranslationQuality.Good);
            Equal("Hello", done.Get("c1")!.Text); Equal(TranslationStatus.Done, done.Get("c1")!.Status);
            var failed = done.Start("c2", "de", "en").Fail("c2", "The translator stopped.");
            Equal(TranslationStatus.Failed, failed.Get("c2")!.Status); Equal("The translator stopped.", failed.Get("c2")!.Error);
            var kept = failed.Keep(new[] { "c2" });
            True(kept.Get("c1") is null); True(kept.Get("c2") is not null);
            Equal(done, done.Finish("missing", "x", TranslationQuality.Good));
        });
        test("translation settings are normalized", () =>
        {
            var s = new AppSettings { TranslationTarget = "  JA " }.Normalize();
            Equal("ja", s.TranslationTarget);
            Equal("", new AppSettings { TranslationTarget = "klingon" }.Normalize().TranslationTarget);
            Equal("zh-Hant", new AppSettings { TranslationTarget = "zh-tw" }.Normalize().TranslationTarget);
            True(!new AppSettings().TranslationEnabled, "Translation must be off until turned on");
            True(!new AppSettings().TranslationAuto, "Translating every copy is opt-in; the hotkey is the main way in");
        });
        test("translating the selection is a shortcut you can set", () =>
        {
            True(Shortcuts.Actions.Contains(LiveTranslation.ShortcutAction));
            Equal("Ctrl+Alt+T", LiveTranslation.DefaultShortcut);
        });
        test("a live translation streams, finishes and keeps the original", () =>
        {
            var live = LiveTranslation.Start("Hola amigo", "es", "en");
            Equal(TranslationStatus.Working, live.Status); Equal("", live.Text); Equal("Hola amigo", live.Original);
            var streaming = live.Stream("Hello");
            Equal("Hello", streaming.Text); Equal(TranslationStatus.Working, streaming.Status); Equal("", live.Text);
            var done = streaming.Stream("Hello friend").Finish("Hello friend", TranslationQuality.Good);
            Equal(TranslationStatus.Done, done.Status); Equal("Hello friend", done.Text);
            var failed = live.Fail("The translator stopped.");
            Equal(TranslationStatus.Failed, failed.Status); Equal("The translator stopped.", failed.Error);
        });
        test("the live label names both languages, or only the target when unsure", () =>
        {
            Equal("ES → EN", LiveTranslation.Start("Hola", "es", "en").Label);
            Equal("→ EN", LiveTranslation.Start("Hola", "", "en").Label);
            Equal("ZH → JA", LiveTranslation.Start("你好", "zh-Hant", "ja").Label);
        });
    }
}
