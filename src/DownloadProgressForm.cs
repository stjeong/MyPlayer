namespace MyPlayer;

/// <summary>
/// 오래 걸리는 작업의 진행률을 보여 주는 창(FFmpeg 첫 내려받기, 최신 버전 업데이트, 동영상 구간 삭제 저장).
/// 끝나면 DialogResult.OK, 취소하면 Cancel, 실패하면 Abort(ErrorMessage에 이유)로 닫힌다.
/// </summary>
internal sealed class DownloadProgressForm : Form
{
    private const int BarWidth = 360; // 96 DPI 기준 진행 막대 너비

    private readonly Label _status;
    private readonly ProgressBar _bar;
    private readonly CancellationTokenSource _cancel = new();
    private readonly long _totalBytes;
    private readonly Func<IProgress<long>, CancellationToken, Task> _work;
    private readonly bool _dark;
    private readonly Func<long, string>? _statusText;
    private bool _finished;

    public string? ErrorMessage { get; private set; }

    /// <param name="title">창 제목</param>
    /// <param name="intro">진행 막대 위의 설명</param>
    /// <param name="totalBytes">전체 크기(모르면 0)</param>
    /// <param name="work">내려받기 작업. 지금까지 받은 바이트 수를 progress로 알린다.</param>
    /// <param name="statusText">진행 상태 문구(없으면 받은 크기를 MB로 표시)</param>
    public DownloadProgressForm(string title, string intro, long totalBytes,
        Func<IProgress<long>, CancellationToken, Task> work, bool dark, Func<long, string>? statusText = null)
    {
        _totalBytes = totalBytes;
        _work = work;
        _dark = dark;
        _statusText = statusText;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = title;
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
        var introLabel = new Label { AutoSize = true, Text = intro, Margin = new Padding(0, 0, 0, 8) };
        _status = new Label { AutoSize = true, Text = statusText?.Invoke(0) ?? "연결 중...", Margin = new Padding(0, 0, 0, 4) };
        _bar = new ProgressBar
        {
            Maximum = 1000,
            Width = BarWidth,
            Margin = new Padding(0, 0, 0, 10),
            Style = totalBytes > 0 ? ProgressBarStyle.Blocks : ProgressBarStyle.Marquee,
        };
        var cancel = new Button
        {
            Text = "취소",
            AutoSize = true,
            MinimumSize = new Size(80, 0),
            Anchor = AnchorStyles.Right,
        };
        cancel.Click += (_, _) => { _cancel.Cancel(); cancel.Enabled = false; _status.Text = "취소하는 중..."; };
        CancelButton = cancel;

        layout.Controls.Add(introLabel);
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
        var progress = new Progress<long>(done =>
        {
            if (_finished || _cancel.IsCancellationRequested) return; // "취소하는 중..." 유지
            if (_totalBytes > 0)
            {
                _bar.Value = (int)Math.Clamp(done * 1000 / _totalBytes, 0, 1000);
                _status.Text = _statusText?.Invoke(done) ?? $"{done / 1048576.0:0.0} MB / {_totalBytes / 1048576.0:0.0} MB";
            }
            else
            {
                _status.Text = $"{done / 1048576.0:0.0} MB";
            }
        });
        try
        {
            await _work(progress, _cancel.Token);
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
