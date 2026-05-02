using NAudio.Wave;

class Recorder
{
    private WaveInEvent? _waveIn;
    private WaveFileWriter? _waveWriter;
    private MemoryStream? _recordingMs;
    private bool _isRecording = false;
    
    // 錄音完成事件，傳回錄音 byte[] 資料
    public event Func<byte[], Task>? RecordingCompleted;

    public void Start()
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
            if (RecordingCompleted != null)
                await RecordingCompleted(data);
        };

        _waveIn.StartRecording();
        Console.WriteLine("[錄音開始]");
    }

    public void Stop()
    {
        if (!_isRecording) return;
        _waveIn?.StopRecording(); // RecordingStopped 事件負責清理資源
    }
}
