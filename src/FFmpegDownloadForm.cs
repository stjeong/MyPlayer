namespace MyPlayer;

/// <summary>
/// 첫 실행 때 FFmpeg DLL이 없으면 GitHub 저장소에서 내려받는 동안 보여 주는 진행 창.
/// 끝나면 DialogResult.OK, 취소하면 Cancel, 실패하면 Abort(ErrorMessage에 이유)로 닫힌다.
/// </summary>
internal sealed class FFmpegDownloadForm : Form
{
    private const int BarWidth = 360; // 96 DPI 기준 진행 막대 너비

    private readonly Label _status;
    private readonly ProgressBar _bar;
    private readonly CancellationTokenSource _cancel = new();
    private readonly string _targetDir;
    private readonly bool _dark;
    private bool _finished;

    public string? ErrorMessage { get; private set; }

    public FFmpegDownloadForm(string targetDir, bool dark)
    {
        _targetDir = targetDir;
        _dark = dark;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "MyPlayer - FFmpeg 내려받기";
        if (AppIcon.Main is { } icon) Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            Dock = DockStyle.Fill,
        };
        var intro = new Label
        {
            AutoSize = true,
            Text = "FFmpeg 라이브러리가 없어 GitHub에서 내려받습니다(처음 한 번).\n저장 위치: " + targetDir,
            Margin = new Padding(0, 0, 0, 8),
        };
        _status = new Label { AutoSize = true, Text = "연결 중...", Margin = new Padding(0, 0, 0, 4) };
        _bar = new ProgressBar { Maximum = 1000, Width = BarWidth, Margin = new Padding(0, 0, 0, 10) };
        var cancel = new Button
        {
            Text = "취소",
            AutoSize = true,
            MinimumSize = new Size(80, 0),
            Anchor = AnchorStyles.Right,
        };
        cancel.Click += (_, _) => { _cancel.Cancel(); cancel.Enabled = false; _status.Text = "취소하는 중..."; };
        CancelButton = cancel;

        layout.Controls.Add(intro);
        layout.Controls.Add(_status);
        layout.Controls.Add(_bar);
        layout.Controls.Add(cancel);
        Controls.Add(layout);
        ResumeLayout(true);
        Theme.Apply(this, dark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this, _dark);
        _bar.Width = LogicalToDeviceUnits(BarWidth);
    }

    // PerMonitorV2: 글꼴은 WinForms가 바꾸고, 고정 너비인 진행 막대는 직접 맞춘다.
    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        _bar.Width = LogicalToDeviceUnits(BarWidth);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        long total = FFmpegDownloader.TotalBytes;
        var progress = new Progress<long>(done =>
        {
            _bar.Value = (int)Math.Clamp(done * 1000 / total, 0, 1000);
            _status.Text = $"{done / 1048576.0:0.0} MB / {total / 1048576.0:0.0} MB";
        });
        try
        {
            await FFmpegDownloader.DownloadAsync(_targetDir, progress, _cancel.Token);
            _finished = true;
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException) when (_cancel.IsCancellationRequested)
        {
            _finished = true;
            DialogResult = DialogResult.Cancel;
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            _finished = true;
            DialogResult = DialogResult.Abort;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 내려받는 중에 X 버튼(또는 Alt+F4)으로 닫으면 취소로 처리하고, 정리가 끝나면 닫힌다.
        if (!_finished)
        {
            if (!_cancel.IsCancellationRequested) { _cancel.Cancel(); _status.Text = "취소하는 중..."; }
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _cancel.Dispose();
        base.Dispose(disposing);
    }
}
