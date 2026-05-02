using System.ClientModel;
using Azure.AI.OpenAI;
using NAudio.Wave;
using System.Runtime.InteropServices;
using OpenAI.Chat;
using Microsoft.Extensions.AI;

DotNetEnv.Env.Load(); // 從 .env 檔載入環境變數

var endPoint = Environment.GetEnvironmentVariable("STT-ENDPOINT") ??
    throw new InvalidOperationException("STT-ENDPOINT environment variable is not set.");
var key = Environment.GetEnvironmentVariable("STT-APIKEY") ??
    throw new InvalidOperationException("STT-APIKEY environment variable is not set.");
var audioClient = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key))
    .GetAudioClient("gpt-4o-mini-transcribe"); // 語音轉文字
var ttsClient = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key))
    .GetAudioClient("gpt-4o-mini-tts"); // 文字轉語音

var httpClient = new HttpClient();
httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("dotnet-httpclient/1.0");
var chatAgent = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key))
    .GetChatClient("gpt-5.4-mini").AsAIAgent(
        instructions: "你是 AI 助理，請用繁體中文回答，回應純文字不要包含 Markdown 及 Emoji，愈簡短愈好。",
        tools: new []
        {   // 定義一個工具，讓模型能查詢比特幣和以太幣的即時價格
            AIFunctionFactory.Create(
                () => httpClient
                     .GetAsync("https://api.coingecko.com/api/v3/simple/price?ids=bitcoin,ethereum&vs_currencies=usd")
                     .Result.Content.ReadAsStringAsync().Result,
                name: "crypto_currency_price",
                description: "查詢比特幣、以太幣的即時價格，格式為 JSON。")
        }
    ); // 對話模型

[DllImport("user32.dll")]
static extern short GetAsyncKeyState(int vKey);

const int VK_SCRLK = 0x91; // Scroll Lock 鍵對映代碼
bool wasDown = false; // 追蹤按鍵狀態，避免重複觸發



var processor = new AudioProcessor(audioClient, ttsClient, chatAgent);
var recorder = new Recorder();
recorder.RecordingCompleted += data => Task.Run(async () => await processor.ProcessAsync(data));

Console.WriteLine("按下 ScrLk 鍵開始錄音，鬆開結束，按 ESC 結束程式...");
while (true)
{
    bool isDown = (GetAsyncKeyState(VK_SCRLK) & 0x8000) != 0;

    if (isDown && !wasDown)
    {
        recorder.Start();   // key down
    }
    else if (!isDown && wasDown)
    {
        recorder.Stop();    // key up
    }
    wasDown = isDown;
    Thread.Sleep(20); // poll every 20ms
    if (Console.KeyAvailable)
    {
        var keyInfo = Console.ReadKey(intercept: true);
        if (keyInfo.Key == ConsoleKey.Escape)
        {
            Console.WriteLine("退出程式...");
            recorder.Stop();
            processor.Cancel();
            break;
        }
        else  
        {
            processor.Cancel(); // 取消當前處理中的任務
        }
    }
}
