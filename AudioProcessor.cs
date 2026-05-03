using Microsoft.Agents.AI;
using NAudio.Wave;
using OpenAI.Audio;

class AudioProcessor
{
    AudioClient _sttClient;
    AudioClient _ttsClient;
    AIAgent _chatAgent;
    AgentSession _session;
    CancellationTokenSource _cts = new();

    public static async Task<AudioProcessor> CreateAsync(AudioClient sttClient, AudioClient ttsClient, AIAgent chatAgent)
    {
        var processor = new AudioProcessor
        {
            // 輸入語音轉文字、文字轉語音客戶端，以及聊天 Agent
            _sttClient = sttClient,
            _ttsClient = ttsClient,
            _chatAgent = chatAgent,
            // 預先建立 Agent Session，記憶交談過程
            _session = await chatAgent.CreateSessionAsync()
        };
        return processor;
    }

    public void Cancel() => _cts.Cancel();

    public async Task ProcessAsync(byte[] data)
    {
        // 處理前重建 CancellationTokenSource，確保能即時取消當前作業
        // 使用 Interlocked.Exchange 操作替換 CancellationTokenSource，避免 Race Condition
        var oldCts = Interlocked.Exchange(ref _cts, new CancellationTokenSource());
        oldCts.Dispose();
        
        Print("錄音完成，解析中...", color: ConsoleColor.Green);
        try
        {
            using var audioStream = new MemoryStream(data);
            var result = await _sttClient.TranscribeAudioAsync(audioStream, 
                "audio.wav",
                new AudioTranscriptionOptions
                {
                    // 註：2.10 將支援 Prompt，目前為 2.9.0 beta 還沒有
                }, _cts.Token);
            var transcription = result.Value.Text;
            if (string.IsNullOrWhiteSpace(transcription))
            {
                Print("[無法辨識語音內容]", color: ConsoleColor.Yellow);
                return;
            }
            Print(transcription, "辨識結果", ConsoleColor.Cyan);
            var chatResp = await _chatAgent.RunAsync(transcription, _session, cancellationToken: _cts.Token);
            var chatRespText = chatResp.Text;
            Print(chatRespText, "聊天回應", color: ConsoleColor.Magenta);
            Print("語音合成中...", color: ConsoleColor.Green);
            // Azure OpenAI 2.10 將支援 Streaming
            var ttsResult = await _ttsClient.GenerateSpeechAsync(chatRespText,
                // 參考 https://blog.darkthread.net/blog/openai-tts-voice-samples/
                GeneratedSpeechVoice.Nova, // 指定語音角色，或使用預設值
                new SpeechGenerationOptions
                {
                    SpeedRatio = 1.5f, // 設定語速加快 50%
                }, cancellationToken: _cts.Token);
            // 取得 Stream 後直接使用 NAudio 播放，資料不落地
            using var ttsAudioStream = ttsResult.Value.ToStream();
            using var audioFileReader = new Mp3FileReader(ttsAudioStream);
            using var outputDevice = new WaveOutEvent();
            outputDevice.Init(audioFileReader);
            outputDevice.Play();
            // 等待播放結束，可接受中斷播放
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
