using Microsoft.Agents.AI;
using NAudio.Wave;
using OpenAI.Audio;

class AudioProcessor
{
    private readonly AudioClient _audioClient;
    private readonly AudioClient _ttsClient;
    private readonly AIAgent _chatAgent;
    private readonly AgentSession _session;
    private CancellationTokenSource _ctsPlayback = new();
    CancellationTokenSource _cts = new();

    public AudioProcessor(AudioClient audioClient, AudioClient ttsClient, AIAgent chatAgent)
    {
        _audioClient = audioClient;
        _ttsClient = ttsClient;
        _chatAgent = chatAgent;
        _session = chatAgent.CreateSessionAsync().Result;
    }

    public void Cancel() => _cts.Cancel();

    public async Task ProcessAsync(byte[] data)
    {
        _cts = new();
        Print("錄音完成，解析中...", color: ConsoleColor.Green);
        try
        {
            using var audioStream = new MemoryStream(data);
            var result = await _audioClient.TranscribeAudioAsync(audioStream, "audio.wav",
                new AudioTranscriptionOptions
                {
                    // 註：2.10 會支援 Prompt 參數
                }, _cts.Token);
            var transcription = result.Value.Text;
            if (string.IsNullOrWhiteSpace(transcription))
            {
                Print("[無法辨識語音內容]", color: ConsoleColor.Yellow);
                return;
            }
            Print(transcription, "辨識結果", ConsoleColor.Cyan);
            var chatResp = await _chatAgent.RunAsync(transcription, _session, cancellationToken: _cts.Token);
            var chatResponseText = chatResp.Text;
            Print(chatResponseText, "聊天回應", color: ConsoleColor.Magenta);
            Print("語音合成中...", color: ConsoleColor.Green);
            // Azure OpenAI 2.10 將支援 Streaming
            var ttsResult = await _ttsClient.GenerateSpeechAsync(chatResponseText,
                // 參考 https://blog.darkthread.net/blog/openai-tts-voice-samples/
                GeneratedSpeechVoice.Nova, // 指定語音角色，或使用預設值
                new SpeechGenerationOptions
                {
                    SpeedRatio = 1.5f,
                }, cancellationToken: _cts.Token);
            using var ttsAudioStream = ttsResult.Value.ToStream();
            using var audioFileReader = new Mp3FileReader(ttsAudioStream);
            using var outputDevice = new WaveOutEvent();
            outputDevice.Init(audioFileReader);
            outputDevice.Play();
            while (outputDevice.PlaybackState == PlaybackState.Playing)
            {
                if (_cts.Token.IsCancellationRequested)
                {
                    outputDevice.Stop();
                    Print("播放已取消", color: ConsoleColor.Yellow);
                    break;
                }
                await Task.Delay(500);
            }
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[已取消]");
        }
    }

    private static void Print(string text, string title = "", ConsoleColor color = ConsoleColor.White)
    {
        var prevColor = Console.ForegroundColor;
        Console.ForegroundColor = color;
        if (!string.IsNullOrEmpty(title))
            Console.WriteLine($"{title}: {text}");
        else
            Console.WriteLine(text);
        Console.ForegroundColor = prevColor;
    }
}
