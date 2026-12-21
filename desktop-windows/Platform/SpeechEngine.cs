using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Saathi.Windows.Core;

namespace Saathi.Windows.Platform;

public interface ISpeechEngine
{
    void Speak(string text);
    void Stop();
}

/// <summary>
/// On-device spoken replies using Windows built-in SAPI.SpVoice COM (zero NuGet packages, offline).
/// </summary>
public sealed class SystemSpeechEngine : ISpeechEngine
{
    private dynamic? _voice;
    private readonly int _rate; // SAPI scale -10..+10
    private readonly string? _voiceName;
    private const int SVSFlagsAsync = 1;
    private const int SVSFPurgeBeforeSpeak = 2;

    public SystemSpeechEngine(string? voiceName = null, double rate01 = 0.5)
    {
        _voiceName = voiceName;
        _rate = (int)Math.Round(Math.Clamp(rate01, 0, 1) * 12 - 6);
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (type != null)
            {
                _voice = Activator.CreateInstance(type);
                if (_voice != null)
                {
                    _voice.Rate = _rate;
                    if (!string.IsNullOrEmpty(_voiceName))
                    {
                        var tokens = _voice.GetVoices();
                        for (int i = 0; i < (int)tokens.Count; i++)
                        {
                            var tok = tokens.Item(i);
                            if (string.Equals((string)tok.GetDescription(), _voiceName, StringComparison.OrdinalIgnoreCase))
                            {
                                _voice.Voice = tok;
                                break;
                            }
                        }
                    }
                }
            }
        }
        catch { _voice = null; }
    }

    public void Speak(string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0 || _voice == null) return;
        try { _voice!.Speak(t, SVSFlagsAsync); } catch { }
    }

    public void Stop()
    {
        if (_voice == null) return;
        try { _voice!.Speak("", SVSFlagsAsync | SVSFPurgeBeforeSpeak); } catch { }
    }

    public static List<string> InstalledVoices()
    {
        var list = new List<string>();
        try
        {
            var type = Type.GetTypeFromProgID("SAPI.SpVoice");
            if (type == null) return list;
            dynamic? v = Activator.CreateInstance(type);
            if (v == null) return list;
            var tokens = v.GetVoices();
            for (int i = 0; i < (int)tokens.Count; i++)
                list.Add((string)tokens.Item(i).GetDescription());
        }
        catch { }
        return list;
    }
}

/// <summary>
/// Optional cloud TTS via OpenAI /v1/audio/speech (PCM 24 kHz mono), falling back to Windows SAPI.
/// </summary>
public sealed class OpenAISpeechEngine : ISpeechEngine
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };
    private readonly string _apiKey;
    private readonly string _voice;
    private readonly ISpeechEngine _fallback;
    private readonly VoicePlayer _player = new();
    private CancellationTokenSource? _cts;

    public OpenAISpeechEngine(string apiKey, string voice, ISpeechEngine fallback)
    {
        _apiKey = apiKey;
        _voice = SpeechSettings.CloudVoices.Contains(voice) ? voice : "alloy";
        _fallback = fallback;
    }

    public void Speak(string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0) return;
        Stop();
        var cts = new CancellationTokenSource();
        _cts = cts;
        _ = Task.Run(async () =>
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/speech");
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
                var body = JsonSerializer.Serialize(new
                {
                    model = "gpt-4o-mini-tts",
                    input = t,
                    voice = _voice,
                    response_format = "pcm"
                });
                req.Content = new StringContent(body, Encoding.UTF8, "application/json");
                using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                if (!resp.IsSuccessStatusCode) { _fallback.Speak(t); return; }
                var pcm = await resp.Content.ReadAsByteArrayAsync(cts.Token);
                if (!cts.IsCancellationRequested) _player.Play(pcm);
            }
            catch (OperationCanceledException) { }
            catch { _fallback.Speak(t); }
        });
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _player.Flush();
        _fallback.Stop();
    }
}

public static class SpeechFactory
{
    public static ISpeechEngine? Create(SpeechSettings s, Func<string?> getOpenAiKey)
    {
        if (!s.Enabled) return null;
        var local = new SystemSpeechEngine(s.Engine == SpeechEngineKind.System ? s.Voice : null, s.Rate);
        if (s.Engine == SpeechEngineKind.OpenAI)
        {
            var key = getOpenAiKey()?.Trim();
            if (!string.IsNullOrEmpty(key))
                return new OpenAISpeechEngine(key, s.Voice ?? "alloy", local);
        }
        return local;
    }
}
