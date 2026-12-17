namespace MyPlayer;

/// <summary>
/// 이미지를 볼 때 메인 영역 오른쪽에 보이는 최근 이미지 목록(파일 이름순).
/// 항목 선택(하나): 그 이미지를 보여 줌, 더블 클릭/Enter: 열기, Delete: 목록에서 제거("파일 삭제"를 켜면 실제 파일도 삭제), 오른쪽 클릭: 메뉴.
/// 파일을 끌어다 놓으면 열지 않고 목록에만 추가.
/// </summary>
internal sealed class RecentImagesPanel : Panel
{
    private readonly ListView _list;
    private readonly Label _count;
    private readonly CheckBox _deleteFiles;
    private RecentImages? _images;
    private string? _currentPath;
    private bool _updating;        // 코드로 목록/선택을 바꾸는 중: 선택 변경을 사용자 동작으로 보지 않는다
    private bool _selectionPending; // 선택 변경 처리를 예약해 둠

    /// <summary>사용자가 항목 하나를 선택했을 때: 그 이미지를 보여 달라는 요청.</summary>
    public event Action<RecentImageEntry>? SelectionShowRequested;

    /// <summary>항목을 열라는 요청.</summary>
    public event Action<RecentImageEntry>? OpenRequested;

    /// <summary>항목 구성이 바뀌어 저장이 필요할 때.</summary>
    public event Action? ListChanged;

    /// <summary>파일/폴더를 목록 영역에 끌어다 놓았을 때.</summary>
    public event Action<string[]>? FilesDropped;

    /// <summary>
    /// 선택된 항목의 실제 파일까지 지우라는 요청(확인과 삭제는 받는 쪽에서).
    /// 두 번째 인자: 확인 창을 띄울지("파일 삭제"를 켜고 Del로 지울 때는 false).
    /// </summary>
    public event Action<List<RecentImageEntry>, bool>? DeleteFilesRequested;

    /// <summary>항목을 지운 뒤 새로 선택된 항목을 보여 달라는 요청. 목록이 비었으면 null.</summary>
    public event Action<RecentImageEntry?>? ShowAfterRemoveRequested;

    /// <summary>"파일 삭제" 체크 상태가 바뀌었을 때(설정 저장용).</summary>
    public event Action? DeleteFilesOptionChanged;

    /// <summary>"파일 삭제" 체크 상태: Del 키가 실제 파일도 지우는지.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool DeleteFilesOption
    {
        get => _deleteFiles.Checked;
        set => _deleteFiles.Checked = value;
    }

    public RecentImagesPanel()
    {
        _count = new Label { AutoSize = true, Margin = new Padding(8, 8, 6, 6), Tag = "subtle" };
        var header = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
        };
        header.Controls.Add(_count);
        // 켜면 Del 키가 목록에서 빼는 것에 더해 실제 파일도 지운다(휴지통으로, 확인 없이). 상태는 설정에 저장된다.
        _deleteFiles = new CheckBox { Text = "파일 삭제", AutoSize = true, Margin = new Padding(6, 6, 6, 4) };
        _deleteFiles.CheckedChanged += (_, _) => DeleteFilesOptionChanged?.Invoke();
        header.Controls.Add(_deleteFiles);

        _list = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.Details,
            FullRowSelect = true,
            HideSelection = false,
            BorderStyle = BorderStyle.None,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ShowItemToolTips = true,
        };
        _list.Columns.Add("이름", 100);
        _list.Columns.Add("크기", 80, HorizontalAlignment.Right);
        _list.Columns.Add("폴더", 100);
        _list.ItemActivate += (_, _) => OpenSelected();
        _list.SelectedIndexChanged += (_, _) => OnSelectionChanged();
        _list.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete) { RemoveSelected(); e.Handled = true; }
        };
        _list.Resize += (_, _) => LayoutColumns();
        _list.HandleCreated += (_, _) => { LayoutColumns(); FocusSelectedItem(); }; // 처음 보일 때(핸들 생성 후) 다시 맞춘다
        _list.VisibleChanged += (_, _) => { if (_list.Visible) FocusSelectedItem(); };

        var menu = new ContextMenuStrip();
        var openItem = new ToolStripMenuItem("열기", null, (_, _) => OpenSelected());
        var removeItem = new ToolStripMenuItem("목록에서 제거", null, (_, _) => RemoveEntries(SelectedEntries));
        var deleteFileItem = new ToolStripMenuItem("파일도 제거", null, (_, _) => RequestDeleteFiles());
        var copyPathItem = new ToolStripMenuItem("Copy as path", null, (_, _) => CopySelectedPaths());
        var openFolderItem = new ToolStripMenuItem("Open Containing Folder", null, (_, _) =>
        {
            if (SelectedEntry is { } entry) FolderOpener.OpenContainingFolder(this, entry.Path);
        });
        menu.Items.AddRange(new ToolStripItem[] { openItem, removeItem, deleteFileItem, new ToolStripSeparator(), copyPathItem, openFolderItem });
        menu.Opening += (_, _) =>
        {
            openItem.Enabled = removeItem.Enabled = deleteFileItem.Enabled = copyPathItem.Enabled = openFolderItem.Enabled = _list.SelectedItems.Count > 0;
            // Del 키가 지금 무엇을 하는지에 맞춰 단축키 표시를 바꾼다.
            removeItem.ShortcutKeyDisplayString = _deleteFiles.Checked ? "" : "Del";
            deleteFileItem.ShortcutKeyDisplayString = _deleteFiles.Checked ? "Del" : "Ctrl+Del";
        };
        _list.ContextMenuStrip = menu;

        Controls.Add(_list);
        Controls.Add(header);

        foreach (Control c in new Control[] { this, header, _count, _deleteFiles, _list })
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnterOrOver;
            c.DragOver += OnDragEnterOrOver;
            c.DragDrop += (_, e) =>
            {
                if (e.Data?.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) FilesDropped?.Invoke(paths);
            };
        }
    }

    private static void OnDragEnterOrOver(object? sender, DragEventArgs e)
    {
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
    }

    /// <summary>목록을 다시 채운다. 그 전에 파일이 없어진 항목을 자동으로 지운다.</summary>
    /// <param name="rebuild">true면 항목을 항상 새로 만든다(DPI가 바뀌어 항목 글꼴을 다시 만들어야 할 때).</param>
    public void Bind(RecentImages images, string? currentPath, bool rebuild = false)
    {
        _images = images;
        _currentPath = currentPath;
        if (images.RemoveMissing() > 0) ListChanged?.Invoke();

        _updating = true;
        try
        {
            if (rebuild || !UpdateItemsInPlace(images, currentPath)) Rebuild(images, currentPath);
        }
        finally
        {
            _updating = false;
        }
        // 화살표 키는 '포커스 항목' 기준으로 움직인다. 목록에 넣기 전에 준 Focused는 무시되므로
        // 다 넣은 뒤 선택된 항목을 포커스 항목으로 지정한다(안 하면 첫 ↑/↓가 맨 위 항목으로 이동).
        FocusSelectedItem();
        _count.Text = $"최근 이미지 {images.Items.Count}개";
        LayoutColumns();
    }

    /// <summary>
    /// 목록 구성이 그대로면 항목을 다시 만들지 않고 표시(굵게, 크기)와 선택만 고친다.
    /// 항목을 클릭해 이미지를 바꿀 때 목록을 새로 만들면 스크롤 위치와 마우스 동작(더블 클릭 등)이 끊긴다.
    /// 구성이 달라졌으면 false.
    /// </summary>
    private bool UpdateItemsInPlace(RecentImages images, string? currentPath)
    {
        if (_list.Items.Count != images.Items.Count) return false;
        for (int i = 0; i < images.Items.Count; i++)
            if (!ReferenceEquals(_list.Items[i].Tag, images.Items[i])) return false;

        _list.BeginUpdate();
        try
        {
            ListViewItem? currentItem = null;
            foreach (ListViewItem item in _list.Items)
            {
                var e = (RecentImageEntry)item.Tag!;
                bool current = string.Equals(e.Path, currentPath, StringComparison.OrdinalIgnoreCase);
                if (current) currentItem = item;
                if (current != item.Font.Bold) item.Font = current ? new Font(_list.Font, FontStyle.Bold) : _list.Font;
                string size = e.Width > 0 ? $"{e.Width}×{e.Height}" : "";
                if (item.SubItems[1].Text != size) item.SubItems[1].Text = size;
            }
            // 보고 있는 이미지가 선택에 들어 있지 않을 때만 선택을 그 항목으로 옮긴다(↑/↓ 키로 넘겼을 때 등).
            if (currentItem != null && !currentItem.Selected)
            {
                _list.SelectedItems.Clear();
                currentItem.Selected = true;
            }
        }
        finally
        {
            _list.EndUpdate();
        }
        return true;
    }

    private void Rebuild(RecentImages images, string? currentPath)
    {
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (RecentImageEntry e in images.Items)
            {
                bool current = string.Equals(e.Path, currentPath, StringComparison.OrdinalIgnoreCase);
                var item = new ListViewItem(e.FileName) { Tag = e, ToolTipText = e.Path };
                item.SubItems.Add(e.Width > 0 ? $"{e.Width}×{e.Height}" : "");
                item.SubItems.Add(Path.GetDirectoryName(e.Path) ?? "");
                if (current)
                {
                    item.Font = new Font(_list.Font, FontStyle.Bold);
                    item.Selected = true;
                    item.Focused = true;
                }
                _list.Items.Add(item);
            }
        }
        finally
        {
            _list.EndUpdate();
        }
    }

    /// <summary>
    /// 사용자가 선택을 바꿨을 때(클릭, Home/End/PageUp/PageDown 등). 클릭 한 번에 '해제'와 '선택'이 따로 오므로
    /// 메시지 처리가 끝난 뒤 한 번만 본다. 하나만 선택돼 있고 지금 보는 이미지가 아니면 보여 달라고 요청한다.
    /// </summary>
    private void OnSelectionChanged()
    {
        if (_updating || _selectionPending || !IsHandleCreated) return;
        _selectionPending = true;
        BeginInvoke(() =>
        {
            _selectionPending = false;
            if (_updating || IsDisposed || _list.SelectedItems.Count != 1) return;
            if (_list.SelectedItems[0].Tag is RecentImageEntry e &&
                !string.Equals(e.Path, _currentPath, StringComparison.OrdinalIgnoreCase))
                SelectionShowRequested?.Invoke(e);
        });
    }

    public void RefreshItems(bool rebuild = false)
    {
        if (_images != null) Bind(_images, _currentPath, rebuild);
    }

    private void OpenSelected()
    {
        if (_list.SelectedItems.Count > 0 && _list.SelectedItems[0].Tag is RecentImageEntry e)
            OpenRequested?.Invoke(e);
    }

    /// <summary>
    /// Del 키: 선택된 항목을 목록에서 지운다. "파일 삭제"가 켜져 있으면 실제 파일도 지운다(확인 없이 휴지통으로).
    /// 다음 항목이 선택된다.
    /// </summary>
    public void RemoveSelected()
    {
        if (_deleteFiles.Checked) RequestDeleteFiles(confirm: false);
        else RemoveEntries(SelectedEntries);
    }

    /// <summary>선택된 항목들의 전체 경로를 클립보드에 복사한다(탐색기의 "경로로 복사"처럼 따옴표로 감싸고 한 줄에 하나씩).</summary>
    private void CopySelectedPaths()
    {
        List<RecentImageEntry> entries = SelectedEntries;
        if (entries.Count == 0) return;
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, entries.Select(e => $"\"{e.Path}\"")));
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // 다른 프로그램이 클립보드를 잡고 있음: 조용히 넘어간다.
        }
    }

    /// <summary>선택된 항목들(여러 개 선택 가능).</summary>
    public List<RecentImageEntry> SelectedEntries =>
        _list.SelectedItems.Cast<ListViewItem>().Select(i => (RecentImageEntry)i.Tag!).ToList();

    /// <summary>지금 선택된(첫) 항목. 없으면 null.</summary>
    public RecentImageEntry? SelectedEntry => SelectedEntries.FirstOrDefault();

    /// <summary>"파일도 제거" 요청을 보낸다(Ctrl+Del, 메뉴, "파일 삭제"를 켠 상태의 Del).</summary>
    public void RequestDeleteFiles(bool confirm = true)
    {
        List<RecentImageEntry> entries = SelectedEntries;
        if (entries.Count > 0) DeleteFilesRequested?.Invoke(entries, confirm);
    }

    /// <summary>주어진 항목들을 목록에서 지우고, 지운 자리의 다음 항목을 선택해 보여 달라고 요청한다.</summary>
    public void RemoveEntries(IReadOnlyCollection<RecentImageEntry> entries)
    {
        if (_images == null || entries.Count == 0) return;
        int firstIndex = entries.Select(e => _images.Items.IndexOf(e)).Where(i => i >= 0).DefaultIfEmpty(0).Min();
        _images.Remove(entries);
        Bind(_images, _currentPath);
        _updating = true; // 아래 선택 변경은 ShowAfterRemoveRequested로 따로 알린다
        try
        {
            _list.SelectedItems.Clear(); // 지우지 못한 항목(파일 삭제 실패)에 선택이 남지 않게
            if (_list.Items.Count > 0)
            {
                ListViewItem next = _list.Items[Math.Min(firstIndex, _list.Items.Count - 1)];
                next.Selected = true;
                next.Focused = true;
            }
        }
        finally
        {
            _updating = false;
        }
        ListChanged?.Invoke();
        ShowAfterRemoveRequested?.Invoke(SelectedEntry);
    }

    /// <summary>열 너비: 크기는 고정, 나머지를 이름:폴더 = 5:5.</summary>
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
        if (_list.Columns.Count < 3 || !_list.IsHandleCreated) return;
        int sizeW = LogicalToDeviceUnits(84);
        int scroll = SystemInformation.GetVerticalScrollBarWidthForDpi(DeviceDpi);
        int rest = Math.Max(LogicalToDeviceUnits(80), _list.ClientSize.Width - sizeW - scroll);
        _list.Columns[0].Width = rest / 2;
        _list.Columns[1].Width = sizeW;
        _list.Columns[2].Width = rest - rest / 2;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        LayoutColumns();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        RefreshItems(rebuild: true);
    }
}
