using System.Diagnostics;
using FFmpeg.AutoGen;
using MyPlayer.Rendering;

namespace MyPlayer.Playback;

/// <summary>
/// FFmpeg 기반 재생 엔진.
/// 디먹스 스레드 → (비디오/오디오 패킷 큐) → 비디오·오디오 디코더 스레드 구조이며,
/// 오디오 재생 위치를 마스터 클록으로 삼아 비디오 프레임 표시 시점을 맞춘다.
/// </summary>
internal sealed unsafe class MediaEngine : IDisposable
{
    private const int AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX = 0x01;

    // 하드웨어 가속(hwaccel) 시도 순서. Windows에서는 D3D11VA가 가장 범용적이다.
    private static readonly AVHWDeviceType[] HwDeviceOrder =
    {
        AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,
        AVHWDeviceType.AV_HWDEVICE_TYPE_DXVA2,
        AVHWDeviceType.AV_HWDEVICE_TYPE_CUDA,
        AVHWDeviceType.AV_HWDEVICE_TYPE_VULKAN,
    };

    // hwaccel이 안 될 때 시도할 전용 하드웨어 디코더 접미사 (예: h264_cuvid, hevc_qsv).
    private static readonly string[] HwDecoderSuffixes = { "_cuvid", "_qsv" };

    private readonly VideoView _view;
    private readonly string _path;
    private ScrubAudio? _scrub;                     // 프레임 단위 이동 때 그 프레임 구간의 소리(처음 필요할 때 생성)
    private volatile float _volume = 1f;
    private AVFormatContext* _format;
    private AVCodecContext* _videoCtx;
    private AVCodecContext* _audioCtx;
    private readonly int _videoIndex = -1;
    private readonly int _audioIndex = -1;
    private readonly WaveOutPlayer? _audioOut;
    private readonly MasterClock _clock;
    private readonly PacketQueue _videoQueue = new(600);
    private readonly PacketQueue _audioQueue = new(600);

    // 비디오 디코더 정보
    private AVHWDeviceType _hwDeviceType = AVHWDeviceType.AV_HWDEVICE_TYPE_NONE;
    private bool _dedicatedHwDecoder;
    private readonly bool _hwRequested;
    private string _videoDecoderName = "";
    private string _videoCodecName = "";

    // 스레드 상태
    private readonly Thread _demuxThread;
    private readonly Thread? _videoThread;
    private readonly Thread? _audioThread;
    private volatile bool _abort;
    private volatile bool _paused;
    private volatile int _serial;
    private readonly object _seekLock = new();
    private readonly record struct SeekRequest(double Target, double PrevFrameOf);
    private SeekRequest? _seekRequest;

    // 프레임 단위 이동
    private int _stepCount;                         // 남은 "다음 프레임" 요청 수
    // 이전 프레임 이동: 처리 중(키프레임부터 다시 디코딩 중)에 들어온 요청은 취소하지 않고 개수만 쌓아 두었다가
    // 끝나면 그만큼 한 번에 뒤로 간다. (키 반복 입력이 진행 중인 디코딩을 계속 처음부터 다시 시키지 않도록)
    private bool _backInFlight;                     // _seekLock으로 보호
    private int _backPending;                       // _seekLock으로 보호
    private long _backStartedTicks;                 // 처리 시작 시각(멈춤 대비 시간 제한용)
    private volatile bool _stepped;                 // 일시정지 후 프레임 이동을 했는지(재생 재개 시 재동기화)
    private double _lastShownPts = double.NaN;      // 마지막으로 화면에 표시한 프레임의 pts
    private readonly double _frameDuration = 1 / 30.0;
    private readonly double _videoStartTime;        // 비디오 스트림 첫 pts(초). 프레임 번호 계산 기준
    private readonly long _totalFrames;             // 전체 프레임 수(알 수 없으면 0)

    private readonly object _endLock = new();
    private int _videoDoneSerial = -1;
    private int _audioDoneSerial = -1;
    private int _endedSerial = -1;

    public double Duration { get; }
    public int VideoWidth { get; }
    public int VideoHeight { get; }
    public bool HasVideo => _videoIndex >= 0;
    public bool HasAudio => _audioIndex >= 0;

    /// <summary>영상은 무시하고 소리만 재생하도록 열었는지(재생 목록에서 재생). 이때 동영상 파일이라도 HasVideo는 false다.</summary>
    public bool AudioOnly { get; }
    public bool IsPaused => _paused;

    /// <summary>상태바용 비디오 코덱 설명. 첫 프레임이 디코딩되면 실제 사용 여부로 갱신된다.</summary>
    public string VideoCodecText { get; private set; } = "";
    public string AudioCodecText { get; } = "";

    /// <summary>태그 정보(ID3 등). 없으면 null.</summary>
    public string? Title { get; }
    public string? Artist { get; }
    public string? Album { get; }

    /// <summary>음악 파일에 들어 있는 표지 그림(JPEG/PNG 바이트). 없으면 null.</summary>
    public byte[]? CoverArt { get; }

    /// <summary>VideoCodecText가 바뀌었을 때(작업 스레드에서 호출됨).</summary>
    public event Action? CodecInfoChanged;

    /// <summary>재생이 끝까지 도달했을 때(작업 스레드에서 호출됨).</summary>
    public event Action? Ended;

    public double Position => Math.Clamp(
        _stepped && !double.IsNaN(Volatile.Read(ref _lastShownPts)) ? Volatile.Read(ref _lastShownPts) : _clock.Time,
        0, Duration > 0 ? Duration : double.MaxValue);

    /// <param name="audioOnly">true면 동영상 파일이라도 영상은 디코딩하지 않고 소리만 재생한다.</param>
    public MediaEngine(string path, bool useHardwareAcceleration, VideoView view, bool audioOnly = false)
    {
        AudioOnly = audioOnly;
        _view = view;
        _path = path;
        _hwRequested = useHardwareAcceleration;
        try
        {
            AVFormatContext* fmt = null;
            ffmpeg.avformat_open_input(&fmt, path, null, null).ThrowIfError("파일을 열 수 없습니다");
            _format = fmt;
            ffmpeg.avformat_find_stream_info(_format, null).ThrowIfError("스트림 정보를 읽을 수 없습니다");

            Duration = _format->duration != ffmpeg.AV_NOPTS_VALUE ? _format->duration / (double)ffmpeg.AV_TIME_BASE : 0;
            Title = GetTag("title");
            Artist = GetTag("artist") ?? GetTag("album_artist");
            Album = GetTag("album");
            CoverArt = ReadCoverArt();

            _videoIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            if (_videoIndex >= 0 && (_format->streams[_videoIndex]->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) != 0)
                _videoIndex = -1;
            _audioIndex = ffmpeg.av_find_best_stream(_format, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, _videoIndex, null, 0);
            // 소리는 영상과 짝이 되는 트랙을 고른 뒤에 영상을 뺀다. 영상 패킷은 디먹스 스레드가 버린다.
            if (audioOnly) _videoIndex = -1;
            if (_videoIndex < 0 && _audioIndex < 0)
                throw new InvalidOperationException("재생할 수 있는 비디오/오디오 스트림이 없습니다.");

            if (_videoIndex >= 0)
            {
                AVStream* vs = _format->streams[_videoIndex];
                _videoCtx = OpenVideoDecoder(vs);
                VideoWidth = _videoCtx->width;
                VideoHeight = _videoCtx->height;
                AVRational sar = ffmpeg.av_guess_sample_aspect_ratio(_format, vs, null);
                double sarValue = sar.num > 0 && sar.den > 0 ? ffmpeg.av_q2d(sar) : 1.0;
                _view.BeginVideo(VideoHeight > 0 ? VideoWidth * sarValue / VideoHeight : 16.0 / 9);

                AVRational fr = vs->avg_frame_rate.num > 0 && vs->avg_frame_rate.den > 0 ? vs->avg_frame_rate : vs->r_frame_rate;
                if (fr.num > 0 && fr.den > 0) _frameDuration = Math.Clamp(fr.den / (double)fr.num, 0.001, 1.0);
                _videoStartTime = vs->start_time != ffmpeg.AV_NOPTS_VALUE ? vs->start_time * ffmpeg.av_q2d(vs->time_base) : 0;
                _totalFrames = vs->nb_frames > 0 ? vs->nb_frames
                    : Duration > 0 ? (long)Math.Round(Duration / _frameDuration) : 0;
                VideoCodecText = BuildVideoCodecText(null);
            }

            if (_audioIndex >= 0)
            {
                try
                {
                    AVStream* st = _format->streams[_audioIndex];
                    AVCodec* dec = ffmpeg.avcodec_find_decoder(st->codecpar->codec_id);
                    if (dec == null) throw new InvalidOperationException("오디오 디코더 없음");
                    AVCodecContext* ctx = ffmpeg.avcodec_alloc_context3(dec);
                    _audioCtx = ctx;
                    ffmpeg.avcodec_parameters_to_context(ctx, st->codecpar).ThrowIfError("오디오 파라미터");
                    ctx->pkt_timebase = st->time_base;
                    ffmpeg.avcodec_open2(ctx, dec, null).ThrowIfError("오디오 디코더 열기");
                    int rate = ctx->sample_rate is >= 8000 and <= 192000 ? ctx->sample_rate : 48000;
                    _audioOut = new WaveOutPlayer(rate, 2);
                    AudioCodecText = $"{CodecLongName(st->codecpar->codec_id)} ({FFmpegLoader.Str(dec->name)})";
                }
                catch (Exception ex)
                {
                    if (_audioCtx != null) { var c = _audioCtx; ffmpeg.avcodec_free_context(&c); _audioCtx = null; }
                    _audioIndex = -1;
                    AudioCodecText = "재생 불가: " + ex.Message;
                }
            }
        }
        catch
        {
            FreeNative();
            throw;
        }

        _clock = new MasterClock(_audioOut);
        _clock.Reset(0);

        _demuxThread = new Thread(DemuxLoop) { IsBackground = true, Name = "Demux" };
        if (HasVideo) _videoThread = new Thread(VideoLoop) { IsBackground = true, Name = "VideoDecode" };
        if (HasAudio) _audioThread = new Thread(AudioLoop) { IsBackground = true, Name = "AudioDecode" };
        _demuxThread.Start();
        _videoThread?.Start();
        _audioThread?.Start();
    }

    private string? GetTag(string key) => MediaProbe.ReadTag(_format, key);

    private byte[]? ReadCoverArt()
    {
        for (int i = 0; i < _format->nb_streams; i++)
        {
            AVStream* st = _format->streams[i];
            if ((st->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) == 0) continue;
            AVPacket pic = st->attached_pic;
            if (pic.data == null || pic.size <= 0) continue;
            return new ReadOnlySpan<byte>(pic.data, pic.size).ToArray();
        }
        return null;
    }

    #region 프레임 번호

    // 번호는 1부터이고 평균 프레임 속도로 계산한다(화면 왼쪽 위 프레임 정보와 같은 번호).

    /// <summary>마지막 프레임 번호.</summary>
    public long FrameCount => Math.Max(1, _totalFrames);

    /// <summary>지금 화면에 보이는 프레임 번호.</summary>
    public long CurrentFrame
    {
        get
        {
            double shown = Volatile.Read(ref _lastShownPts);
            return Math.Clamp(FrameNumberOf(double.IsNaN(shown) ? Position : shown), 1, FrameCount);
        }
    }

    private long FrameNumberOf(double pts) => (long)Math.Round((pts - _videoStartTime) / _frameDuration) + 1;

    /// <summary>
    /// 프레임 number와 바로 앞 프레임 사이의 경계 시각. 실제 pts가 조금 어긋나도 프레임이 바뀌지 않도록 반 프레임 앞으로 잡는다.
    /// 이 위치로 탐색하면 그 프레임이 보인다. 마지막 프레임 다음이면 동영상 끝.
    /// </summary>
    public double FrameBoundary(long number) =>
        number > FrameCount ? Duration : Math.Clamp(_videoStartTime + (number - 1.5) * _frameDuration, 0, Duration);

    /// <summary>시각 time 이후(포함)에 처음 나오는 프레임 번호.</summary>
    public long FirstFrameFrom(double time) =>
        time >= Duration ? FrameCount + 1
        : Math.Clamp((long)Math.Ceiling((time - _videoStartTime) / _frameDuration - 0.01) + 1, 1, FrameCount + 1);

    #endregion

    #region 제어

    public void Play()
    {
        if (!_paused) return;
        if (_stepped)
        {
            // 프레임 이동 중에는 오디오가 멈춰 있었으므로 현재 프레임 위치로 정밀 탐색해 오디오와 다시 맞춘다.
            _stepped = false;
            _scrub?.Stop();
            Seek(Volatile.Read(ref _lastShownPts));
        }
        _paused = false;
        _clock.Resume();
        _audioOut?.Resume();
    }

    /// <summary>출력 음량(진폭 배율 0~1). 재생 소리와 프레임 이동 소리에 함께 적용된다.</summary>
    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            _audioOut?.SetVolume(_volume);
            _scrub?.SetVolume(_volume);
        }
    }

    public void Pause()
    {
        if (_paused) return;
        _paused = true;
        _clock.Pause();
        _audioOut?.Pause();
    }

    public void Seek(double seconds)
    {
        if (Duration > 0) seconds = Math.Clamp(seconds, 0, Duration);
        else seconds = Math.Max(0, seconds);
        Interlocked.Exchange(ref _stepCount, 0);
        lock (_seekLock)
        {
            _backInFlight = false;
            _backPending = 0;
            _seekRequest = new SeekRequest(seconds, double.NaN);
        }
    }

    /// <summary>일시정지 중 다음 프레임 하나를 표시한다.</summary>
    public void StepForward()
    {
        if (!_paused || !HasVideo) return;
        _stepped = true;
        lock (_seekLock) _backPending = 0; // 앞으로 가기를 누르면 쌓여 있던 뒤로 가기는 버린다.
        Interlocked.Increment(ref _stepCount);
    }

    /// <summary>
    /// 일시정지 중 이전 프레임 하나를 표시한다.
    /// 현재 프레임 직전의 키프레임으로 탐색한 뒤 현재 프레임에 닿을 때까지 디코딩하여 바로 앞 프레임을 찾는다.
    /// </summary>
    public void StepBackward()
    {
        if (!_paused || !HasVideo) return;
        if (double.IsNaN(Volatile.Read(ref _lastShownPts))) return;
        _stepped = true;
        Interlocked.Exchange(ref _stepCount, 0);
        lock (_seekLock)
        {
            // 처리 중이면 개수만 쌓는다. 단, 2초 넘게 끝나지 않으면 멈춘 것으로 보고 새로 시작한다.
            if (_backInFlight && Stopwatch.GetElapsedTime(_backStartedTicks).TotalSeconds < 2)
            {
                _backPending++;
                return;
            }
            StartBackStepLocked(1);
        }
    }

    /// <summary>현재 프레임에서 count 프레임 앞으로 탐색을 요청한다. _seekLock 안에서 호출.</summary>
    private void StartBackStepLocked(int count)
    {
        double current = Volatile.Read(ref _lastShownPts);
        // 표시할 프레임은 "현재에서 count-1 프레임 앞 프레임"의 바로 앞 프레임.
        double prevFrameOf = current - (count - 1) * _frameDuration;
        double target = Math.Max(0, current - (count - 0.5) * _frameDuration);
        _backInFlight = true;
        _backPending = 0;
        _backStartedTicks = Stopwatch.GetTimestamp();
        _seekRequest = new SeekRequest(target, prevFrameOf);
    }

    /// <summary>비디오 스레드: 이전 프레임 탐색 결과를 표시한 뒤 호출. 쌓인 요청이 있으면 이어서 처리한다.</summary>
    private void OnBackStepDone()
    {
        lock (_seekLock)
        {
            if (!_backInFlight) return;
            if (_backPending > 0 && _paused) StartBackStepLocked(_backPending);
            else { _backInFlight = false; _backPending = 0; }
        }
    }

    public bool IsEnded
    {
        get { lock (_endLock) return _endedSerial == _serial; }
    }

    #endregion

    #region 디코더 열기 (하드웨어 가속 선택)

    private AVCodecContext* OpenVideoDecoder(AVStream* st)
    {
        AVCodecID id = st->codecpar->codec_id;
        AVCodec* dec = ffmpeg.avcodec_find_decoder(id);
        if (dec == null) throw new InvalidOperationException($"지원하지 않는 비디오 코덱입니다: {ffmpeg.avcodec_get_name(id)}");
        _videoCodecName = CodecLongName(id);

        if (_hwRequested)
        {
            // 1) 디코더 + hwaccel (D3D11VA → DXVA2 → CUDA → Vulkan)
            //    기본 디코더가 hwaccel을 지원하지 않는 외부 라이브러리일 수 있다(AV1 → libdav1d).
            //    그럴 때는 FFmpeg 내장 디코더(av1)로 hwaccel을 시도한다.
            AVCodec* native = ffmpeg.avcodec_find_decoder_by_name(ffmpeg.avcodec_get_name(id));
            var candidates = native != null && native != dec ? new[] { (IntPtr)dec, (IntPtr)native } : new[] { (IntPtr)dec };
            foreach (IntPtr candidate in candidates)
            {
                var hwDec = (AVCodec*)candidate;
                // 기본 디코더가 아니면(내장 av1 등) 하드웨어로 못 풀 때 소프트웨어로 대신 풀지 않으므로, 실제로 풀어 보고 고른다.
                bool verify = hwDec != dec;
                foreach (var type in HwDeviceOrder)
                {
                    if (!SupportsHwDevice(hwDec, type)) continue;
                    AVBufferRef* device = type == AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA
                        ? CreateSharedD3D11Device()
                        : CreateHwDevice(type);
                    if (device == null) continue;

                    AVCodecContext* ctx = CreateCodecContext(hwDec, st);
                    ctx->hw_device_ctx = ffmpeg.av_buffer_ref(device);
                    ctx->extra_hw_frames = 2; // 이전 프레임 탐색 시 프레임 하나를 붙잡아 두므로 여유분 확보
                    ffmpeg.av_buffer_unref(&device);
                    if (ffmpeg.avcodec_open2(ctx, hwDec, null) >= 0 && (!verify || ProbeHardwareDecode(ctx, st->index)))
                    {
                        _hwDeviceType = type;
                        _videoDecoderName = FFmpegLoader.Str(hwDec->name) ?? "";
                        return ctx;
                    }
                    ffmpeg.avcodec_free_context(&ctx);
                }
            }

            // 2) 전용 하드웨어 디코더 (NVIDIA CUVID, Intel QSV). 이름은 코덱 이름 기준(av1_cuvid 등)
            string baseName = ffmpeg.avcodec_get_name(id);
            foreach (string suffix in HwDecoderSuffixes)
            {
                AVCodec* hwDec = ffmpeg.avcodec_find_decoder_by_name(baseName + suffix);
                if (hwDec == null) continue;
                AVCodecContext* ctx = CreateCodecContext(hwDec, st);
                if (ffmpeg.avcodec_open2(ctx, hwDec, null) >= 0)
                {
                    _dedicatedHwDecoder = true;
                    _videoDecoderName = FFmpegLoader.Str(hwDec->name) ?? "";
                    return ctx;
                }
                ffmpeg.avcodec_free_context(&ctx);
            }
        }

        // 3) 소프트웨어 디코더
        AVCodecContext* sw = CreateCodecContext(dec, st);
        sw->thread_count = 0; // 자동
        ffmpeg.avcodec_open2(sw, dec, null).ThrowIfError("비디오 디코더를 열 수 없습니다");
        _videoDecoderName = FFmpegLoader.Str(dec->name) ?? "";
        return sw;
    }

    /// <summary>
    /// 열어 둔 하드웨어 디코더로 파일 앞부분을 실제로 풀어 본다. 하드웨어 프레임이 하나 나오면 true.
    /// 별도의 디먹서로 읽으므로 재생용 디먹서 위치는 바뀌지 않고, 끝나면 디코더를 비워 둔다.
    /// </summary>
    private bool ProbeHardwareDecode(AVCodecContext* ctx, int streamIndex)
    {
        AVFormatContext* fmt = null;
        AVPacket* pkt = ffmpeg.av_packet_alloc();
        AVFrame* frame = ffmpeg.av_frame_alloc();
        try
        {
            if (ffmpeg.avformat_open_input(&fmt, _path, null, null) < 0) return false;
            if (ffmpeg.avformat_find_stream_info(fmt, null) < 0) return false;
            for (int packets = 0; packets < 200 && ffmpeg.av_read_frame(fmt, pkt) >= 0; ffmpeg.av_packet_unref(pkt))
            {
                if (pkt->stream_index != streamIndex) continue;
                packets++;
                int ret = ffmpeg.avcodec_send_packet(ctx, pkt);
                if (ret < 0 && ret != ffmpeg.AVERROR(ffmpeg.EAGAIN)) return false;
                ret = ffmpeg.avcodec_receive_frame(ctx, frame);
                if (ret >= 0) return frame->hw_frames_ctx != null;
                if (ret != ffmpeg.AVERROR(ffmpeg.EAGAIN)) return false;
            }
            return false;
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_packet_free(&pkt);
            if (fmt != null) ffmpeg.avformat_close_input(&fmt);
            ffmpeg.avcodec_flush_buffers(ctx);
        }
    }

    private static AVBufferRef* CreateHwDevice(AVHWDeviceType type)
    {
        AVBufferRef* device = null;
        return ffmpeg.av_hwdevice_ctx_create(&device, type, null, null, 0) < 0 ? null : device;
    }

    /// <summary>
    /// 렌더러의 ID3D11Device를 FFmpeg D3D11VA 장치로 등록한다.
    /// 같은 장치에서 디코딩하므로 디코더 텍스처를 CPU를 거치지 않고 바로 화면에 쓸 수 있다.
    /// </summary>
    private AVBufferRef* CreateSharedD3D11Device()
    {
        D3DRenderer renderer = _view.Renderer;
        if (!renderer.SupportsVideoDecoding) return null;

        AVBufferRef* buf = ffmpeg.av_hwdevice_ctx_alloc(AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA);
        if (buf == null) return null;
        var hw = (AVHWDeviceContext*)buf->data;
        var d3d = (AVD3D11VADeviceContext*)hw->hwctx;
        // FFmpeg가 장치 참조 하나를 소유하고 해제 시 Release 한다.
        System.Runtime.InteropServices.Marshal.AddRef(renderer.DevicePointer);
        d3d->device = (ID3D11Device*)renderer.DevicePointer;
        if (ffmpeg.av_hwdevice_ctx_init(buf) < 0)
        {
            ffmpeg.av_buffer_unref(&buf);
            return null;
        }
        return buf;
    }

    private static bool SupportsHwDevice(AVCodec* dec, AVHWDeviceType type)
    {
        for (int i = 0; ; i++)
        {
            AVCodecHWConfig* cfg = ffmpeg.avcodec_get_hw_config(dec, i);
            if (cfg == null) return false;
            if ((cfg->methods & AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX) != 0 && cfg->device_type == type)
                return true;
        }
    }

    private static AVCodecContext* CreateCodecContext(AVCodec* dec, AVStream* st)
    {
        AVCodecContext* ctx = ffmpeg.avcodec_alloc_context3(dec);
        if (ctx == null) throw new OutOfMemoryException("avcodec_alloc_context3");
        if (ffmpeg.avcodec_parameters_to_context(ctx, st->codecpar) < 0)
        {
            ffmpeg.avcodec_free_context(&ctx);
            throw new InvalidOperationException("코덱 파라미터를 설정할 수 없습니다.");
        }
        ctx->pkt_timebase = st->time_base;
        return ctx;
    }

    private static string CodecLongName(AVCodecID id)
    {
        AVCodecDescriptor* d = ffmpeg.avcodec_descriptor_get(id);
        string? longName = d != null ? FFmpegLoader.Str(d->long_name) : null;
        string shortName = ffmpeg.avcodec_get_name(id);
        if (string.IsNullOrEmpty(longName)) return shortName;
        // "H.264 / AVC / MPEG-4 AVC / MPEG-4 part 10" → "H.264"
        int slash = longName.IndexOf(" / ", StringComparison.Ordinal);
        return slash > 0 ? longName[..slash] : longName;
    }

    /// <param name="frameWasHardware">첫 프레임 디코딩 결과. 아직 모르면 null.</param>
    private string BuildVideoCodecText(bool? frameWasHardware)
    {
        string head = $"{_videoCodecName} ({_videoDecoderName})";
        if (_hwDeviceType != AVHWDeviceType.AV_HWDEVICE_TYPE_NONE)
        {
            string api = (ffmpeg.av_hwdevice_get_type_name(_hwDeviceType) ?? "").ToUpperInvariant();
            return frameWasHardware == false
                ? $"{head} · 소프트웨어 디코딩 ({api} 가속을 이 영상에 사용할 수 없음)"
                : $"{head} · 하드웨어 가속 {api}";
        }
        if (_dedicatedHwDecoder) return $"{head} · 하드웨어 디코더";
        return _hwRequested
            ? $"{head} · 소프트웨어 디코딩 (사용 가능한 하드웨어 가속 없음)"
            : $"{head} · 소프트웨어 디코딩";
    }

    #endregion

    #region 디먹스 스레드

    private void DemuxLoop()
    {
        AVPacket* pkt = ffmpeg.av_packet_alloc();
        bool eof = false;
        try
        {
            while (!_abort)
            {
                SeekRequest? seek;
                lock (_seekLock) { seek = _seekRequest; _seekRequest = null; }
                if (seek is SeekRequest request)
                {
                    DoSeek(request.Target, request.PrevFrameOf);
                    eof = false;
                }

                if (eof)
                {
                    Thread.Sleep(20);
                    continue;
                }

                int ret = ffmpeg.av_read_frame(_format, pkt);
                if (ret < 0)
                {
                    // 파일 끝(또는 읽기 오류): 디코더에 남은 프레임을 내보내도록 EOF 표시
                    int s = _serial;
                    if (HasVideo) _videoQueue.Put(new QueueItem(IntPtr.Zero, s, PacketKind.Eof), () => _abort);
                    if (HasAudio) _audioQueue.Put(new QueueItem(IntPtr.Zero, s, PacketKind.Eof), () => _abort);
                    eof = true;
                    continue;
                }

                PacketQueue? q = pkt->stream_index == _videoIndex ? _videoQueue
                               : pkt->stream_index == _audioIndex ? _audioQueue
                               : null;
                if (q == null)
                {
                    ffmpeg.av_packet_unref(pkt);
                    continue;
                }

                AVPacket* copy = ffmpeg.av_packet_alloc();
                ffmpeg.av_packet_move_ref(copy, pkt);
                if (!q.Put(new QueueItem((IntPtr)copy, _serial, PacketKind.Packet), SeekPendingOrAbort))
                    PacketQueue.FreePacket((IntPtr)copy);
            }
        }
        finally
        {
            ffmpeg.av_packet_free(&pkt);
        }
    }

    private bool SeekPendingOrAbort()
    {
        if (_abort) return true;
        lock (_seekLock) return _seekRequest != null;
    }

    private void DoSeek(double target, double prevFrameOf)
    {
        long ts = (long)(target * ffmpeg.AV_TIME_BASE);
        ffmpeg.av_seek_frame(_format, -1, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);

        int serial = Interlocked.Increment(ref _serial);
        if (HasVideo)
        {
            _videoQueue.Flush();
            _videoQueue.Put(new QueueItem(IntPtr.Zero, serial, PacketKind.Flush, target, prevFrameOf), () => _abort);
        }
        if (HasAudio)
        {
            _audioQueue.Flush();
            _audioQueue.Put(new QueueItem(IntPtr.Zero, serial, PacketKind.Flush, target), () => _abort);
        }
        else
        {
            _clock.Reset(target);
        }
    }

    #endregion

    #region 비디오 스레드

    private void VideoLoop()
    {
        AVFrame* frame = ffmpeg.av_frame_alloc();
        AVFrame* swFrame = ffmpeg.av_frame_alloc();
        AVFrame* convFrame = ffmpeg.av_frame_alloc();
        AVFrame* hold = ffmpeg.av_frame_alloc();     // 이전 프레임 탐색: 현재 프레임 바로 앞 후보
        double holdPts = double.NaN;
        double prevFrameOf = double.NaN;              // 이전 프레임 탐색 중이면 기준(현재) 프레임의 pts
        SwsContext* sws = null;
        bool codecInfoReported = false;
        bool showImmediately = true; // 시작/탐색 직후 첫 프레임은 바로 표시(일시정지 중에도)
        double skipUntil = double.NegativeInfinity; // 탐색 목표 이전(키프레임~목표) 프레임은 건너뜀
        var lastPresent = Stopwatch.StartNew();
        AVRational tb = _format->streams[_videoIndex]->time_base;

        try
        {
            while (!_abort && _videoQueue.Take(out QueueItem item))
            {
                if (item.Kind == PacketKind.Flush)
                {
                    ffmpeg.avcodec_flush_buffers(_videoCtx);
                    prevFrameOf = item.PrevFrameOf;
                    bool prevMode = !double.IsNaN(prevFrameOf);
                    showImmediately = !prevMode;
                    skipUntil = prevMode ? double.NegativeInfinity : item.SeekTarget - 0.001;
                    ffmpeg.av_frame_unref(hold);
                    holdPts = double.NaN;
                    continue;
                }

                AVPacket* pkt = (AVPacket*)item.Packet;
                int ret = ffmpeg.avcodec_send_packet(_videoCtx, pkt); // EOF면 null → 드레인
                PacketQueue.FreePacket(item.Packet);
                if (ret < 0 && ret != ffmpeg.AVERROR(ffmpeg.EAGAIN) && item.Kind != PacketKind.Eof) continue;

                while (!_abort)
                {
                    ret = ffmpeg.avcodec_receive_frame(_videoCtx, frame);
                    if (ret == ffmpeg.AVERROR(ffmpeg.EAGAIN)) break;
                    if (ret < 0)
                    {
                        if (ret == ffmpeg.AVERROR_EOF)
                        {
                            ffmpeg.avcodec_flush_buffers(_videoCtx);
                            if (!double.IsNaN(prevFrameOf) && item.Serial == _serial)
                            {
                                if (!double.IsNaN(holdPts)) ShowFrame(hold, holdPts, swFrame, convFrame, ref sws);
                                OnBackStepDone();
                            }
                            prevFrameOf = double.NaN;
                            ffmpeg.av_frame_unref(hold);
                            holdPts = double.NaN;
                            MarkDone(isVideo: true, item.Serial);
                        }
                        break;
                    }

                    if (item.Serial != _serial)
                    {
                        ffmpeg.av_frame_unref(frame);
                        continue;
                    }

                    if (!codecInfoReported)
                    {
                        codecInfoReported = true;
                        bool isHw = frame->hw_frames_ctx != null || _dedicatedHwDecoder;
                        VideoCodecText = BuildVideoCodecText(isHw);
                        CodecInfoChanged?.Invoke();
                    }

                    long ts = frame->best_effort_timestamp;
                    double pts = ts == ffmpeg.AV_NOPTS_VALUE ? _clock.Time : ts * ffmpeg.av_q2d(tb);
                    if (pts < skipUntil)
                    {
                        ffmpeg.av_frame_unref(frame);
                        continue;
                    }
                    skipUntil = double.NegativeInfinity;

                    bool backStepAtFirstFrame = false;
                    if (!double.IsNaN(prevFrameOf))
                    {
                        // 기준 프레임보다 앞선 프레임은 후보로 붙잡아 두기만 한다.
                        if (pts < prevFrameOf - _frameDuration * 0.25)
                        {
                            ffmpeg.av_frame_unref(hold);
                            ffmpeg.av_frame_move_ref(hold, frame);
                            holdPts = pts;
                            continue;
                        }
                        // 기준 프레임에 도달: 바로 앞 후보를 표시하고, 기준 프레임은 다음 프레임 이동을 기다린다.
                        prevFrameOf = double.NaN;
                        if (!double.IsNaN(holdPts))
                        {
                            if (ShowFrame(hold, holdPts, swFrame, convFrame, ref sws)) lastPresent.Restart();
                            ffmpeg.av_frame_unref(hold);
                            holdPts = double.NaN;
                            OnBackStepDone();
                        }
                        else
                        {
                            showImmediately = true; // 앞 프레임이 없음(맨 처음 프레임)
                            backStepAtFirstFrame = true;
                        }
                    }

                    bool display = true;
                    if (!showImmediately)
                        display = WaitUntil(pts, item.Serial, lastPresent);
                    showImmediately = false;

                    if (display && item.Serial == _serial)
                    {
                        if (ShowFrame(frame, pts, swFrame, convFrame, ref sws))
                            lastPresent.Restart();
                    }
                    if (backStepAtFirstFrame) OnBackStepDone();
                    ffmpeg.av_frame_unref(frame);
                }
            }
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_frame_free(&swFrame);
            ffmpeg.av_frame_free(&convFrame);
            ffmpeg.av_frame_free(&hold);
            if (sws != null) ffmpeg.sws_freeContext(sws);
        }
    }

    /// <summary>프레임 표시 시각까지 대기. 너무 늦은 프레임이면 false(버림).</summary>
    private bool WaitUntil(double pts, int serial, Stopwatch lastPresent)
    {
        while (!_abort && serial == _serial)
        {
            if (_paused)
            {
                // 일시정지 중 "다음 프레임" 요청이 있으면 이 프레임을 바로 표시
                if (Volatile.Read(ref _stepCount) > 0)
                {
                    Interlocked.Decrement(ref _stepCount);
                    return true;
                }
                Thread.Sleep(5);
                continue;
            }
            double diff = pts - _clock.Time;
            if (diff <= 0.002)
            {
                // 0.15초 이상 늦었으면 버리되, 화면이 너무 오래 멈추지 않도록 가끔은 표시한다.
                return diff > -0.15 || lastPresent.Elapsed.TotalSeconds > 0.25;
            }
            Thread.Sleep((int)Math.Clamp(diff * 1000 - 1, 1, 10));
        }
        return false;
    }

    private bool ShowFrame(AVFrame* frame, double pts, AVFrame* swFrame, AVFrame* convFrame, ref SwsContext* sws)
    {
        // 프레임 단위 이동 중에는 왼쪽 위에 프레임 정보를 함께 그린다.
        _view.Renderer.SetOverlay(_stepped ? BuildFrameInfo(frame, pts) : null);
        if (!RenderFrame(frame, swFrame, convFrame, ref sws)) return false;
        // 프레임 단위 이동 중에는 이 프레임 구간의 소리를 짧게 들려준다.
        if (_stepped && _audioOut != null && !_abort)
        {
            if (_scrub == null)
            {
                _scrub = new ScrubAudio(_path, _audioIndex, _audioOut.SampleRate);
                _scrub.SetVolume(_volume);
            }
            _scrub.Play(pts, _frameDuration);
        }
        Volatile.Write(ref _lastShownPts, pts);
        return true;
    }

    private bool RenderFrame(AVFrame* frame, AVFrame* swFrame, AVFrame* convFrame, ref SwsContext* sws)
    {
        D3DRenderer renderer = _view.Renderer;

        // 1) D3D11VA: 디코더 텍스처를 GPU 안에서 바로 복사 (CPU 왕복 없음)
        if ((AVPixelFormat)frame->format == AVPixelFormat.AV_PIX_FMT_D3D11)
        {
            var texture = (IntPtr)frame->data[0];
            int slice = (int)(long)frame->data[1];
            if (renderer.SetHardwareFrame(texture, slice, frame->width, frame->height, GetColorInfo(frame, frame)))
            {
                renderer.Render();
                return true;
            }
        }

        // 2) 그 밖의 하드웨어 프레임(DXVA2, CUDA 등)은 시스템 메모리로 내려받는다.
        AVFrame* src = frame;
        if (frame->hw_frames_ctx != null)
        {
            ffmpeg.av_frame_unref(swFrame);
            if (ffmpeg.av_hwframe_transfer_data(swFrame, frame, 0) < 0) return false;
            ffmpeg.av_frame_copy_props(swFrame, frame);
            src = swFrame;
        }
        if (src->width <= 0 || src->height <= 0) return false;

        // 3) YUV 4:2:0 평면이 아니면 FFmpeg로 yuv420p 변환 후 업로드
        var fmt = (AVPixelFormat)src->format;
        AVFrame* planar = src;
        if (fmt != AVPixelFormat.AV_PIX_FMT_YUV420P && fmt != AVPixelFormat.AV_PIX_FMT_YUVJ420P)
        {
            if (convFrame->width != src->width || convFrame->height != src->height || convFrame->data[0] == null)
            {
                ffmpeg.av_frame_unref(convFrame);
                convFrame->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
                convFrame->width = src->width;
                convFrame->height = src->height;
                if (ffmpeg.av_frame_get_buffer(convFrame, 0) < 0) return false;
            }
            sws = ffmpeg.sws_getCachedContext(sws, src->width, src->height, fmt,
                src->width, src->height, AVPixelFormat.AV_PIX_FMT_YUV420P, ffmpeg.SWS_BILINEAR, null, null, null);
            if (sws == null) return false;
            ffmpeg.sws_scale(sws, src->data.ToArray(), src->linesize.ToArray(), 0, src->height,
                convFrame->data.ToArray(), convFrame->linesize.ToArray());
            planar = convFrame;
        }

        renderer.SetPlanarFrame(planar->data[0], planar->linesize[0], planar->data[1], planar->linesize[1],
            planar->data[2], planar->linesize[2], src->width, src->height, GetColorInfo(src, planar));
        renderer.Render();
        return true;
    }

    private string BuildFrameInfo(AVFrame* frame, double pts)
    {
        long number = FrameNumberOf(pts);
        string total = _totalFrames > 0 ? $" / {_totalFrames:N0}" : "";
        char type = (char)ffmpeg.av_get_picture_type_char(frame->pict_type);
        bool key = (frame->flags & ffmpeg.AV_FRAME_FLAG_KEY) != 0;
        string typeText = type is '?' or (char)0 ? (key ? "키프레임" : "알 수 없음") : key ? $"{type} (키프레임)" : type.ToString();
        var t = TimeSpan.FromSeconds(Math.Max(0, pts));
        return $"프레임  {number:N0}{total}\n" +
               $"시간    {(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds:000}\n" +
               $"유형    {typeText}\n" +
               $"PTS     {pts:0.000}초  ({1 / _frameDuration:0.###} fps)";
    }

    /// <param name="source">색 정보(colorspace/range)를 가진 원본 프레임</param>
    /// <param name="uploaded">실제로 업로드되는 프레임(변환되었으면 yuv420p)</param>
    private static ColorInfo GetColorInfo(AVFrame* source, AVFrame* uploaded)
    {
        var srcFmt = (AVPixelFormat)source->format;
        bool jpegFormat = srcFmt is AVPixelFormat.AV_PIX_FMT_YUVJ420P or AVPixelFormat.AV_PIX_FMT_YUVJ422P or AVPixelFormat.AV_PIX_FMT_YUVJ444P;
        bool full;
        if (source == uploaded)
            full = jpegFormat || source->color_range == AVColorRange.AVCOL_RANGE_JPEG;
        else
            full = !jpegFormat && source->color_range == AVColorRange.AVCOL_RANGE_JPEG; // swscale이 yuvj → 제한 범위로 변환

        YuvMatrix matrix = source->colorspace switch
        {
            AVColorSpace.AVCOL_SPC_BT709 => YuvMatrix.Bt709,
            AVColorSpace.AVCOL_SPC_BT2020_NCL or AVColorSpace.AVCOL_SPC_BT2020_CL => YuvMatrix.Bt2020,
            AVColorSpace.AVCOL_SPC_BT470BG or AVColorSpace.AVCOL_SPC_SMPTE170M => YuvMatrix.Bt601,
            _ => source->height >= 720 ? YuvMatrix.Bt709 : YuvMatrix.Bt601,
        };
        return new ColorInfo(matrix, full);
    }

    #endregion

    #region 오디오 스레드

    private void AudioLoop()
    {
        AVFrame* frame = ffmpeg.av_frame_alloc();
        SwrContext* swr = null;
        byte[] buffer = new byte[64 * 1024];
        AVRational tb = _format->streams[_audioIndex]->time_base;
        WaveOutPlayer output = _audioOut!;
        // 일시정지 중에는 출력 버퍼가 비지 않으므로, 탐색이 들어오면 기다리지 말고 이전 위치의 소리를 버린다.
        // (그러지 않으면 탐색을 처리하지 못해 재생 위치가 이전 값에 머문다)
        int serial = _serial;
        Func<bool> cancel = () => _abort || serial != _serial;
        double skipUntil = double.NegativeInfinity;

        try
        {
            while (!_abort && _audioQueue.Take(out QueueItem item))
            {
                serial = item.Serial;
                if (item.Kind == PacketKind.Flush)
                {
                    ffmpeg.avcodec_flush_buffers(_audioCtx);
                    if (swr != null) ffmpeg.swr_free(&swr);
                    output.Reset();
                    _clock.Reset(item.SeekTarget);
                    skipUntil = item.SeekTarget;
                    continue;
                }

                int ret = ffmpeg.avcodec_send_packet(_audioCtx, (AVPacket*)item.Packet);
                PacketQueue.FreePacket(item.Packet);
                if (ret < 0 && ret != ffmpeg.AVERROR(ffmpeg.EAGAIN) && item.Kind != PacketKind.Eof) continue;

                while (!_abort)
                {
                    ret = ffmpeg.avcodec_receive_frame(_audioCtx, frame);
                    if (ret == ffmpeg.AVERROR(ffmpeg.EAGAIN)) break;
                    if (ret < 0)
                    {
                        if (ret == ffmpeg.AVERROR_EOF)
                        {
                            ffmpeg.avcodec_flush_buffers(_audioCtx);
                            // 남은 소리가 다 나올 때까지 기다린 뒤 시스템 시계로 전환
                            while (!_abort && item.Serial == _serial && output.HasPendingBuffers)
                                Thread.Sleep(10);
                            if (item.Serial == _serial)
                            {
                                _clock.SwitchToSystemClock();
                                MarkDone(isVideo: false, item.Serial);
                            }
                        }
                        break;
                    }

                    if (item.Serial != _serial)
                    {
                        ffmpeg.av_frame_unref(frame);
                        continue;
                    }

                    long fts = frame->best_effort_timestamp;
                    if (fts != ffmpeg.AV_NOPTS_VALUE && frame->sample_rate > 0 &&
                        fts * ffmpeg.av_q2d(tb) + frame->nb_samples / (double)frame->sample_rate <= skipUntil)
                    {
                        ffmpeg.av_frame_unref(frame); // 탐색 목표 이전 소리는 버림
                        continue;
                    }
                    skipUntil = double.NegativeInfinity;

                    if (swr == null)
                    {
                        AVChannelLayout outLayout;
                        ffmpeg.av_channel_layout_default(&outLayout, 2);
                        SwrContext* s = null;
                        ffmpeg.swr_alloc_set_opts2(&s, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, output.SampleRate,
                            &frame->ch_layout, (AVSampleFormat)frame->format, frame->sample_rate, 0, null);
                        if (s == null || ffmpeg.swr_init(s) < 0)
                        {
                            if (s != null) ffmpeg.swr_free(&s);
                            ffmpeg.av_frame_unref(frame);
                            continue;
                        }
                        swr = s;
                    }

                    int outSamples = ffmpeg.swr_get_out_samples(swr, frame->nb_samples);
                    int needBytes = outSamples * 4;
                    if (buffer.Length < needBytes) buffer = new byte[needBytes];

                    fixed (byte* p = buffer)
                    {
                        byte* outPtr = p;
                        int converted = ffmpeg.swr_convert(swr, &outPtr, outSamples, frame->extended_data, frame->nb_samples);
                        if (converted > 0)
                        {
                            long ts = frame->best_effort_timestamp;
                            if (ts != ffmpeg.AV_NOPTS_VALUE) _clock.SetAudioBase(ts * ffmpeg.av_q2d(tb));
                            output.Write(p, converted * 4, cancel);
                        }
                    }
                    ffmpeg.av_frame_unref(frame);
                }
            }
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
            if (swr != null) ffmpeg.swr_free(&swr);
        }
    }

    #endregion

    private void MarkDone(bool isVideo, int serial)
    {
        bool raise = false;
        lock (_endLock)
        {
            if (serial != _serial) return;
            if (isVideo) _videoDoneSerial = serial; else _audioDoneSerial = serial;
            bool videoDone = !HasVideo || _videoDoneSerial == serial;
            bool audioDone = !HasAudio || _audioDoneSerial == serial;
            if (videoDone && audioDone && _endedSerial != serial)
            {
                _endedSerial = serial;
                raise = true;
            }
        }
        if (raise) Ended?.Invoke();
    }

    public void Dispose()
    {
        _abort = true;
        _videoQueue.Abort();
        _audioQueue.Abort();
        _demuxThread.Join(3000);
        _videoThread?.Join(3000);
        _audioThread?.Join(3000);
        _videoQueue.Flush();
        _audioQueue.Flush();
        _scrub?.Dispose();
        _audioOut?.Dispose();
        FreeNative();
    }

    private void FreeNative()
    {
        if (_videoCtx != null) { var c = _videoCtx; ffmpeg.avcodec_free_context(&c); _videoCtx = null; }
        if (_audioCtx != null) { var c = _audioCtx; ffmpeg.avcodec_free_context(&c); _audioCtx = null; }
        if (_format != null) { var f = _format; ffmpeg.avformat_close_input(&f); _format = null; }
    }
}
