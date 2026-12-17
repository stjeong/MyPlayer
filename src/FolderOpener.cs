using System.Diagnostics;

namespace MyPlayer;

/// <summary>
/// "Open Containing Folder": 파일이 있는 폴더를 연다. PATH에 texp가 있으면 그것으로, 없으면 윈도우 탐색기로 연다.
/// </summary>
internal static class FolderOpener
{
    public static void OpenContainingFolder(IWin32Window owner, string filePath)
    {
        try
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(filePath));
            if (folder == null || !Directory.Exists(folder))
            {
                MessageBox.Show(owner, $"폴더가 없습니다.\n\n{folder ?? filePath}", "MyPlayer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (!TryOpenWithTexp(folder)) OpenWithExplorer(folder, filePath);
        }
        catch (Exception ex)
        {
            MessageBox.Show(owner, "폴더를 열지 못했습니다.\n\n" + ex.Message, "MyPlayer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static bool TryOpenWithTexp(string folder)
    {
        string? texp = FindOnPath("texp");
        if (texp == null) return false;

        // "D:\" 처럼 '\'로 끝나면 뒤의 따옴표가 이스케이프되므로 "D:\."로 넘긴다.
        string argument = folder.EndsWith('\\') ? folder + "." : folder;
        var psi = new ProcessStartInfo { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetExtension(texp).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            psi.FileName = texp;
            psi.ArgumentList.Add(argument);
        }
        else
        {
            // 배치 파일은 cmd가 명령줄을 해석한다. 따옴표 안에서도 %이름%은 바뀌므로 그런 경로는 탐색기에 맡긴다.
            if (argument.Contains('%') || texp.Contains('%')) return false;
            psi.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            psi.Arguments = $"/d /s /c \"\"{texp}\" \"{argument}\"\""; // 항상 따옴표로 감싸 '&' 등이 든 폴더도 안전하게
        }
        try
        {
            using Process? p = Process.Start(psi);
            return p != null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // 실행할 수 없으면 탐색기로
        }
    }

    /// <summary>탐색기로 폴더를 열고 파일을 선택해 둔다(파일이 없어졌으면 폴더만 연다).</summary>
    private static void OpenWithExplorer(string folder, string filePath)
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        string arguments = File.Exists(filePath) ? $"/select,\"{Path.GetFullPath(filePath)}\"" : $"\"{folder}\"";
        using Process? p = Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
    }

    private static string? FindOnPath(string name)
    {
        foreach (string dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string folder = dir.Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            foreach (string ext in new[] { ".exe", ".cmd", ".bat" })
            {
                string candidate = Path.Combine(folder, name + ext);
                if (File.Exists(candidate)) return candidate;
            }
        }
        return null;
    }
}
