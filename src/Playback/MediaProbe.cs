using FFmpeg.AutoGen;

namespace MyPlayer.Playback;

/// <summary>
/// 파일을 재생하지 않고 열어 보기만 한다(재생 목록에 넣을 때 오디오 전용인지와 태그를 읽는 용도).
/// 어느 스레드에서나 호출할 수 있다.
/// </summary>
internal static unsafe class MediaProbe
{
    public sealed record Result(bool AudioOnly, string? Title, string? Artist, double Duration);

    /// <summary>열 수 없거나 소리가 없는 파일이면 null.</summary>
    public static Result? Probe(string path)
    {
        AVFormatContext* fmt = null;
        try
        {
            if (ffmpeg.avformat_open_input(&fmt, path, null, null) < 0) return null;
            if (ffmpeg.avformat_find_stream_info(fmt, null) < 0) return null;

            bool hasAudio = false, hasVideo = false;
            for (int i = 0; i < fmt->nb_streams; i++)
            {
                AVStream* st = fmt->streams[i];
                AVMediaType type = st->codecpar->codec_type;
                if (type == AVMediaType.AVMEDIA_TYPE_AUDIO) hasAudio = true;
                // 표지 그림(attached pic)은 영상으로 치지 않는다.
                else if (type == AVMediaType.AVMEDIA_TYPE_VIDEO && (st->disposition & ffmpeg.AV_DISPOSITION_ATTACHED_PIC) == 0)
                    hasVideo = true;
            }
            if (!hasAudio) return null;

            double duration = fmt->duration != ffmpeg.AV_NOPTS_VALUE ? fmt->duration / (double)ffmpeg.AV_TIME_BASE : 0;
            return new Result(!hasVideo, ReadTag(fmt, "title"), ReadTag(fmt, "artist") ?? ReadTag(fmt, "album_artist"), duration);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (fmt != null) ffmpeg.avformat_close_input(&fmt);
        }
    }

    /// <summary>컨테이너 또는 스트림의 태그 값(대소문자 무시). 없거나 비어 있으면 null.</summary>
    public static string? ReadTag(AVFormatContext* fmt, string key)
    {
        AVDictionaryEntry* e = ffmpeg.av_dict_get(fmt->metadata, key, null, 0);
        for (int i = 0; e == null && i < fmt->nb_streams; i++)
            e = ffmpeg.av_dict_get(fmt->streams[i]->metadata, key, null, 0);
        string? value = e != null ? FFmpegLoader.Str(e->value)?.Trim() : null;
        return string.IsNullOrEmpty(value) ? null : FixLegacyEncoding(value);
    }

    /// <summary>
    /// 오래된 ID3 태그는 "ISO-8859-1"로 표시돼 있어도 실제로는 시스템 코드 페이지(한국어 Windows는 CP949)로
    /// 저장된 경우가 많다. FFmpeg가 Latin-1로 풀어 깨진 문자열이면 원래 바이트로 되돌려 시스템 코드 페이지로 다시 읽는다.
    /// </summary>
    public static string FixLegacyEncoding(string value)
    {
        if (value.Any(c => c > 0xFF) || !value.Any(c => c >= 0x80)) return value; // 이미 유니코드이거나 ASCII
        try
        {
            System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
            int codePage = System.Globalization.CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
            if (codePage == 1252 || codePage == 28591) return value; // 서유럽 시스템이면 Latin-1이 맞음
            var legacy = System.Text.Encoding.GetEncoding(codePage,
                System.Text.EncoderFallback.ExceptionFallback, System.Text.DecoderFallback.ExceptionFallback);
            byte[] raw = value.Select(c => (byte)c).ToArray();
            return legacy.GetString(raw);
        }
        catch
        {
            return value; // 그 코드 페이지로도 올바르지 않으면 그대로
        }
    }
}
