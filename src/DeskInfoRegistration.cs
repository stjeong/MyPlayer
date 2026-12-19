using System.Diagnostics;

namespace MyPlayer;

/// <summary>
/// 실행 중인 동안 DeskInfo에 이 프로세스를 알린다.
/// 시작할 때 <c>DeskInfo.exe --add-program MyPlayer [pid]</c>, 끝날 때 <c>DeskInfo.exe --del-program [pid]</c>를 실행한다.
/// Windows "시작" 메뉴에 DeskInfo 바로 가기(DeskInfo.lnk)가 있을 때만, 그 바로 가기가 가리키는 DeskInfo.exe로 실행한다.
/// 등록돼 있지 않거나 실행에 실패하면 아무것도 하지 않는다(MyPlayer 실행에는 영향 없음).
/// </summary>
internal static class DeskInfoRegistration
{
    private static bool _added;
    private static string? _exe; // 시작할 때 찾은 DeskInfo.exe(끝날 때도 같은 것을 쓴다)

    public static void Add()
    {
        _exe = FindInStartMenu();
        _added = Run("--add-program", "MyPlayer", Environment.ProcessId.ToString());
    }

    public static void Remove()
    {
        if (!_added) return;
        _added = false;
        Run("--del-program", Environment.ProcessId.ToString());
    }

    private static bool Run(params string[] arguments)
    {
        try
        {
            if (_exe == null) return false;
            var psi = new ProcessStartInfo(_exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string a in arguments) psi.ArgumentList.Add(a);
            using Process? p = Process.Start(psi); // 끝나기를 기다리지 않는다
            return p != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 사용자/모든 사용자의 시작 메뉴 프로그램 폴더(하위 폴더 포함)에서 DeskInfo.lnk를 찾아, 그것이 가리키는 DeskInfo.exe 경로를 돌려준다.
    /// </summary>
    private static string? FindInStartMenu()
    {
        foreach (Environment.SpecialFolder folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            string root = Environment.GetFolderPath(folder);
            if (root.Length == 0 || !Directory.Exists(root)) continue;
            IEnumerable<string> links;
            try
            {
                links = Directory.EnumerateFiles(root, "DeskInfo.lnk", new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MatchCasing = MatchCasing.CaseInsensitive,
                }).ToList();
            }
            catch
            {
                continue;
            }
            foreach (string link in links)
            {
                string? target = ResolveShortcut(link);
                if (target != null && File.Exists(target) &&
                    Path.GetFileName(target).Equals("DeskInfo.exe", StringComparison.OrdinalIgnoreCase))
                    return target;
            }
        }
        return null;
    }

    /// <summary>바로 가기(.lnk)가 가리키는 파일 경로. 읽지 못하면 null.</summary>
    private static string? ResolveShortcut(string link)
    {
        Type? type = Type.GetTypeFromProgID("WScript.Shell");
        if (type == null) return null;
        object? shell = null, shortcut = null;
        try
        {
            shell = Activator.CreateInstance(type);
            if (shell == null) return null;
            shortcut = ((dynamic)shell).CreateShortcut(link);
            string? target = ((dynamic)shortcut!).TargetPath as string;
            return string.IsNullOrWhiteSpace(target) ? null : Environment.ExpandEnvironmentVariables(target);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (shortcut != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shortcut);
            if (shell != null) System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell);
        }
    }
}
