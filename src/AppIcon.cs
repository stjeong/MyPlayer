namespace MyPlayer;

/// <summary>앱 아이콘(Resources\MyPlayer.ico, 16~256px 여러 크기 포함). 창 제목줄/작업 표시줄용.</summary>
internal static class AppIcon
{
    private static Icon? _icon;

    public static Icon? Main
    {
        get
        {
            if (_icon != null) return _icon;
            using Stream? s = typeof(AppIcon).Assembly.GetManifestResourceStream("MyPlayer.ico");
            return _icon = s != null ? new Icon(s) : null;
        }
    }
}
