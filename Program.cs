using System.ClientModel;
using Azure.AI.OpenAI;
using NAudio.Wave;
using System.Runtime.InteropServices;
using OpenAI.Chat;

DotNetEnv.Env.Load(); // 從 .env 檔載入環境變數

var endPoint = Environment.GetEnvironmentVariable("STT-ENDPOINT") ??
    throw new InvalidOperationException("STT-ENDPOINT environment variable is not set.");
var key = Environment.GetEnvironmentVariable("STT-APIKEY") ??
    throw new InvalidOperationException("STT-APIKEY environment variable is not set.");
var audioClient = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key))
    .GetAudioClient("gpt-4o-mini-transcribe"); // 語音轉文字
var ttsClient = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key))
    .GetAudioClient("gpt-4o-mini-tts"); // 文字轉語音
var chatAgent = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key))
    .GetChatClient("gpt-5.4-nano").AsAIAgent(
        instructions: "你是 AI 助理，請用繁體中文回答，為加快回應答案愈簡短愈好。"
    ); // 對話模型

WaveInEvent? _waveIn = null;
WaveFileWriter? _waveWriter;
MemoryStream? _recordingMs = null;
bool _isRecording = false;

[DllImport("user32.dll")]
static extern short GetAsyncKeyState(int vKey);

const int VK_SCRLK = 0x91; // Scroll Lock 鍵對映代碼
bool wasDown = false; // 追蹤按鍵狀態，避免重複觸發

// 記憶對話
var session = await chatAgent.CreateSessionAsync();

CancellationTokenSource _ctsProc = new();
CancellationTokenSource _ctsPlayback = new();

Console.WriteLine("按下 ScrLk 鍵開始錄音，鬆開結束，按 ESC 結束程式...");
while (true)
{
    bool isDown = (GetAsyncKeyState(VK_SCRLK) & 0x8000) != 0;

    if (isDown && !wasDown)
    {
        StartRecording();   // key down
    }
    else if (!isDown && wasDown)
    {
        StopRecording();    // key up
    }
    wasDown = isDown;
    Thread.Sleep(20); // poll every 20ms
    if (Console.KeyAvailable)
    {
        var keyInfo = Console.ReadKey(intercept: true);
        if (keyInfo.Key == ConsoleKey.Escape)
        {
            Console.WriteLine("退出程式...");
            StopRecording();
            _ctsProc.Cancel();
            break;
        }
        else  
        {
            _ctsPlayback?.Cancel(); // 停止播放
        }
    }
}

void StartRecording()
{
    _isRecording = true;
    _recordingMs = new MemoryStream();
    _waveIn = new WaveInEvent { WaveFormat = new WaveFormat(16000, 1) };
    _waveWriter = new WaveFileWriter(_recordingMs, _waveIn.WaveFormat);

    _waveIn.DataAvailable += (s, e) =>
    {
        _waveWriter?.Write(e.Buffer, 0, e.BytesRecorded);
    };

    _waveIn.RecordingStopped += async (s, e) =>
    {
        _waveWriter?.Flush();
        _waveWriter?.Dispose();
        _waveWriter = null;
        var data = _recordingMs!.ToArray();
        _recordingMs.Dispose();
        _recordingMs = null;
        _waveIn?.Dispose();
        _waveIn = null;
        _isRecording = false;
        _ = Task.Run(async () =>
        {
            await ProcessAudioAsync(data, _ctsProc.Token);
        });
    };

    _waveIn.StartRecording();
    Console.WriteLine("[錄音開始]");
}

void StopRecording()
{
    if (!_isRecording) return;
    _waveIn?.StopRecording(); // RecordingStopped 事件負責清理資源
}

async Task ProcessAudioAsync(byte[] data, CancellationToken cancellationToken)
{
        Print("錄音完成，解析中...", color: ConsoleColor.Green);
        try
        {
            using var audioStream = new MemoryStream(data);
            var result = await audioClient.TranscribeAudioAsync(audioStream, "audio.wav",
                new OpenAI.Audio.AudioTranscriptionOptions
                {
                    // 註：2.10 會支援 Prompt 參數 (目前 2.9.0-beta.1 還沒有)
                    //    難得覺得自己衝太快
                }, _ctsProc.Token);
            var transcription = result.Value.Text;
            if (string.IsNullOrWhiteSpace(transcription))
            {
                Print("[無法辨識語音內容]", color: ConsoleColor.Yellow);
                return;
            }
            Print(transcription, "辨識結果", ConsoleColor.Cyan);
            var chatResp = await chatAgent.RunAsync(transcription, session, cancellationToken: cancellationToken);
            var chatResponseText = chatResp.Text;
            Print(chatResponseText, "聊天回應", color: ConsoleColor.Magenta);
            Print("語音合成中...", color: ConsoleColor.Green);
            var ttsResult = await ttsClient.GenerateSpeechAsync(chatResponseText,
                // 參考 https://blog.darkthread.net/blog/openai-tts-voice-samples/
                OpenAI.Audio.GeneratedSpeechVoice.Nova, // 指定語音角色，或使用預設值
                new OpenAI.Audio.SpeechGenerationOptions
                {
                    SpeedRatio = 1.5f,
                }, cancellationToken: cancellationToken);
            using var ttsAudioStream = ttsResult.Value.ToStream();
            // use NAudio to play the stream
            using var audioFileReader = new Mp3FileReader(ttsAudioStream);
            using var outputDevice = new WaveOutEvent();
            outputDevice.Init(audioFileReader);
            _ctsPlayback = new ();
            outputDevice.Play();
            while (outputDevice.PlaybackState == PlaybackState.Playing)
            {
                if (_ctsPlayback.Token.IsCancellationRequested)
                {
                    outputDevice.Stop();
                    Print("播放已取消", color: ConsoleColor.Yellow);
                    break;
                }
                await Task.Delay(500);
            }
            outputDevice.Dispose();
            audioFileReader.Dispose();
        }
        catch (OperationCanceledException)
        {
            Console.WriteLine("[已取消]");
        }    
}


void Print(string text, string title = "", ConsoleColor color = ConsoleColor.White)
{
    var prevColor = Console.ForegroundColor;
    Console.ForegroundColor = color;
    if (!string.IsNullOrEmpty(title))
        Console.WriteLine($"{title}: {text}");
    else
        Console.WriteLine(text);
    Console.ForegroundColor = prevColor;
}