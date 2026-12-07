using FFmpeg.AutoGen;

namespace MyPlayer.Playback;

/// <summary>
/// 프레임 단위 이동 때 표시한 프레임 구간(pts ~ pts + 프레임 길이)의 소리만 짧게 들려준다.
/// 재생용 디먹서/디코더/출력 장치(마스터 클록)와 섞이지 않도록 같은 파일을 따로 열고 waveOut 장치도 따로 쓴다.
/// 요청이 밀리면 마지막 요청만 처리한다. 처음 요청이 올 때 작업 스레드를 시작한다.
/// </summary>
internal sealed unsafe class ScrubAudio : IDisposable
{
    private const double FadeSeconds = 0.003;   // 조각 앞뒤 딸깍 소리 방지
    private const double MaxLagSeconds = 0.12;  // 출력 대기열이 이보다 길면 비우고 새 조각부터

    private readonly string _path;
    private readonly int _streamIndex;
    private readonly int _outRate;
    private readonly object _lock = new();
    private readonly AutoResetEvent _signal = new(false);
    private Thread? _thread;
    private (double Start, double Length)? _request;
    private volatile bool _abort;
    private volatile bool _failed;
    private volatile WaveOutPlayer? _out;
    private volatile float _volume = 1f;

    // 작업 스레드 전용
    private AVFormatContext* _fmt;
    private AVCodecContext* _ctx;
    private double _queuedUntil;

    public ScrubAudio(string path, int streamIndex, int outRate)
    {
        _path = path;
        _streamIndex = streamIndex;
        _outRate = outRate;
    }

    /// <summary>start(초)부터 length(초)만큼의 소리를 들려준다. 어느 스레드에서나 호출 가능.</summary>
    public void Play(double start, double length)
    {
        if (_failed || _abort || double.IsNaN(start)) return;
        lock (_lock)
        {
            _request = (Math.Max(0, start), length);
            if (_thread == null)
            {
                _thread = new Thread(Run) { IsBackground = true, Name = "ScrubAudio" };
                _thread.Start();
            }
        }
        _signal.Set();
    }

    /// <summary>출력 음량(0~1). 장치를 아직 열지 않았으면 열 때 적용한다.</summary>
    public void SetVolume(float amplitude)
    {
        _volume = amplitude;
        _out?.SetVolume(amplitude);
    }

    /// <summary>대기 중인 요청과 나오고 있는 소리를 버린다(재생 재개 시).</summary>
    public void Stop()
    {
        lock (_lock) _request = null;
        _out?.Reset();
    }

    private bool HasNewerRequest
    {
        get { lock (_lock) return _request != null; }
    }

    private void Run()
    {
        try
        {
            Open();
        }
        catch
        {
            _failed = true;
            Close();
            return;
        }

        try
        {
            while (!_abort)
            {
                _signal.WaitOne();
                (double Start, double Length)? request;
                lock (_lock) { request = _request; _request = null; }
                if (request == null || _abort) continue;
                try { PlaySnippet(request.Value.Start, request.Value.Length); }
                catch { /* 한 조각 실패는 무시 */ }
            }
        }
        finally
        {
            Close();
        }
    }

    private void Open()
    {
        AVFormatContext* fmt = null;
        ffmpeg.avformat_open_input(&fmt, _path, null, null).ThrowIfError("스크럽 오디오: 파일 열기");
        _fmt = fmt;
        ffmpeg.avformat_find_stream_info(_fmt, null).ThrowIfError("스크럽 오디오: 스트림 정보");
        if (_streamIndex < 0 || _streamIndex >= _fmt->nb_streams) throw new InvalidOperationException("오디오 스트림 없음");

        // 오디오 스트림만 읽는다.
        for (int i = 0; i < _fmt->nb_streams; i++)
            if (i != _streamIndex) _fmt->streams[i]->discard = AVDiscard.AVDISCARD_ALL;

        AVStream* st = _fmt->streams[_streamIndex];
        AVCodec* dec = ffmpeg.avcodec_find_decoder(st->codecpar->codec_id);
        if (dec == null) throw new InvalidOperationException("오디오 디코더 없음");
        _ctx = ffmpeg.avcodec_alloc_context3(dec);
        ffmpeg.avcodec_parameters_to_context(_ctx, st->codecpar).ThrowIfError("스크럽 오디오: 파라미터");
        _ctx->pkt_timebase = st->time_base;
        ffmpeg.avcodec_open2(_ctx, dec, null).ThrowIfError("스크럽 오디오: 디코더 열기");

        var output = new WaveOutPlayer(_outRate, 2);
        output.SetVolume(_volume);
        _out = output;
    }

    private void Close()
    {
        _out?.Dispose();
        _out = null;
        if (_ctx != null) { var c = _ctx; ffmpeg.avcodec_free_context(&c); _ctx = null; }
        if (_fmt != null) { var f = _fmt; ffmpeg.avformat_close_input(&f); _fmt = null; }
    }

    private void PlaySnippet(double start, double length)
    {
        WaveOutPlayer output = _out!;
        length = Math.Clamp(length, 0.02, 0.2);
        int total = (int)Math.Round(length * _outRate);
        short[] pcm = new short[total * 2];
        int filled = 0;

        AVRational tb = _fmt->streams[_streamIndex]->time_base;
        double tbSec = ffmpeg.av_q2d(tb);
        ffmpeg.av_seek_frame(_fmt, _streamIndex, (long)(start / tbSec), ffmpeg.AVSEEK_FLAG_BACKWARD);
        ffmpeg.avcodec_flush_buffers(_ctx);

        AVPacket* pkt = ffmpeg.av_packet_alloc();
        AVFrame* frame = ffmpeg.av_frame_alloc();
        SwrContext* swr = null;
        short[] temp = new short[8192];
        double nextTime = double.NaN; // 타임스탬프가 없는 프레임용
        try
        {
            bool eof = false;
            while (filled < total && !_abort && !HasNewerRequest)
            {
                if (!eof)
                {
                    int r = ffmpeg.av_read_frame(_fmt, pkt);
                    if (r < 0) { eof = true; ffmpeg.avcodec_send_packet(_ctx, null); }
                    else
                    {
                        if (pkt->stream_index == _streamIndex) ffmpeg.avcodec_send_packet(_ctx, pkt);
                        ffmpeg.av_packet_unref(pkt);
                    }
                }

                bool gotAny = false;
                while (filled < total && ffmpeg.avcodec_receive_frame(_ctx, frame) == 0)
                {
                    gotAny = true;
                    long ts = frame->best_effort_timestamp;
                    double frameStart = ts != ffmpeg.AV_NOPTS_VALUE ? ts * tbSec : nextTime;
                    if (frame->sample_rate > 0) nextTime = frameStart + frame->nb_samples / (double)frame->sample_rate;

                    // 이 프레임이 목표 구간보다 완전히 앞이면 변환할 필요 없음
                    if (double.IsNaN(frameStart) || nextTime <= start)
                    {
                        ffmpeg.av_frame_unref(frame);
                        continue;
                    }

                    if (swr == null)
                    {
                        AVChannelLayout outLayout;
                        ffmpeg.av_channel_layout_default(&outLayout, 2);
                        SwrContext* s = null;
                        ffmpeg.swr_alloc_set_opts2(&s, &outLayout, AVSampleFormat.AV_SAMPLE_FMT_S16, _outRate,
                            &frame->ch_layout, (AVSampleFormat)frame->format, frame->sample_rate, 0, null);
                        if (s == null || ffmpeg.swr_init(s) < 0)
                        {
                            if (s != null) ffmpeg.swr_free(&s);
                            return;
                        }
                        swr = s;
                    }

                    int outSamples = ffmpeg.swr_get_out_samples(swr, frame->nb_samples);
                    if (temp.Length < outSamples * 2) temp = new short[outSamples * 2];
                    int converted;
                    fixed (short* tp = temp)
                    {
                        byte* outPtr = (byte*)tp;
                        converted = ffmpeg.swr_convert(swr, &outPtr, outSamples, frame->extended_data, frame->nb_samples);
                    }
                    ffmpeg.av_frame_unref(frame);
                    if (converted <= 0) continue;

                    // 변환된 샘플 i의 시각 = frameStart + i / outRate → 구간 안에 드는 것만 복사
                    int offset = (int)Math.Round((frameStart - start) * _outRate);
                    int from = Math.Max(0, -offset);
                    int to = Math.Min(converted, total - offset);
                    if (to > from)
                    {
                        Array.Copy(temp, from * 2, pcm, (offset + from) * 2, (to - from) * 2);
                        filled = Math.Max(filled, offset + to);
                    }
                }
                if (eof && !gotAny) break;
            }
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_packet_free(&pkt);
            if (swr != null) ffmpeg.swr_free(&swr);
        }

        if (filled <= 0 || _abort || HasNewerRequest) return;

        // 앞뒤 짧은 페이드
        int fade = Math.Min(filled / 2, (int)(FadeSeconds * _outRate));
        for (int i = 0; i < fade; i++)
        {
            float g = i / (float)fade;
            for (int c = 0; c < 2; c++)
            {
                pcm[i * 2 + c] = (short)(pcm[i * 2 + c] * g);
                pcm[(filled - 1 - i) * 2 + c] = (short)(pcm[(filled - 1 - i) * 2 + c] * g);
            }
        }

        // 키를 누르고 있어 조각이 계속 쌓이면 지연이 커지지 않도록 비운다.
        double played = output.PlayedSeconds;
        if (_queuedUntil - played > MaxLagSeconds)
        {
            output.Reset();
            _queuedUntil = 0;
            played = 0;
        }
        fixed (short* p = pcm)
        {
            if (output.Write((byte*)p, filled * 4, () => _abort))
                _queuedUntil = Math.Max(_queuedUntil, played) + filled / (double)_outRate;
        }
    }

    public void Dispose()
    {
        _abort = true;
        _signal.Set();
        Thread? t;
        lock (_lock) t = _thread;
        if (t != null && !t.Join(3000)) return; // 끝나지 않으면 네이티브 자원은 프로세스 종료 시 정리
        _signal.Dispose();
    }
}
