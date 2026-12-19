using System.Text.Json;

namespace MyPlayer;

/// <summary>%APPDATA%\MyPlayer\settings.json 에 저장되는 사용자 설정.</summary>
internal sealed class AppSettings
{
    /// <summary>동영상 재생 시 하드웨어 가속 디코더 사용 여부(기본값: 사용).</summary>
    public bool HardwareAcceleration { get; set; } = true;

    /// <summary>지금 적용 중인 테마(다크면 true). <see cref="ThemeMode"/>가 기본이면 DeskInfo에서 받은 마지막 값이다.</summary>
    public bool DarkTheme { get; set; }

    /// <summary>보기 > 테마: Light, Dark, 또는 기본(DeskInfo의 테마를 따름).</summary>
    public ThemeMode ThemeMode { get; set; } = ThemeMode.Default;

    /// <summary>볼륨 0~100(기본값 100).</summary>
    public int Volume { get; set; } = 100;

    public bool Muted { get; set; }

    /// <summary>재생 목록: 다음 곡을 무작위로 고름.</summary>
    public bool Shuffle { get; set; }

    /// <summary>재생 목록: 끝까지 재생하면 처음부터 다시(셔플이면 새 순서로).</summary>
    public bool Repeat { get; set; }

    /// <summary>최근 이미지 목록: Del 키로 항목을 지울 때 실제 파일도 지움(휴지통으로).</summary>
    public bool DeleteImageFiles { get; set; }

    /// <summary>오디오 레이아웃의 재생 목록 너비(창 너비에 대한 비율). 분할 막대로 조절한다.</summary>
    public double PlaylistPanelRatio { get; set; } = 0.45;

    /// <summary>이미지 레이아웃의 최근 이미지 목록 너비(창 너비에 대한 비율). 분할 막대로 조절한다.</summary>
    public double ImagesPanelRatio { get; set; } = 0.45;

    /// <summary>마지막으로 닫은 창이 보고 있던 레이아웃. 다음 실행 때 이 레이아웃으로 시작한다.</summary>
    public ViewLayout LastLayout { get; set; } = ViewLayout.Video;

    /// <summary>최근에 재생한 동영상/음악 파일(가장 최근이 맨 앞). 최대 <see cref="MaxRecentFiles"/>개.</summary>
    public List<string> RecentFiles { get; set; } = new();

    public const int MaxRecentFiles = 50;

    /// <summary>재생한 파일을 최근 파일 목록 맨 앞에 넣는다(이미 있으면 앞으로 옮김). 저장은 호출한 쪽에서.</summary>
    public void AddRecentFile(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > MaxRecentFiles) RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
    }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyPlayer", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // 손상된 설정 파일은 무시하고 기본값 사용
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception ex)
        {
            MessageBox.Show("설정을 저장하지 못했습니다.\n\n" + ex.Message, "MyPlayer",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
