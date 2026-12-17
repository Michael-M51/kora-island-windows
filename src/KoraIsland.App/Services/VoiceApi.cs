using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using KoraIsland.Core;

namespace KoraIsland.App.Services;

/// <summary>
/// Typed calls into Kora Voice for the voice pages and the Voice tab. Setters apply at once in the engine,
/// which persists them; nothing here is stored by Kora. Failures throw <see cref="VoiceEngineException"/>.
/// </summary>
internal sealed class VoiceApi(VoiceChannel channel)
{
    /// <summary>For work the engine reports through events (downloads, meeting transcription).</summary>
    private static readonly TimeSpan Unbounded = Timeout.InfiniteTimeSpan;
    private static readonly TimeSpan ModelLoad = TimeSpan.FromMinutes(3);

    public Task<JsonElement> CallAsync(string method, object? parameters = null, TimeSpan? timeout = null, CancellationToken cancel = default) =>
        channel.RequestAsync(method, parameters, timeout ?? VoiceChannel.DefaultTimeout, cancel);

    /// <summary>Changes a setting; the engine validates and saves it.</summary>
    public async Task SetAsync(string method, object? parameters = null) => await CallAsync(method, parameters);

    public async Task<T> GetAsync<T>(string method, object? parameters = null, TimeSpan? timeout = null) where T : class =>
        VoiceJson.Read<T>(await CallAsync(method, parameters, timeout))
        ?? throw new VoiceEngineException("Kora Voice sent an answer Kora couldn't read.");

    public Task<VoiceSettings> SettingsAsync() => GetAsync<VoiceSettings>("get_app_settings");
    public Task<List<VoiceModel>> ModelsAsync() => GetAsync<List<VoiceModel>>("get_available_models");
    public Task<List<AudioDevice>> MicrophonesAsync() => GetAsync<List<AudioDevice>>("get_available_microphones");
    public Task<List<AudioDevice>> OutputDevicesAsync() => GetAsync<List<AudioDevice>>("get_available_output_devices");
    public Task<VoiceAccelerators> AcceleratorsAsync() => GetAsync<VoiceAccelerators>("get_available_accelerators", timeout: TimeSpan.FromSeconds(30));
    public Task<ModelLoadStatus> ModelLoadStatusAsync() => GetAsync<ModelLoadStatus>("get_model_load_status");
    public Task<MicrophonePermission> MicrophonePermissionAsync() => GetAsync<MicrophonePermission>("get_windows_microphone_permission_status");
    public Task<SystemAudioSupport> SystemAudioAsync() => GetAsync<SystemAudioSupport>("check_system_audio_support");

    public async Task<int> ChannelsAsync(string device) => (await CallAsync("get_microphone_channels", new { deviceName = device })).GetInt32();
    public async Task<string> TextAsync(string method) => (await CallAsync(method)).GetString() ?? "";
    public async Task<bool> FlagAsync(string method) => (await CallAsync(method)).ValueKind == JsonValueKind.True;

    public Task<BindingResponse> ChangeBindingAsync(string id, string binding) => GetAsync<BindingResponse>("change_binding", new { id, binding });
    public Task<BindingResponse> ResetBindingAsync(string id) => GetAsync<BindingResponse>("reset_binding", new { id });

    public Task DownloadModelAsync(string modelId) => CallAsync("download_model", new { modelId }, Unbounded);
    public Task SetActiveModelAsync(string modelId) => CallAsync("set_active_model", new { modelId }, ModelLoad);

    public Task<VoiceHistoryPage> HistoryAsync(long? cursor, int limit) =>
        GetAsync<VoiceHistoryPage>("get_history_entries", new { cursor, limit });
    public Task RetryAsync(long id) => CallAsync("retry_history_entry_transcription", new { id }, Unbounded);
    public async Task<string> AudioPathAsync(long id) => (await CallAsync("get_history_audio_path", new { id })).GetString() ?? "";

    public Task StartMeetingAsync() => CallAsync("start_meeting_recording", new { deviceName = (string?)null });
    public Task<MeetingResult> StopMeetingAsync() => GetAsync<MeetingResult>("stop_meeting_recording", timeout: Unbounded);
}
