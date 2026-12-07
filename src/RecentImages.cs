using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyPlayer;

/// <summary>최근에 연 이미지 한 개.</summary>
internal sealed class RecentImageEntry
{
    public string Path { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public long Size { get; set; }
    public DateTime LastOpened { get; set; }

    [JsonIgnore]
    public string FileName => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// 최근에 연 이미지 목록. 항상 파일 이름순(탐색기와 같은 자연 정렬)으로 유지한다. 오디오 재생 목록과 따로 %APPDATA%\MyPlayer\images.json 에 저장된다.
/// 파일이 없어진 항목은 <see cref="RemoveMissing"/>로 자동 삭제한다.
/// </summary>
internal sealed class RecentImages
{
    public const int MaxItems = 500;

    public static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".ico" };

    public static bool IsImageFile(string path) => Extensions.Contains(System.IO.Path.GetExtension(path));

    private static readonly string FilePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyPlayer", "images.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public List<RecentImageEntry> Items { get; set; } = new();

    public static RecentImages Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                RecentImages images = JsonSerializer.Deserialize<RecentImages>(File.ReadAllText(FilePath)) ?? new RecentImages();
                images.Items.Sort(CompareByName); // 예전 버전이 '최근순'으로 저장한 파일도 이름순으로
                return images;
            }
        }
        catch
        {
            // 손상된 파일은 무시
        }
        return new RecentImages();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 저장 실패는 보기에 영향을 주지 않는다.
        }
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string x, string y);

    /// <summary>파일 이름을 탐색기와 같은 자연 정렬로 비교한다("2.jpg"가 "10.jpg"보다 앞).</summary>
    public static int CompareFileNames(string pathA, string pathB) =>
        StrCmpLogicalW(System.IO.Path.GetFileName(pathA), System.IO.Path.GetFileName(pathB));

    /// <summary>목록의 정렬 기준: 파일 이름, 같으면 전체 경로.</summary>
    private static int CompareByName(RecentImageEntry a, RecentImageEntry b)
    {
        int c = CompareFileNames(a.Path, b.Path);
        return c != 0 ? c : string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 열었거나 추가한 이미지의 정보를 갱신한다(없으면 이름순 자리에 새로 추가).
    /// 최대 개수를 넘으면 가장 오래전에 연 것부터 뺀다(keepPath 항목은 빼지 않음).
    /// </summary>
    public RecentImageEntry Touch(string path, int width, int height, long size, string? keepPath = null)
    {
        RecentImageEntry? e = Items.FirstOrDefault(i => string.Equals(i.Path, path, StringComparison.OrdinalIgnoreCase));
        if (e == null)
        {
            e = new RecentImageEntry { Path = path };
            Items.Add(e);
        }
        e.Width = width;
        e.Height = height;
        e.Size = size;
        e.LastOpened = DateTime.Now;
        while (Items.Count > MaxItems)
        {
            RecentImageEntry? oldest = Items
                .Where(i => i != e && !string.Equals(i.Path, keepPath, StringComparison.OrdinalIgnoreCase))
                .MinBy(i => i.LastOpened);
            if (oldest == null) break;
            Items.Remove(oldest);
        }
        Items.Sort(CompareByName);
        return e;
    }

    public void Remove(IEnumerable<RecentImageEntry> entries)
    {
        foreach (RecentImageEntry e in entries.ToList()) Items.Remove(e);
    }

    /// <summary>파일이 더 이상 없는 항목을 지운다. 지운 개수를 돌려준다.</summary>
    public int RemoveMissing()
    {
        return Items.RemoveAll(e =>
        {
            try { return !File.Exists(e.Path); }
            catch { return true; }
        });
    }
}
