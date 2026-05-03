using System.ClientModel;
using Azure.AI.OpenAI;
using NAudio.Wave;
using System.Runtime.InteropServices;
using OpenAI.Chat;
using Microsoft.Extensions.AI;
using System.ComponentModel;

DotNetEnv.Env.Load(); // 支援從 .env 檔載入環境變數

var endPoint = Environment.GetEnvironmentVariable("STT-ENDPOINT") ??
    throw new InvalidOperationException("STT-ENDPOINT environment variable is not set.");
var key = Environment.GetEnvironmentVariable("STT-APIKEY") ??
    throw new InvalidOperationException("STT-APIKEY environment variable is not set.");

// 起手式：建立 AOAI / OpenAI / Foundry 客戶端，取應用取得不同端點的特定用途客戶端
var azureOpenAIClient = new AzureOpenAIClient(new Uri(endPoint), new ApiKeyCredential(key));

var audioClient = azureOpenAIClient.GetAudioClient("gpt-4o-mini-transcribe"); // 語音轉文字
var ttsClient = azureOpenAIClient.GetAudioClient("gpt-4o-mini-tts"); // 文字轉語音

// 對話模型以 Agent 方式使用，並加入匯率查詢工具
var httpClient = new HttpClient();
httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("dotnet-httpclient/1.0");
var chatAgent = azureOpenAIClient.GetChatClient("gpt-5.4-mini").AsAIAgent(
        instructions: "你是 AI 助理，使用zh-tw回答，回應限純文字不要包含 Markdown 及 Emoji，盡可能簡短。",
        tools: new []
        {   // 定義一個工具，讓模型能查詢匯率
            // TODO: 此處省略參數驗證、錯誤處理等細節
            AIFunctionFactory.Create(
                async ([Description("基礎貨幣代碼，例如 'TWD'、'USD'。")] string baseCurrency) => 
                    await (await httpClient
                     .GetAsync($"https://api.exchangerate-api.com/v4/latest/{baseCurrency}"))
                     .Content.ReadAsStringAsync(),
                name: "get_exchange_rate",
                description: "查詢指定基礎貨幣的即時匯率，格式為 JSON，.rates 為轉換幣別及匯率字典。")
        }
    ); 

// 使用 P/Invoke 監控鍵盤狀態，實現按鍵開始錄音，鬆開結束錄音的功能
[DllImport("user32.dll")]
static extern short GetAsyncKeyState(int vKey);
const int VK_SCRLK = 0x91; // 控制鍵選擇沒人在用的 Scroll Lock 鍵
bool wasDown = false; // 追蹤按鍵狀態，避免重複觸發

// 錄音部分與語音處理拆成獨立類別
var recorder = new Recorder();
var processor = await AudioProcessor.CreateAsync(audioClient, ttsClient, chatAgent);
// 錄音完成事件加入後續處理，使用 Task.Run 確保不阻塞錄音流程
recorder.RecordingCompleted += data => Task.Run(async () => await processor.ProcessAsync(data));

Console.WriteLine("按下 ScrLk 鍵開始錄音，鬆開結束，按 ESC 結束程式...");
while (true)
{
    // 檢查是否按下 Scroll Lock 鍵，並根據狀態啟動或停止錄音
    bool isDown = (GetAsyncKeyState(VK_SCRLK) & 0x8000) != 0;

    if (isDown && !wasDown)
        recorder.Start();   
    else if (!isDown && wasDown)
        recorder.Stop();    

    wasDown = isDown;
    Thread.Sleep(20); 
    // 同時監聽 ESC 鍵，允許使用者隨時退出程式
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
            // ESC 以外任意鍵可中斷語音處理、播放
            processor.Cancel();
        }
    }
}
