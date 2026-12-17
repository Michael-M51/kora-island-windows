using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using KoraIsland.Core;

/// <summary>The Kora Voice request channel and the engine data it returns. Registered from Program.cs.</summary>
static class VoiceTests
{
    private static void Equal<T>(T expected, T actual)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"Expected {expected}; received {actual}");
    }
    private static void True(bool value) { if (!value) throw new Exception("Expected true"); }

    // Shapes as the engine serializes them (serde, snake_case), trimmed to what the pages read.
    private const string Settings = """
        {"bindings":{"transcribe":{"id":"transcribe","name":"Transcribe","description":"Start and stop","default_binding":"ctrl+space","current_binding":"ctrl+alt+space"}},
         "push_to_talk":true,"smart_mouse_button_hold_ms":250,"audio_feedback_volume":0.4,"selected_model":"parakeet-v3","selected_microphone":null,
         "selected_channel":1,"microphone_gain_db":6.5,"selected_language":"auto","custom_words":["Kora","WPF"],
         "word_replacements":[{"from":"kora","to":"Kora"}],"post_process_enabled":true,"post_process_provider_id":"openai",
         "post_process_providers":[{"id":"openai","label":"OpenAI","base_url":"https://api.openai.com/v1","allow_base_url_edit":false,"models_endpoint":"/models","supports_structured_output":true}],
         "post_process_api_keys":{"openai":"sk-test"},"post_process_models":{"openai":"gpt-5"},
         "post_process_prompts":[{"id":"default","name":"Clean up","prompt":"Fix it: ${output}"}],"post_process_selected_prompt_id":"default",
         "paste_method":"ctrl_v","keyboard_implementation":"kora_keys","transcribe_gpu_device":-1,"pre_roll_ms":300,"vad_enabled":true,"future_field":{"x":1}}
        """;

    public static void Register(Action<string, Action> test)
    {
        test("voice reply carries the request id and value", () =>
        {
            var message = DictationMessage.Parse("{\"t\":\"reply\",\"id\":7,\"ok\":{\"a\":1}}")!;
            Equal(DictationMessageKind.Reply, message.Kind); Equal(7L, message.Id); True(message.Error is null);
            Equal(1, message.Payload.GetProperty("a").GetInt32());
        });
        test("voice reply keeps its payload after the line is gone", () =>
        {
            var message = DictationMessage.Parse("{\"t\":\"reply\",\"id\":1,\"ok\":[1,2,3]}")!;
            GC.Collect(); Equal(3, message.Payload.GetArrayLength());
        });
        test("voice reply with no value is an empty success", () =>
        {
            var message = DictationMessage.Parse("{\"t\":\"reply\",\"id\":2,\"ok\":null}")!;
            Equal(JsonValueKind.Null, message.Payload.ValueKind); True(message.Error is null);
        });
        test("voice error reply carries the message", () =>
        {
            var message = DictationMessage.Parse("{\"t\":\"reply\",\"id\":8,\"err\":\"No such model\"}")!;
            Equal(8L, message.Id); Equal("No such model", message.Error);
        });
        test("voice event carries its name and payload", () =>
        {
            var message = DictationMessage.Parse("{\"t\":\"event\",\"n\":\"model-download-progress\",\"v\":{\"model_id\":\"x\",\"percentage\":42.5}}")!;
            Equal(DictationMessageKind.Event, message.Kind); Equal("model-download-progress", message.Name);
            Equal(42.5, VoiceJson.Read<DownloadProgress>(message.Payload)!.Percentage);
        });
        foreach (var bad in new[] { "{\"t\":\"reply\",\"ok\":1}", "{\"t\":\"reply\",\"id\":\"7\",\"ok\":1}", "{\"t\":\"reply\",\"id\":7}", "{\"t\":\"event\",\"v\":1}", "{\"t\":\"event\",\"n\":5}" })
        {
            string captured = bad; test("voice parser ignores [" + bad + "]", () => True(DictationMessage.Parse(captured) is null));
        }
        test("voice request serializes method and snake_case parameters", () =>
        {
            Equal("{\"id\":7,\"m\":\"change_ptt_setting\",\"p\":{\"enabled\":true}}", VoiceProtocol.Request(7, "change_ptt_setting", new { enabled = true }));
            Equal("{\"id\":9,\"m\":\"download_model\",\"p\":{\"model_id\":\"parakeet-v3\"}}", VoiceProtocol.Request(9, "download_model", new { modelId = "parakeet-v3" }));
        });
        test("voice request without parameters sends an empty object", () =>
            Equal("{\"id\":1,\"m\":\"get_app_settings\",\"p\":{}}", VoiceProtocol.Request(1, "get_app_settings", null)));
        test("voice profiles preserve a separate style prompt and detect older engines", () =>
        {
            using var current = JsonDocument.Parse("""{"dictation_profile":"business_casual","transcription_prompt":"Your example"}""");
            var settings = VoiceJson.Read<VoiceSettings>(current.RootElement)!;
            Equal("business_casual", settings.DictationProfile);
            Equal("Your example", settings.TranscriptionPrompt);
            Equal("""{"id":5,"m":"change_dictation_profile_setting","p":{"profile":"business_casual"}}""",
                VoiceProtocol.Request(5, "change_dictation_profile_setting", new { profile = settings.DictationProfile }));
            using var legacy = JsonDocument.Parse(Settings);
            True(VoiceJson.Read<VoiceSettings>(legacy.RootElement)!.DictationProfile is null);
        });
        test("voice request keeps explicit nulls", () =>
            Equal("{\"id\":3,\"m\":\"set_selected_channel\",\"p\":{\"channel\":null}}", VoiceProtocol.Request(3, "set_selected_channel", new { channel = (int?)null })));
        test("voice request nests records in engine field names", () =>
            Equal("{\"id\":4,\"m\":\"update_word_replacements\",\"p\":{\"replacements\":[{\"from\":\"kora\",\"to\":\"Kora\"}]}}",
                VoiceProtocol.Request(4, "update_word_replacements", new { replacements = new[] { new WordReplacement("kora", "Kora") } })));
        test("voice hello carries the engine version", () => Equal("0.9.8", DictationMessage.Parse("{\"t\":\"hello\",\"v\":\"0.9.8\"}")!.Text));
        test("voice command pipe sits next to the event pipe", () => Equal("kora-island-abc-cmd", VoiceProtocol.CommandPipe("kora-island-abc")));
        test("voice settings parse the engine store", () =>
        {
            var s = VoiceJson.Read<VoiceSettings>(JsonDocument.Parse(Settings).RootElement)!;
            True(s.PushToTalk); Equal(250L, s.SmartMouseButtonHoldMs); Equal("parakeet-v3", s.SelectedModel); True(s.SelectedMicrophone is null);
            Equal(1, s.SelectedChannel); Equal(6.5, s.MicrophoneGainDb); Equal("ctrl+alt+space", s.Bindings["transcribe"].CurrentBinding);
            Equal("Kora", s.WordReplacements[0].To);
            Equal(-1, s.TranscribeGpuDevice);
            Equal(300L, s.PreRollMs); True(s.VadEnabled); Equal("ctrl_v", s.PasteMethod);
        });
        test("Settings_ignore_retired_cloud_fields", () =>
        {
            var s = VoiceJson.Read<VoiceSettings>(JsonDocument.Parse(Settings).RootElement) ?? throw new Exception("Expected voice settings");
            Equal("auto", s.SelectedLanguage); Equal("Kora", s.CustomWords[0]);
            using var current = JsonDocument.Parse(JsonSerializer.Serialize(s, VoiceJson.Options));
            True(!current.RootElement.EnumerateObject().Any(p => p.Name.StartsWith("post_process", StringComparison.Ordinal)));
        });
        test("voice settings fill in missing fields", () =>
        {
            var s = VoiceJson.Read<VoiceSettings>(JsonDocument.Parse("{}").RootElement)!;
            Equal(0, s.Bindings.Count); Equal(0, s.CustomWords.Count); Equal("", s.SelectedModel);
        });
        test("voice models parse sizes, scores and flags", () =>
        {
            var models = VoiceJson.Read<List<VoiceModel>>(JsonDocument.Parse("""
                [{"id":"parakeet-v3","name":"Parakeet V3","description":"Fast","filename":"p","source":"Local","size_mb":478,"is_downloaded":true,
                  "is_downloading":false,"partial_size":0,"is_directory":true,"engine_type":"Parakeet","accuracy_score":0.8,"speed_score":0.9,
                  "supports_translation":false,"is_recommended":true,"supported_languages":["en","de"],"supports_language_selection":true,
                  "is_custom":false,"supports_streaming":false,"supports_language_detection":true},
                 {"id":"big","name":"Big","description":"","filename":"b","source":{"Url":{"url":"u","sha256":null}},"size_mb":3100,"is_downloaded":false,
                  "is_downloading":true,"partial_size":1048576,"engine_type":"TranscribeCpp","accuracy_score":0.95,"speed_score":0.3}]
                """).RootElement)!;
            Equal(2, models.Count); True(models[0].IsDownloaded && models[0].IsRecommended); Equal(478.0, models[0].SizeMb);
            Equal(2, models[0].SupportedLanguages.Count); True(models[1].IsDownloading); Equal(1048576L, models[1].PartialSize);
        });
        test("voice history page parses entries and paging", () =>
        {
            var page = VoiceJson.Read<VoiceHistoryPage>(JsonDocument.Parse("""
                {"entries":[{"id":12,"file_name":"voice-1.wav","timestamp":1790000000,"saved":true,"title":"Sep 28","transcription_text":"raw",
                  "post_processed_text":"Polished.","post_process_prompt":null,"post_process_requested":true}],"has_more":true}
                """).RootElement)!;
            True(page.HasMore); Equal(12L, page.Entries[0].Id); Equal("Polished.", page.Entries[0].Text); True(page.Entries[0].Saved);
        });
        test("voice history text falls back to the raw transcript", () =>
            Equal("raw", new VoiceHistoryEntry { TranscriptionText = "raw", PostProcessedText = " " }.Text));
        test("voice history update names its action", () =>
        {
            var update = VoiceJson.Read<VoiceHistoryUpdate>(JsonDocument.Parse("{\"action\":\"toggled\",\"id\":5,\"saved\":false}").RootElement)!;
            Equal("toggled", update.Action); Equal(5L, update.Id); Equal(false, update.Saved);
        });
        test("voice key capture event parses", () =>
        {
            var e = VoiceJson.Read<KeyCaptureEvent>(JsonDocument.Parse("{\"modifiers\":[\"ctrl\"],\"key\":\"space\",\"is_key_down\":true,\"hotkey_string\":\"ctrl+space\"}").RootElement)!;
            True(e.IsKeyDown); Equal("ctrl+space", e.HotkeyString); Equal("space", e.Key);
        });
        test("voice read returns null for the wrong shape", () => True(VoiceJson.Read<VoiceHistoryPage>(JsonDocument.Parse("[1]").RootElement) is null));
        test("voice binding labels read like Kora's own shortcuts", () =>
        {
            Equal("Ctrl+Alt+Space", VoiceBindingText.Display("ctrl+alt+space")); Equal("Right Alt", VoiceBindingText.Display("alt_right"));
            Equal("Mouse X1", VoiceBindingText.Display("mousex1")); Equal("Not set", VoiceBindingText.Display(""));
        });
        test("voice system shortcuts compose in the engine's order", () =>
        {
            Equal("ctrl+shift+f13", VoiceBindingText.Compose(true, false, true, false, "f13"));
            Equal("ctrl+alt+shift+super+space", VoiceBindingText.Compose(true, true, true, true, "space"));
            Equal("a", VoiceBindingText.Compose(false, false, false, false, "a"));
        });
        test("voice history time reads the engine's seconds", () =>
            Equal(new DateTimeOffset(2026, 9, 21, 14, 13, 20, TimeSpan.Zero), new VoiceHistoryEntry { Timestamp = 1790000000 }.When));
    }
}
