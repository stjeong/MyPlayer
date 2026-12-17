using System.ComponentModel;

namespace MyPlayer;

/// <summary>
/// 오디오 재생 시 메인 영역 오른쪽에 보이는 재생 목록.
/// 위쪽에 셔플/반복 선택, 아래에 체크 박스 목록(체크된 곡만 다음 곡 선정에 사용).
/// 동영상 파일도 넣을 수 있고 재생하면 소리만 나온다. 더블 클릭: 재생, Delete: 목록에서 제거, 오른쪽 클릭: 메뉴.
/// </summary>
internal sealed class PlaylistPanel : Panel
{
    private readonly ListView _list;
    private readonly CheckBox _shuffle;
    private readonly CheckBox _repeat;
    private readonly Label _count;
    private Playlist? _playlist;
    private string? _currentPath;
    private bool _updating;

    /// <summary>항목을 재생하라는 요청(더블 클릭, 메뉴).</summary>
    public event Action<PlaylistEntry>? PlayRequested;

    /// <summary>체크 상태나 항목 구성이 바뀌어 저장이 필요할 때.</summary>
    public event Action? PlaylistChanged;

    /// <summary>셔플/반복 선택이 바뀌었을 때.</summary>
    public event Action? ModeChanged;

    /// <summary>파일/폴더를 목록 영역에 끌어다 놓았을 때(재생하지 않고 목록에만 추가).</summary>
    public event Action<string[]>? FilesDropped;

    /// <summary>"파일도 제거": 선택된 항목의 실제 파일까지 지우라는 요청(확인과 삭제는 받는 쪽에서).</summary>
    public event Action<List<PlaylistEntry>>? DeleteFilesRequested;

    public PlaylistPanel()
    {
        _shuffle = new CheckBox { Text = "셔플", AutoSize = true, Margin = new Padding(6, 6, 6, 4) };
        _repeat = new CheckBox { Text = "반복", AutoSize = true, Margin = new Padding(6, 6, 6, 4) };
        _count = new Label { AutoSize = true, Margin = new Padding(12, 9, 6, 4), Tag = "subtle" };
        _shuffle.CheckedChanged += (_, _) => { if (!_updating) ModeChanged?.Invoke(); };
        _repeat.CheckedChanged += (_, _) => { if (!_updating) ModeChanged?.Invoke(); };

        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
        };
        header.Controls.AddRange(new Control[] { _shuffle, _repeat, _count });

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            HideSelection = false,
            BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
        };
        _list.Columns.Add("", 10);
        _list.Columns.Add("제목", 100);
        _list.Columns.Add("아티스트", 80);
        _list.Columns.Add("길이", 50, HorizontalAlignment.Right);
        _list.ItemChecked += OnItemChecked;
        _list.ItemActivate += (_, _) => PlaySelected();
        _list.KeyDown += OnListKeyDown;
        _list.Resize += (_, _) => LayoutColumns();
        _list.HandleCreated += (_, _) => { LayoutColumns(); FocusSelectedItem(); }; // 처음 보일 때(핸들 생성 후) 다시 맞춘다
        _list.VisibleChanged += (_, _) => { if (_list.Visible) FocusSelectedItem(); };

        var menu = new ContextMenuStrip();
        var playItem = new ToolStripMenuItem("재생", null, (_, _) => PlaySelected());
        var removeItem = new ToolStripMenuItem("목록에서 제거", null, (_, _) => RemoveSelected()) { ShortcutKeyDisplayString = "Del" };
        var deleteFileItem = new ToolStripMenuItem("파일도 제거", null, (_, _) => RequestDeleteFiles()) { ShortcutKeyDisplayString = "Ctrl+Del" };
        var openFolderItem = new ToolStripMenuItem("Open Containing Folder", null, (_, _) =>
        {
            if (SelectedEntry is { } entry) FolderOpener.OpenContainingFolder(this, entry.Path);
        });
        menu.Items.AddRange(new ToolStripItem[]
        {
            playItem, removeItem, deleteFileItem, new ToolStripSeparator(), openFolderItem, new ToolStripSeparator(),
            new ToolStripMenuItem("모두 선택", null, (_, _) => SetAllChecked(true)),
            new ToolStripMenuItem("모두 해제", null, (_, _) => SetAllChecked(false)),
        });
        menu.Opening += (_, _) => playItem.Enabled = removeItem.Enabled = deleteFileItem.Enabled = openFolderItem.Enabled = _list.SelectedItems.Count > 0;
        _list.ContextMenuStrip = menu;

        Controls.Add(_list);   // Fill은 먼저 추가(나중에 배치)
        Controls.Add(header);

        // 목록 영역 어디에 놓아도 받는다(각 자식 창이 따로 놓기 대상이므로 모두 등록).
        foreach (Control c in new Control[] { this, header, _shuffle, _repeat, _count, _list })
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnterOrOver;
            c.DragOver += OnDragEnterOrOver;
            c.DragDrop += OnDragDropFiles;
        }
    }

    private static void OnDragEnterOrOver(object? sender, DragEventArgs e)
    {
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDragDropFiles(object? sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
            FilesDropped?.Invoke(paths);
    }

    /// <summary>목록이 밖에서 바뀌었을 때 다시 그린다(현재 곡 표시는 유지).</summary>
    /// <summary>목록에서 선택(강조)된 곡. 없으면 null.</summary>
    public PlaylistEntry? SelectedEntry =>
        _list.SelectedItems.Count > 0 ? _list.SelectedItems[0].Tag as PlaylistEntry : null;

    public void RefreshItems()
    {
        if (_playlist != null) Bind(_playlist, _currentPath);
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Shuffle
    {
        get => _shuffle.Checked;
        set { _updating = true; _shuffle.Checked = value; _updating = false; }
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Repeat
    {
        get => _repeat.Checked;
        set { _updating = true; _repeat.Checked = value; _updating = false; }
    }

    /// <summary>목록을 다시 채우고 현재 곡을 표시한다.</summary>
    public void Bind(Playlist playlist, string? currentPath)
    {
        _playlist = playlist;
        _currentPath = currentPath;
        _updating = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            int n = 0;
            foreach (PlaylistEntry e in playlist.Items)
            {
                n++;
                bool current = string.Equals(e.Path, currentPath, StringComparison.OrdinalIgnoreCase);
                var item = new ListViewItem(current ? "▶" : n.ToString()) { Tag = e, Checked = e.Checked, ToolTipText = e.Path };
                item.SubItems.Add(e.DisplayTitle);
                item.SubItems.Add(e.Artist ?? "");
                item.SubItems.Add(e.Duration > 0 ? FormatDuration(e.Duration) : "");
                if (current)
                {
                    item.Font = new Font(_list.Font, FontStyle.Bold);
                    item.Selected = true;
                    item.Focused = true;
                }
                if (!File.Exists(e.Path)) item.ForeColor = SystemColors.GrayText; // 파일 없음
                _list.Items.Add(item);
            }
            _list.ShowItemToolTips = true;
        }
        finally
        {
            _list.EndUpdate();
            _updating = false;
        }
        // 화살표 키는 '포커스 항목' 기준으로 움직인다. 목록에 넣기 전에 준 Focused는 무시되므로
        // 다 넣은 뒤 선택된 항목을 포커스 항목으로 지정한다(안 하면 첫 ↑/↓가 맨 위 항목으로 이동).
        FocusSelectedItem();
        UpdateCount();
        LayoutColumns();
    }

    private static string FormatDuration(double seconds)
    {
        var t = TimeSpan.FromSeconds(seconds);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    private void UpdateCount()
    {
        if (_playlist == null) return;
        int checkedCount = _playlist.Items.Count(e => e.Checked);
        _count.Text = $"{checkedCount} / {_playlist.Items.Count}곡 선택";
    }

    private void OnItemChecked(object? sender, ItemCheckedEventArgs e)
    {
        if (_updating || e.Item.Tag is not PlaylistEntry entry) return;
        entry.Checked = e.Item.Checked;
        UpdateCount();
        PlaylistChanged?.Invoke();
    }

    private void OnListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Delete)
        {
            RemoveSelected();
            e.Handled = true;
        }
        else if (e.KeyCode == Keys.Enter)
        {
            PlaySelected();
            e.Handled = true;
        }
    }

    private void PlaySelected()
    {
        if (_list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is PlaylistEntry entry)
            PlayRequested?.Invoke(entry);
    }

    /// <summary>목록에서 선택된 항목을 지운다(파일은 지우지 않음). 다음 항목이 선택된다.</summary>
    public void RemoveSelected() => RemoveEntries(SelectedEntries);

    /// <summary>선택된 항목들(여러 개 선택 가능).</summary>
    public List<PlaylistEntry> SelectedEntries =>
        _list.SelectedItems.Cast<ListViewItem>().Select(i => (PlaylistEntry)i.Tag!).ToList();

    /// <summary>"파일도 제거" 요청을 보낸다(Ctrl+Del, 메뉴).</summary>
    public void RequestDeleteFiles()
    {
        List<PlaylistEntry> entries = SelectedEntries;
        if (entries.Count > 0) DeleteFilesRequested?.Invoke(entries);
    }

    /// <summary>주어진 항목들을 목록에서 지우고, 지운 자리의 다음 항목을 선택한다.</summary>
    public void RemoveEntries(IReadOnlyCollection<PlaylistEntry> entries)
    {
        if (_playlist == null || entries.Count == 0) return;
        int firstIndex = entries.Select(e => _playlist.Items.IndexOf(e)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        _playlist.Remove(entries);
        Bind(_playlist, _currentPath);
        if (_list.Items.Count > 0)
        {
            ListViewItem next = _list.Items[Math.Min(firstIndex, _list.Items.Count - 1)];
            next.Selected = true;
            next.Focused = true;
        }
        PlaylistChanged?.Invoke();
    }

    private void SetAllChecked(bool value)
    {
        if (_playlist == null) return;
        foreach (PlaylistEntry e in _playlist.Items) e.Checked = value;
        Bind(_playlist, _currentPath);
        PlaylistChanged?.Invoke();
    }

    /// <summary>열 너비를 현재 DPI와 목록 너비에 맞춘다(번호/길이는 고정, 나머지를 제목:아티스트 = 6:4).</summary>
    /// <summary>선택된 항목을 포커스 항목으로 지정(목록 창이 만들어진 뒤에만 적용됨).</summary>
    private void FocusSelectedItem()
    {
        if (!_list.IsHandleCreated) return;
        if (_list.SelectedItems.Cast<ListViewItem>().FirstOrDefault() is { } selectedItem)
        {
            _list.FocusedItem = selectedItem;
            selectedItem.EnsureVisible();
        }
    }

    private void LayoutColumns()
    {
        if (_list.Columns.Count < 4 || !_list.IsHandleCreated) return;
        int numberW = LogicalToDeviceUnits(52);
        int lengthW = LogicalToDeviceUnits(56);
        int scroll = SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);
        int rest = Math.Max(LogicalToDeviceUnits(80), _list.ClientSize.Width - numberW - lengthW - scroll);
        _list.Columns[0].Width = numberW;
        _list.Columns[1].Width = rest * 6 / 10;
        _list.Columns[2].Width = rest - rest * 6 / 10;
        _list.Columns[3].Width = lengthW;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LayoutColumns();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        if (_playlist != null) Bind(_playlist, _currentPath); // 굵은 글꼴을 새 DPI 글꼴로 다시 만든다
        LayoutColumns();
    }
}
