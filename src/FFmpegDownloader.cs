using System.Security.Cryptography;

namespace MyPlayer;

/// <summary>
/// FFmpeg DLL이 없을 때(릴리스 빌드는 FFmpeg를 포함하지 않음) GitHub 저장소의 lib 폴더에서 내려받는다.
/// 받을 파일은 커밋을 고정한 주소와 SHA-256으로 확인하므로, 저장소가 바뀌거나 내용이 다르면 설치하지 않는다.
/// lib을 바꾸면 Commit과 Files(크기, 해시)를 함께 고쳐야 한다.
/// </summary>
internal static class FFmpegDownloader
{
    private const string Commit = "988d38894dbff6fbcce854182e899eafe5201dfe";
    private const string BaseUrl = "https://raw.githubusercontent.com/stjeong/MyPlayer/" + Commit + "/lib/";

    private static readonly (string Name, long Size, string Sha256)[] Files =
    {
        ("avutil-59.dll", 2838528, "69fcc68977fffb4758be62441e9f157e908f4188d4fe3fb83d659b9841530176"),
        ("swresample-5.dll", 671232, "25b63c254a78c0e2d74fe63f2650a9e99fe1674d92dd783edaa60f4352c0f959"),
        ("swscale-8.dll", 705024, "0da8b3e926effd27bc41f7b5ace37311cdd8a59865e9a6eded818f03d565f9a5"),
        ("avformat-61.dll", 22121472, "2c9b52d44a9ae6678cfd2956a8b37f746ce4ee4e0e6e37584542bdd18c5bff1b"),
        ("avcodec-61.zip", 34126086, "0fff1e440f861b23e2c107e05fc40c5ec8d56c041c260fbed86aef51257ba0ce"),
    };

    public static long TotalBytes => Files.Sum(f => f.Size);

    /// <summary>
    /// 받을 폴더: 실행 파일 옆 ffmpeg\bin에 쓸 수 있으면 그곳, 아니면(Program Files, MSIX 등)
    /// %LOCALAPPDATA%\MyPlayer\ffmpeg\bin.
    /// </summary>
    public static string ChooseTargetDir()
    {
        string local = Path.Combine(AppContext.BaseDirectory, "ffmpeg", "bin");
        return CanWrite(local) ? local : FFmpegLoader.UserLibraryDir;
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 모든 파일을 dir에 받는다. progress에는 지금까지 받은 바이트 수를 알린다.
    /// 파일마다 임시 이름(.part)으로 받고 해시를 확인한 뒤에 제 이름으로 바꾼다.
    /// </summary>
    public static async Task DownloadAsync(string dir, IProgress<long> progress, CancellationToken cancel)
    {
        Directory.CreateDirectory(dir);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MyPlayer");
        long done = 0;
        var buffer = new byte[81920];

        foreach (var (name, size, sha256) in Files)
        {
            string target = Path.Combine(dir, name);
            // 이미 받아 둔 파일(또는 zip이 풀린 dll)은 건너뛴다.
            if (File.Exists(target) && new FileInfo(target).Length == size ||
                name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.ChangeExtension(target, ".dll")))
            {
                done += size;
                progress.Report(done);
                continue;
            }

            string part = target + ".part";
            try
            {
                using (var response = await http.GetAsync(BaseUrl + name, HttpCompletionOption.ResponseHeadersRead, cancel))
                {
                    response.EnsureSuccessStatusCode();
                    await using var source = await response.Content.ReadAsStreamAsync(cancel);
                    await using var file = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
                    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    int read;
                    while ((read = await source.ReadAsync(buffer, cancel)) > 0)
                    {
                        await file.WriteAsync(buffer.AsMemory(0, read), cancel);
                        hash.AppendData(buffer, 0, read);
                        done += read;
                        progress.Report(done);
                    }
                    string actual = Convert.ToHexString(hash.GetHashAndReset());
                    if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException($"{name}의 내용이 예상과 다릅니다(SHA-256 불일치).");
                }
                File.Move(part, target, overwrite: true);
            }
            finally
            {
                if (File.Exists(part)) File.Delete(part);
            }
        }
    }
}
