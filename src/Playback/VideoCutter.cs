using FFmpeg.AutoGen;

namespace MyPlayer.Playback;

/// <summary>
/// 동영상에서 한 구간을 삭제하고 나머지를 이어 붙여 새 파일로 저장한다(원본은 바꾸지 않음).
///  - 정확하게: 영상을 다시 인코딩해 지정한 위치에서 프레임 단위로 자른다.
///  - 빠르게: 패킷을 그대로 복사한다. 다시 시작하는 위치는 키프레임이어야 하므로 구간이 조금 달라진다(<see cref="FindFastCut"/>).
/// 소리와 자막은 두 방식 모두 패킷을 그대로 복사한다. 시각은 모두 재생 엔진의 위치와 같은 기준(스트림 pts, 초)이다.
/// 작업 스레드에서 호출한다.
/// </summary>
internal sealed unsafe class VideoCutter : IDisposable
{
    private const double Eps = 0.0005;

    /// <summary>실제로 삭제할 구간. ResumeAt이 무한대면 뒤쪽에 남는 부분이 없다.</summary>
    public sealed record Cut(double RemoveFrom, double ResumeAt);

    private readonly CancellationToken _cancel;
    private AVFormatContext* _in;
    private AVFormatContext* _out;
    private AVCodecContext* _dec;
    private AVCodecContext* _enc;
    private SwsContext* _sws;
    private AVFrame* _frame;
    private AVFrame* _converted;
    private AVPacket* _packet;
    private AVPacket* _encoded;

    private readonly int _video = -1;
    private int[] _map = Array.Empty<int>();       // 입력 스트림 → 출력 스트림(-1이면 버림)
    private long[] _lastDts = Array.Empty<long>(); // 출력 스트림별 마지막 dts
    private long _lastFramePts = long.MinValue;    // 인코더에 마지막으로 넣은 pts
    private long _videoWritten;

    private VideoCutter(string input, CancellationToken cancel)
    {
        _cancel = cancel;
        try
        {
            AVFormatContext* f = null;
            ffmpeg.avformat_open_input(&f, input, null, null).ThrowIfError("파일을 열 수 없습니다");
            _in = f;
            ffmpeg.avformat_find_stream_info(_in, null).ThrowIfError("스트림 정보를 읽을 수 없습니다");
            _video = ffmpeg.av_find_best_stream(_in, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            if (_video < 0) throw new InvalidOperationException("동영상이 없는 파일입니다.");
            _packet = ffmpeg.av_packet_alloc();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    #region 공개 기능

    /// <summary>
    /// 화질 손실 없이(패킷 복사) 자를 때 실제로 삭제될 구간. to와 가장 가까운 키프레임에서 다시 시작한다.
    /// 알맞은 키프레임이 없으면 null.
    /// </summary>
    public static Cut? FindFastCut(string input, double from, double to, CancellationToken cancel = default)
    {
        using var c = new VideoCutter(input, cancel);
        return c.FindFastCutCore(from, to);
    }

    /// <summary>cut 구간을 뺀 나머지를 output에 저장한다. 실패하거나 취소하면 만들던 파일은 지운다.</summary>
    /// <param name="progress">진행률(0~1000)</param>
    public static void Save(string input, string output, Cut cut, bool reencode, IProgress<long>? progress, CancellationToken cancel)
    {
        // 확장자로 형식을 정하므로 임시 파일도 확장자는 유지한다.
        string temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(output))!,
            $"{Path.GetFileNameWithoutExtension(output)}.{Guid.NewGuid():N}.partial{Path.GetExtension(output)}");
        try
        {
            using (var c = new VideoCutter(input, cancel)) c.SaveCore(temp, cut, reencode, progress);
            File.Move(temp, output, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* 지우지 못해도 결과에는 영향 없음 */ }
        }
    }

    #endregion

    #region 빠르게: 자를 위치 찾기

    private Cut? FindFastCutCore(double from, double to)
    {
        // 앞부분은 from 이후의 프레임이 (디코딩 순서로) 처음 나오는 곳에서 끊는다.
        double headEnd = double.NegativeInfinity;
        SeekBefore(from);
        while (ReadVideoPacket())
        {
            double t = TimeOf(_packet);
            if (t >= from - Eps) break;
            headEnd = Math.Max(headEnd, t + DurationOf(_packet));
        }
        bool hasHead = !double.IsNegativeInfinity(headEnd);
        double removeFrom = hasHead ? Math.Min(headEnd, from) : from;

        if (to >= EndTime - 0.1) return hasHead ? new Cut(removeFrom, double.PositiveInfinity) : null;

        // to 앞뒤의 키프레임 중 가까운 쪽. 앞쪽 것은 from보다 뒤에 있어야 한다.
        double before = double.NaN, after = double.NaN;
        SeekBefore(to);
        while (ReadVideoPacket())
        {
            if ((_packet->flags & ffmpeg.AV_PKT_FLAG_KEY) == 0) continue;
            double t = TimeOf(_packet);
            if (t > to + Eps) { after = t; break; }
            if (t > from + Eps) before = t;
        }
        ffmpeg.av_packet_unref(_packet);

        if (double.IsNaN(before) && double.IsNaN(after)) return null;
        double resume = double.IsNaN(before) ? after
            : double.IsNaN(after) ? before
            : to - before <= after - to ? before : after;
        return new Cut(removeFrom, resume);
    }

    private double StartTime => _in->start_time != ffmpeg.AV_NOPTS_VALUE ? _in->start_time / (double)ffmpeg.AV_TIME_BASE : 0;

    private double EndTime => _in->duration != ffmpeg.AV_NOPTS_VALUE
        ? StartTime + _in->duration / (double)ffmpeg.AV_TIME_BASE : double.PositiveInfinity;

    private bool ReadVideoPacket()
    {
        while (true)
        {
            _cancel.ThrowIfCancellationRequested();
            ffmpeg.av_packet_unref(_packet);
            if (ffmpeg.av_read_frame(_in, _packet) < 0) return false;
            if (_packet->stream_index == _video) return true;
        }
    }

    #endregion

    #region 저장

    private void SaveCore(string output, Cut cut, bool reencode, IProgress<long>? progress)
    {
        OpenOutput(output, reencode);

        bool hasTail = !double.IsInfinity(cut.ResumeAt);
        double removed = (hasTail ? cut.ResumeAt : EndTime) - cut.RemoveFrom;
        double kept = Math.Max(0.001, EndTime - StartTime - removed);
        void Report(double outTime) => progress?.Report((long)Math.Clamp((outTime - StartTime) / kept * 1000, 0, 1000));

        if (cut.RemoveFrom > StartTime + Eps)
            CopySegment(double.NegativeInfinity, cut.RemoveFrom, 0, reencode, Report);
        if (hasTail)
        {
            SeekBefore(cut.ResumeAt);
            CopySegment(cut.ResumeAt, double.PositiveInfinity, cut.ResumeAt - cut.RemoveFrom, reencode, Report);
        }

        if (_videoWritten == 0) throw new InvalidOperationException("저장할 영상이 남아 있지 않습니다.");
        if (reencode) Encode(null);
        ffmpeg.av_write_trailer(_out).ThrowIfError("파일을 마무리할 수 없습니다");
        // 닫을 때 쓰기 오류(디스크 부족 등)가 드러날 수 있으므로 확인한다.
        ffmpeg.avio_closep(&_out->pb).ThrowIfError("파일을 쓸 수 없습니다");
    }

    /// <summary>현재 읽기 위치부터 [start, end) 에 속하는 내용만 shift초 당겨서 쓴다.</summary>
    private void CopySegment(double start, double end, double shift, bool reencode, Action<double> report)
    {
        if (_dec != null) ffmpeg.avcodec_flush_buffers(_dec);
        bool videoDone = false;
        int reportCounter = 0;

        while (true)
        {
            _cancel.ThrowIfCancellationRequested();
            ffmpeg.av_packet_unref(_packet);
            int ret = ffmpeg.av_read_frame(_in, _packet);
            if (ret == ffmpeg.AVERROR_EOF) break;
            ret.ThrowIfError("원본 파일을 읽는 중 오류가 났습니다");

            int index = _packet->stream_index;
            if (index >= _map.Length || _map[index] < 0) continue; // 도중에 새로 나타난 스트림 포함
            double t = TimeOf(_packet);

            // 영상이 끝난 뒤에도 파일 안에서 늦게 나오는 소리가 있을 수 있어 조금 더 읽는다.
            if (videoDone && t > end + 2) break;

            if (index != _video)
            {
                if (t >= start - Eps && t < end - Eps) WritePacket(_packet, shift);
                continue;
            }
            if (videoDone) continue;
            if (++reportCounter % 10 == 0 && t >= start) report(t - shift);

            if (reencode)
            {
                int sent = ffmpeg.avcodec_send_packet(_dec, _packet);
                if (sent < 0 && sent != ffmpeg.AVERROR_INVALIDDATA) sent.ThrowIfError("영상을 디코딩할 수 없습니다");
                videoDone = DrainDecoder(start, end, shift);
            }
            else if (t >= end - Eps) // FindFastCut의 앞부분 끝과 같은 규칙
            {
                videoDone = true;
            }
            else if (t >= start - Eps) // 키프레임보다 먼저 표시되는 프레임(열린 GOP)은 참조가 없어 버린다.
            {
                WritePacket(_packet, shift);
                _videoWritten++;
            }
        }

        if (reencode && !videoDone)
        {
            ffmpeg.avcodec_send_packet(_dec, null);
            DrainDecoder(start, end, shift);
        }
    }

    /// <summary>디코딩된 프레임 중 구간 안의 것만 인코딩한다. 구간 끝을 지났으면 true.</summary>
    private bool DrainDecoder(double start, double end, double shift)
    {
        double tb = ffmpeg.av_q2d(_in->streams[_video]->time_base);
        while (true)
        {
            int ret = ffmpeg.avcodec_receive_frame(_dec, _frame);
            if (ret == ffmpeg.AVERROR(ffmpeg.EAGAIN) || ret == ffmpeg.AVERROR_EOF) return false;
            ret.ThrowIfError("영상을 디코딩할 수 없습니다");

            long ts = _frame->best_effort_timestamp;
            if (ts == ffmpeg.AV_NOPTS_VALUE) continue;
            double t = ts * tb;
            if (t >= end - Eps) return true;
            if (t < start - Eps) continue;

            long pts = ts - (long)Math.Round(shift / tb);
            if (pts <= _lastFramePts) continue;
            _lastFramePts = pts;

            AVFrame* f = ConvertIfNeeded(_frame);
            f->pts = pts;
            f->pict_type = AVPictureType.AV_PICTURE_TYPE_NONE; // 원본의 I/P/B 구분을 따르지 않는다
            Encode(f);
            _videoWritten++;
        }
    }

    private AVFrame* ConvertIfNeeded(AVFrame* src)
    {
        if (src->format == (int)_enc->pix_fmt && src->width == _enc->width && src->height == _enc->height) return src;
        _sws = ffmpeg.sws_getCachedContext(_sws, src->width, src->height, (AVPixelFormat)src->format,
            _enc->width, _enc->height, _enc->pix_fmt, ffmpeg.SWS_BICUBIC, null, null, null);
        if (_sws == null) throw new InvalidOperationException("영상 형식을 변환할 수 없습니다.");
        if (_converted == null) _converted = ffmpeg.av_frame_alloc();
        ffmpeg.av_frame_unref(_converted); // 앞 프레임은 인코더가 참조 중일 수 있으므로 매번 새 버퍼를 쓴다
        ffmpeg.av_frame_copy_props(_converted, src);
        _converted->format = (int)_enc->pix_fmt;
        _converted->width = _enc->width;
        _converted->height = _enc->height;
        ffmpeg.av_frame_get_buffer(_converted, 0).ThrowIfError("프레임 버퍼");
        ffmpeg.sws_scale(_sws, src->data, src->linesize, 0, src->height, _converted->data, _converted->linesize);
        return _converted;
    }

    /// <summary>프레임을 인코딩해 나온 패킷을 쓴다. null이면 남은 것을 모두 내보낸다.</summary>
    private void Encode(AVFrame* frame)
    {
        ffmpeg.avcodec_send_frame(_enc, frame).ThrowIfError("영상을 인코딩할 수 없습니다");
        AVStream* os = _out->streams[_map[_video]];
        while (true)
        {
            _cancel.ThrowIfCancellationRequested();
            int ret = ffmpeg.avcodec_receive_packet(_enc, _encoded);
            if (ret == ffmpeg.AVERROR(ffmpeg.EAGAIN) || ret == ffmpeg.AVERROR_EOF) return;
            ret.ThrowIfError("영상을 인코딩할 수 없습니다");
            ffmpeg.av_packet_rescale_ts(_encoded, _enc->time_base, os->time_base);
            _encoded->stream_index = os->index;
            ffmpeg.av_interleaved_write_frame(_out, _encoded).ThrowIfError("파일을 쓸 수 없습니다");
        }
    }

    /// <summary>입력 패킷을 그대로(시각만 당겨서) 출력에 쓴다.</summary>
    private void WritePacket(AVPacket* p, double shift)
    {
        AVStream* ist = _in->streams[p->stream_index];
        AVStream* ost = _out->streams[_map[p->stream_index]];
        long offset = (long)Math.Round(shift / ffmpeg.av_q2d(ist->time_base));
        if (p->pts != ffmpeg.AV_NOPTS_VALUE) p->pts -= offset;
        if (p->dts != ffmpeg.AV_NOPTS_VALUE) p->dts -= offset;
        ffmpeg.av_packet_rescale_ts(p, ist->time_base, ost->time_base);

        // 이어 붙인 자리에서 dts가 겹치면 뒤로 조금 민다(대부분의 형식은 dts가 늘어나야 한다).
        ref long last = ref _lastDts[ost->index];
        if (p->dts != ffmpeg.AV_NOPTS_VALUE)
        {
            if (last != long.MinValue && p->dts <= last) p->dts = last + 1;
            if (p->pts != ffmpeg.AV_NOPTS_VALUE && p->pts < p->dts) p->pts = p->dts;
            last = p->dts;
        }
        p->stream_index = ost->index;
        p->pos = -1;
        ffmpeg.av_interleaved_write_frame(_out, p).ThrowIfError("파일을 쓸 수 없습니다");
    }

    #endregion

    #region 출력 열기

    private void OpenOutput(string output, bool reencode)
    {
        AVFormatContext* o = null;
        ffmpeg.avformat_alloc_output_context2(&o, null, null, output).ThrowIfError("저장할 수 없는 형식입니다");
        _out = o;

        _map = new int[_in->nb_streams];
        Array.Fill(_map, -1);
        for (int i = 0; i < _map.Length; i++)
        {
            AVStream* ist = _in->streams[i];
            AVCodecParameters* par = ist->codecpar;
            // 자막은 저장할 형식이 지원할 때만. 표지 그림과 데이터 스트림은 넣지 않는다.
            bool keep = i == _video
                || par->codec_type == AVMediaType.AVMEDIA_TYPE_AUDIO
                || (par->codec_type == AVMediaType.AVMEDIA_TYPE_SUBTITLE &&
                    ffmpeg.avformat_query_codec(_out->oformat, par->codec_id, ffmpeg.FF_COMPLIANCE_NORMAL) == 1);
            if (!keep) continue;

            AVStream* ost = ffmpeg.avformat_new_stream(_out, null);
            if (ost == null) throw new OutOfMemoryException("avformat_new_stream");
            _map[i] = ost->index;
            if (i == _video && reencode)
            {
                OpenVideoCodecs(ist);
                ffmpeg.avcodec_parameters_from_context(ost->codecpar, _enc).ThrowIfError("영상 정보");
                CopyDisplaySideData(par, ost->codecpar);
                // Apple 기기에서도 열리도록 mp4/mov의 HEVC는 hvc1로 표시한다.
                if (_enc->codec_id == AVCodecID.AV_CODEC_ID_HEVC && Path.GetExtension(output).ToLowerInvariant() is ".mp4" or ".m4v" or ".mov")
                    ost->codecpar->codec_tag = (uint)('h' | 'v' << 8 | 'c' << 16 | '1' << 24);
                ost->time_base = _enc->time_base;
            }
            else
            {
                ffmpeg.avcodec_parameters_copy(ost->codecpar, par).ThrowIfError("스트림 정보");
                // 저장할 형식에서 쓸 수 있는 태그만 유지하고, 아니면 형식이 알맞은 값을 고르게 한다.
                AVCodecTag** tags = _out->oformat->codec_tag;
                if (tags != null && ffmpeg.av_codec_get_id(tags, par->codec_tag) != par->codec_id)
                    ost->codecpar->codec_tag = 0;
                ost->time_base = ist->time_base;
            }
            ost->avg_frame_rate = ist->avg_frame_rate;
            ost->r_frame_rate = ist->r_frame_rate;
            ost->sample_aspect_ratio = ist->sample_aspect_ratio;
            ost->disposition = ist->disposition;
            ffmpeg.av_dict_copy(&ost->metadata, ist->metadata, 0);
        }
        _lastDts = new long[_out->nb_streams];
        Array.Fill(_lastDts, long.MinValue);
        ffmpeg.av_dict_copy(&_out->metadata, _in->metadata, 0);

        ffmpeg.avio_open(&_out->pb, output, ffmpeg.AVIO_FLAG_WRITE).ThrowIfError("파일을 만들 수 없습니다");
        ffmpeg.avformat_write_header(_out, null).ThrowIfError("이 형식으로 저장할 수 없습니다");
    }

    private void OpenVideoCodecs(AVStream* ist)
    {
        AVCodec* dec = ffmpeg.avcodec_find_decoder(ist->codecpar->codec_id);
        if (dec == null) throw new InvalidOperationException("영상 디코더가 없습니다.");
        _dec = ffmpeg.avcodec_alloc_context3(dec);
        ffmpeg.avcodec_parameters_to_context(_dec, ist->codecpar).ThrowIfError("영상 정보");
        _dec->pkt_timebase = ist->time_base;
        _dec->thread_count = 0; // CPU 코어 수에 맞춤
        ffmpeg.avcodec_open2(_dec, dec, null).ThrowIfError("영상 디코더를 열 수 없습니다");
        _frame = ffmpeg.av_frame_alloc();
        _encoded = ffmpeg.av_packet_alloc();

        // 8비트는 H.264, 10비트 이상(HDR 등)은 HEVC 10비트로 저장한다.
        AVPixFmtDescriptor* desc = ffmpeg.av_pix_fmt_desc_get(_dec->pix_fmt);
        bool highDepth = desc != null && desc->comp[0].depth > 8;
        string name = highDepth ? "libx265" : "libx264";
        AVCodec* enc = ffmpeg.avcodec_find_encoder_by_name(name);
        if (enc == null) throw new InvalidOperationException($"영상 인코더({name})가 없습니다.");

        _enc = ffmpeg.avcodec_alloc_context3(enc);
        // 4:2:0은 가로세로가 짝수여야 한다.
        _enc->width = _dec->width & ~1;
        _enc->height = _dec->height & ~1;
        _enc->pix_fmt = highDepth ? AVPixelFormat.AV_PIX_FMT_YUV420P10LE
            : _dec->pix_fmt == AVPixelFormat.AV_PIX_FMT_YUVJ420P ? AVPixelFormat.AV_PIX_FMT_YUVJ420P
            : AVPixelFormat.AV_PIX_FMT_YUV420P;
        _enc->time_base = ist->time_base;
        AVRational rate = ffmpeg.av_guess_frame_rate(_in, ist, null);
        if (rate.num > 0 && rate.den > 0) _enc->framerate = rate;
        _enc->sample_aspect_ratio = ffmpeg.av_guess_sample_aspect_ratio(_in, ist, null);
        _enc->color_range = _dec->color_range;
        _enc->color_primaries = _dec->color_primaries;
        _enc->color_trc = _dec->color_trc;
        _enc->colorspace = _dec->colorspace;
        _enc->chroma_sample_location = _dec->chroma_sample_location;
        if ((_out->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0) _enc->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
        ffmpeg.av_opt_set(_enc->priv_data, "preset", "fast", 0);
        ffmpeg.av_opt_set(_enc->priv_data, "crf", highDepth ? "20" : "18", 0); // 눈으로 구별하기 어려운 화질
        if (highDepth) ffmpeg.av_opt_set(_enc->priv_data, "x265-params", "log-level=error", 0);
        ffmpeg.avcodec_open2(_enc, enc, null).ThrowIfError("영상 인코더를 열 수 없습니다");
    }

    /// <summary>회전 정보와 HDR 밝기 정보는 다시 인코딩해도 유지한다.</summary>
    private static void CopyDisplaySideData(AVCodecParameters* src, AVCodecParameters* dst)
    {
        for (int i = 0; i < src->nb_coded_side_data; i++)
        {
            AVPacketSideData* sd = &src->coded_side_data[i];
            if (sd->type is not (AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX
                or AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA
                or AVPacketSideDataType.AV_PKT_DATA_CONTENT_LIGHT_LEVEL)) continue;
            AVPacketSideData* copy = ffmpeg.av_packet_side_data_new(&dst->coded_side_data, &dst->nb_coded_side_data, sd->type, sd->size, 0);
            if (copy != null) Buffer.MemoryCopy(sd->data, copy->data, (long)copy->size, (long)sd->size);
        }
    }

    #endregion

    #region 읽기 도우미

    private double TimeOf(AVPacket* p)
    {
        long ts = p->pts != ffmpeg.AV_NOPTS_VALUE ? p->pts : p->dts;
        return ts == ffmpeg.AV_NOPTS_VALUE ? 0 : ts * ffmpeg.av_q2d(_in->streams[p->stream_index]->time_base);
    }

    private double DurationOf(AVPacket* p)
    {
        AVStream* st = _in->streams[p->stream_index];
        if (p->duration > 0) return p->duration * ffmpeg.av_q2d(st->time_base);
        AVRational r = ffmpeg.av_guess_frame_rate(_in, st, null);
        return r.num > 0 && r.den > 0 ? r.den / (double)r.num : 0;
    }

    /// <summary>
    /// time보다 앞의 키프레임에서 읽기 시작하도록 옮긴다. 영상과 소리가 파일 안에서 어긋나 있어도
    /// time의 소리를 놓치지 않게 1초 여유를 둔다. 색인이 부정확해 늦은 곳에 떨어지면 더 앞으로 다시 옮긴다.
    /// </summary>
    private void SeekBefore(double time)
    {
        double tb = ffmpeg.av_q2d(_in->streams[_video]->time_base);
        foreach (double margin in new[] { 1.0, 10.0, 60.0 })
        {
            double target = time - margin;
            if (target <= StartTime) break;
            long ts = (long)(target / tb);
            if (ffmpeg.av_seek_frame(_in, _video, ts, ffmpeg.AVSEEK_FLAG_BACKWARD) < 0 || !ReadVideoPacket()) continue;
            bool ok = (_packet->flags & ffmpeg.AV_PKT_FLAG_KEY) != 0 && TimeOf(_packet) <= target + Eps;
            ffmpeg.av_packet_unref(_packet);
            // 확인하느라 읽은 만큼 되돌린다.
            if (ok && ffmpeg.av_seek_frame(_in, _video, ts, ffmpeg.AVSEEK_FLAG_BACKWARD) >= 0) return;
        }
        // 파일 앞부분이거나 정확한 탐색이 되지 않으면 처음부터 읽는다.
        long first = _in->start_time != ffmpeg.AV_NOPTS_VALUE ? _in->start_time : 0;
        if (ffmpeg.av_seek_frame(_in, -1, first, ffmpeg.AVSEEK_FLAG_BACKWARD) < 0)
            ffmpeg.av_seek_frame(_in, -1, 0, ffmpeg.AVSEEK_FLAG_BYTE).ThrowIfError("원본 파일에서 위치를 옮길 수 없습니다");
    }

    #endregion

    public void Dispose()
    {
        fixed (AVPacket** p = &_packet) ffmpeg.av_packet_free(p);
        fixed (AVPacket** p = &_encoded) ffmpeg.av_packet_free(p);
        fixed (AVFrame** p = &_frame) ffmpeg.av_frame_free(p);
        fixed (AVFrame** p = &_converted) ffmpeg.av_frame_free(p);
        fixed (AVCodecContext** p = &_dec) ffmpeg.avcodec_free_context(p);
        fixed (AVCodecContext** p = &_enc) ffmpeg.avcodec_free_context(p);
        if (_sws != null) { ffmpeg.sws_freeContext(_sws); _sws = null; }
        if (_out != null)
        {
            if (_out->pb != null) ffmpeg.avio_closep(&_out->pb);
            ffmpeg.avformat_free_context(_out);
            _out = null;
        }
        fixed (AVFormatContext** p = &_in) ffmpeg.avformat_close_input(p);
    }
}
