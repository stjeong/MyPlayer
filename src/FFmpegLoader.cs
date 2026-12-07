using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace MyPlayer;

internal static unsafe class FFmpegLoader
{
    public static void Initialize()
    {
        string exeDir = AppContext.BaseDirectory;
        string candidate = Path.Combine(exeDir, "ffmpeg", "bin");
        if (Directory.Exists(candidate)) ExtractZippedLibraries(candidate);
        ffmpeg.RootPath = Directory.Exists(candidate) ? candidate : exeDir;

        // 실제로 DLL을 불러와 본다(실패 시 예외).
        _ = ffmpeg.av_version_info();
        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_QUIET);
    }

    /// <summary>용량 때문에 압축해 둔 DLL(ffmpeg\bin 안).</summary>
    private const string ZippedLibrary = "avcodec-61.zip";

    /// <summary>
    /// ffmpeg\bin 의 avcodec-61.zip을 처리한다.
    /// avcodec-61.dll이 이미 있으면 zip만 지우고, 없으면 그 폴더에 압축을 푼 뒤 zip을 지운다.
    /// 압축 해제에 실패하면 zip은 남겨 두어 다음 실행에서 다시 시도한다.
    /// </summary>
    private static void ExtractZippedLibraries(string dir)
    {
        string zip = Path.Combine(dir, ZippedLibrary);
        if (!File.Exists(zip)) return;
        try
        {
            string dll = Path.ChangeExtension(zip, ".dll");
            if (!File.Exists(dll))
                System.IO.Compression.ZipFile.ExtractToDirectory(zip, dir, overwriteFiles: true);
            File.Delete(zip);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FFmpeg zip 처리 실패 ({zip}): {ex.Message}");
        }
    }

    public static string Version => ffmpeg.av_version_info() ?? "?";

    public static string ErrorText(int error)
    {
        const int size = 1024;
        byte* buf = stackalloc byte[size];
        ffmpeg.av_strerror(error, buf, size);
        return Marshal.PtrToStringAnsi((IntPtr)buf) ?? $"error {error}";
    }

    public static string? Str(byte* p) => p == null ? null : Marshal.PtrToStringUTF8((IntPtr)p);

    public static int ThrowIfError(this int error, string what)
    {
        if (error < 0) throw new InvalidOperationException($"{what}: {ErrorText(error)}");
        return error;
    }
}
