using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyPlayer;

/// <summary>재생 목록의 한 곡.</summary>
internal sealed class PlaylistEntry
{
    public string Path { get; set; } = "";
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public double Duration { get; set; }

    /// <summary>다음 곡 선정(순서/셔플/반복)에 포함할지.</summary>
    public bool Checked { get; set; } = true;

    /// <summary>이 곡을 재생하면서 정한 볼륨 0~100. 정한 적이 없으면 null(기본 볼륨으로 재생).</summary>
    public int? Volume { get; set; }

    [JsonIgnore]
    public string DisplayTitle => Title ?? System.IO.Path.GetFileNameWithoutExtension(Path);
}

/// <summary>
/// 오디오 재생 목록. 동영상 파일도 넣을 수 있고, 목록에서 재생하면 소리만 나온다. %APPDATA%\MyPlayer\playlist.json 에 저장된다.
/// 다음 곡은 체크된 항목 중에서 순서대로(또는 셔플로) 고르고, 반복이면 끝에서 처음으로 돌아간다.
/// </summary>
internal sealed class Playlist
{
    private static readonly string FilePath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MyPlayer", "playlist.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public List<PlaylistEntry> Items { get; set; } = new();

    // 셔플: 이번 한 바퀴에서 이미 재생한 곡(저장하지 않음)
    private readonly HashSet<string> _shufflePlayed = new(StringComparer.OrdinalIgnoreCase);

    public static Playlist Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<Playlist>(File.ReadAllText(FilePath)) ?? new Playlist();
        }
        catch
        {
            // 손상된 파일은 무시하고 빈 목록으로 시작
        }
        return new Playlist();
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
            // 저장 실패는 재생에 영향을 주지 않는다.
        }
    }

    public PlaylistEntry? Find(string path) =>
        Items.FirstOrDefault(e => string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase));

    /// <summary>목록에 없으면 끝에 추가하고, 있으면 태그 정보만 갱신한다(체크 상태와 순서는 유지).</summary>
    public PlaylistEntry AddOrUpdate(string path, string? title, string? artist, double duration)
    {
        PlaylistEntry? e = Find(path);
        if (e == null)
        {
            e = new PlaylistEntry { Path = path };
            Items.Add(e);
        }
        e.Title = title;
        e.Artist = artist;
        if (duration > 0) e.Duration = duration;
        return e;
    }

    public void Remove(IEnumerable<PlaylistEntry> entries)
    {
        foreach (PlaylistEntry e in entries.ToList())
        {
            Items.Remove(e);
            _shufflePlayed.Remove(e.Path);
        }
    }

    /// <summary>목록 순서에서 현재 곡 앞의 체크된 곡. 처음까지 없으면 반복일 때 끝에서부터. 없으면 null.</summary>
    public PlaylistEntry? PickPrevious(string currentPath, bool repeat, ISet<string> skip)
    {
        bool Usable(PlaylistEntry e) => e.Checked && !skip.Contains(e.Path);
        int index = Items.FindIndex(e => string.Equals(e.Path, currentPath, StringComparison.OrdinalIgnoreCase));
        for (int i = index - 1; i >= 0; i--)
            if (Usable(Items[i])) return Items[i];
        if (!repeat) return null;
        for (int i = Items.Count - 1; i > index; i--)
            if (Usable(Items[i])) return Items[i];
        return null;
    }

    /// <summary>셔플 순서를 새로 시작한다(셔플을 켜거나 목록을 크게 바꿨을 때).</summary>
    public void ResetShuffle() => _shufflePlayed.Clear();

    /// <summary>
    /// 현재 곡(currentPath)이 끝났을 때 다음에 재생할 곡. 없으면 null(재생 종료).
    /// skip: 이번 선정에서 제외할 곡(파일이 없어 건너뛴 곡 등).
    /// </summary>
    public PlaylistEntry? PickNext(string? currentPath, bool shuffle, bool repeat, Random rng, ISet<string>? skip = null)
    {
        bool Usable(PlaylistEntry e) => e.Checked && (skip == null || !skip.Contains(e.Path));
        List<PlaylistEntry> usable = Items.Where(Usable).ToList();
        if (usable.Count == 0) return null;

        if (shuffle)
        {
            if (currentPath != null) _shufflePlayed.Add(currentPath);
            var candidates = usable.Where(e => !_shufflePlayed.Contains(e.Path)).ToList();
            if (candidates.Count == 0)
            {
                if (!repeat) return null;
                // 한 바퀴를 다 돌았으면 새로 시작(가능하면 방금 곡은 바로 다시 고르지 않음)
                _shufflePlayed.Clear();
                candidates = usable.Where(e => !string.Equals(e.Path, currentPath, StringComparison.OrdinalIgnoreCase)).ToList();
                if (candidates.Count == 0) candidates = usable;
            }
            PlaylistEntry pick = candidates[rng.Next(candidates.Count)];
            _shufflePlayed.Add(pick.Path);
            return pick;
        }

        // 순서대로: 현재 곡 다음의 체크된 곡. 끝까지 없으면 반복일 때 처음부터(현재 곡 포함).
        int index = currentPath == null ? -1
            : Items.FindIndex(e => string.Equals(e.Path, currentPath, StringComparison.OrdinalIgnoreCase));
        for (int i = index + 1; i < Items.Count; i++)
            if (Usable(Items[i])) return Items[i];
        if (!repeat) return null;
        for (int i = 0; i <= index && i < Items.Count; i++)
            if (Usable(Items[i])) return Items[i];
        return null;
    }
}
