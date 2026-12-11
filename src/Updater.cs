using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MyPlayer;

/// <summary>
/// GitHub Releases(stjeong/MyPlayer)의 최신 버전을 확인하고, 내려받아 설치한다.
///  - zip 설치본: 내려받은 zip을 풀고, MyPlayer가 끝나면 설치 폴더에 덮어쓴 뒤 다시 실행하는 스크립트를 띄운다.
///    (ffmpeg 폴더와 사용자 파일은 지우지 않는다. 설치 폴더에 쓸 수 없으면 관리자 권한으로 복사)
///  - MSIX 설치본: 내려받은 .msix를 열어 앱 설치 관리자에 맡긴다.
/// </summary>
internal static class Updater
{
    private const string LatestReleaseApi = "https://api.github.com/repos/stjeong/MyPlayer/releases/latest";

    private static readonly HttpClient Http = CreateHttpClient();

    /// <summary>실행 중인 버전(csproj의 Version, 세 자리).</summary>
    public static Version CurrentVersion { get; } = Normalize(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0));

    /// <summary>마지막 확인에서 찾은, 지금보다 새 버전. 없으면 null.</summary>
    public static ReleaseInfo? NewerRelease { get; private set; }

    /// <summary>NewerRelease가 바뀌었을 때(UI 스레드가 아닐 수 있음).</summary>
    public static event Action? NewerReleaseChanged;

    public sealed record ReleaseInfo(Version Version, string Tag, string PageUrl, Asset? Zip, Asset? Msix);
    public sealed record Asset(string Name, string Url, long Size, string? Sha256);

    /// <summary>MSIX로 설치되어 실행 중인지.</summary>
    public static bool IsPackaged
    {
        get
        {
            try
            {
                int length = 0;
                return GetCurrentPackageFullName(ref length, null) != APPMODEL_ERROR_NO_PACKAGE;
            }
            catch
            {
                return false; // Windows 7 등 API가 없을 때
            }
        }
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MyPlayer-Updater");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return http;
    }

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0));

    /// <summary>GitHub에서 최신 릴리스를 읽는다. 지금보다 새 버전이면 NewerRelease에 기록한다.</summary>
    public static async Task<ReleaseInfo> CheckAsync(CancellationToken cancel = default)
    {
        using var response = await Http.GetAsync(LatestReleaseApi, cancel);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancel);
        JsonElement root = json.RootElement;

        string tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out Version? version))
            throw new InvalidDataException($"릴리스 태그에서 버전을 읽지 못했습니다: {tag}");
        version = Normalize(version);

        Asset? zip = null, msix = null;
        foreach (JsonElement a in root.GetProperty("assets").EnumerateArray())
        {
            string name = a.GetProperty("name").GetString() ?? "";
            string? digest = a.TryGetProperty("digest", out JsonElement d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
            var asset = new Asset(name, a.GetProperty("browser_download_url").GetString() ?? "", a.GetProperty("size").GetInt64(),
                digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null);
            if (name.EndsWith("-win-x64.zip", StringComparison.OrdinalIgnoreCase)) zip = asset;
            else if (name.EndsWith("-win-x64.msix", StringComparison.OrdinalIgnoreCase)) msix = asset;
        }

        var info = new ReleaseInfo(version, tag, root.GetProperty("html_url").GetString() ?? "", zip, msix);
        ReleaseInfo? newer = version > CurrentVersion ? info : null;
        if (newer?.Version != NewerRelease?.Version)
        {
            NewerRelease = newer;
            NewerReleaseChanged?.Invoke();
        }
        return info;
    }

    /// <summary>이 설치 방식(zip/MSIX)에 맞는 설치 파일.</summary>
    public static Asset? AssetFor(ReleaseInfo info) => IsPackaged ? info.Msix : info.Zip;

    /// <summary>설치 파일을 임시 폴더에 내려받고, GitHub가 알려 준 SHA-256과 맞는지 확인한다.</summary>
    public static async Task<string> DownloadAsync(Asset asset, IProgress<long> progress, CancellationToken cancel)
    {
        string dir = Path.Combine(Path.GetTempPath(), "MyPlayer-update");
        if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        Directory.CreateDirectory(dir);
        string file = Path.Combine(dir, asset.Name);

        using var response = await Http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, cancel);
        response.EnsureSuccessStatusCode();
        await using (var source = await response.Content.ReadAsStreamAsync(cancel))
        await using (var target = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                hash.AppendData(buffer, 0, read);
                done += read;
                progress.Report(done);
            }
            string actual = Convert.ToHexString(hash.GetHashAndReset());
            if (asset.Sha256 != null && !actual.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"{asset.Name}의 내용이 예상과 다릅니다(SHA-256 불일치).");
        }
        return file;
    }

    /// <summary>
    /// 내려받은 파일로 설치를 시작한다. 성공하면 호출한 쪽에서 MyPlayer를 끝내야 한다.
    /// zip은 MyPlayer가 끝나기를 기다렸다가 덮어쓰고 다시 실행하는 스크립트를 띄운다.
    /// </summary>
    public static void StartInstall(string file)
    {
        if (file.EndsWith(".msix", StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            return;
        }

        string dir = Path.GetDirectoryName(file)!;
        string extracted = Path.Combine(dir, "files");
        ZipFile.ExtractToDirectory(file, extracted, overwriteFiles: true);
        if (!File.Exists(Path.Combine(extracted, "MyPlayer.exe")))
            throw new InvalidDataException("내려받은 zip에 MyPlayer.exe가 없습니다.");

        string installDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        string exe = Environment.ProcessPath ?? Path.Combine(installDir, "MyPlayer.exe");
        string script = Path.Combine(dir, "install.ps1");
        // Windows PowerShell 5.1은 BOM이 없으면 UTF-8 스크립트를 ANSI로 읽는다.
        File.WriteAllText(script, InstallScript, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var psi = new ProcessStartInfo("powershell.exe")
        {
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{script}\" " +
                        $"-ProcessId {Environment.ProcessId} -Source \"{extracted}\" -Target \"{installDir}\" -Exe \"{exe}\"",
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        if (!CanWrite(installDir)) psi.Verb = "runas"; // Program Files 등: 관리자 권한으로 복사
        Process.Start(psi);
    }

    private static bool CanWrite(string dir)
    {
        try
        {
            string probe = Path.Combine(dir, ".update-write-test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch
        {
            return false;
        }
    }

    // MyPlayer가 끝나기를 기다렸다가 새 파일을 설치 폴더에 덮어쓰고(/E: 하위 폴더 포함, 기존 파일은 지우지 않음) 다시 실행한다.
    private const string InstallScript = """
        param([int]$ProcessId, [string]$Source, [string]$Target, [string]$Exe)
        try { Wait-Process -Id $ProcessId -Timeout 120 -ErrorAction Stop } catch { }
        Start-Sleep -Milliseconds 500
        robocopy $Source $Target /E /R:10 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
        $code = $LASTEXITCODE
        if ($code -ge 8) {
            Add-Type -AssemblyName System.Windows.Forms
            [System.Windows.Forms.MessageBox]::Show("업데이트 파일을 설치 폴더에 복사하지 못했습니다 (robocopy $code).`n`n$Target", "MyPlayer 업데이트") | Out-Null
        }
        Start-Process -FilePath $Exe
        Remove-Item -LiteralPath $Source -Recurse -Force -ErrorAction SilentlyContinue
        """;

    private const int APPMODEL_ERROR_NO_PACKAGE = 15700;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);
}
