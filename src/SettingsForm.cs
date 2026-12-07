namespace MyPlayer;

/// <summary>"보기 > 설정" 창.</summary>
internal sealed class SettingsForm : Form
{
    private readonly CheckBox _hwAccel;
    private readonly CheckBox _runAtStartup;
    private readonly bool _dark;

    public bool HardwareAcceleration => _hwAccel.Checked;

    /// <summary>"Run at startup" 체크 상태. 처음 값은 레지스트리(HKCU\...\Run)에서 읽는다.</summary>
    public bool RunAtStartup => _runAtStartup.Checked;

    public SettingsForm(AppSettings settings, bool dark)
    {
        _dark = dark;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "설정";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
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

        var group = new Label
        {
            Text = "재생",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 6),
        };

        _hwAccel = new CheckBox
        {
            Text = "하드웨어 가속 사용",
            AutoSize = true,
            Checked = settings.HardwareAcceleration,
            Margin = new Padding(12, 0, 0, 2),
        };

        var hint = new Label
        {
            Text = "GPU 하드웨어 디코더(D3D11VA, DXVA2, NVIDIA CUDA/CUVID, Intel QSV)를\n" +
                   "우선 사용합니다. 지원되지 않으면 소프트웨어 디코딩으로 재생합니다.\n" +
                   "재생 중인 동영상에는 현재 위치에서 다시 열어 바로 적용됩니다.",
            AutoSize = true,
            Tag = "subtle",
            Margin = new Padding(30, 0, 0, 16),
        };

        var generalGroup = new Label
        {
            Text = "일반",
            AutoSize = true,
            Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, 6),
        };

        _runAtStartup = new CheckBox
        {
            Text = "Run at startup",
            AutoSize = true,
            Checked = StartupRegistration.IsEnabled(),
            Margin = new Padding(12, 0, 0, 2),
        };

        var startupHint = new Label
        {
            Text = "윈도우에 로그인할 때 MyPlayer를 자동으로 실행합니다.",
            AutoSize = true,
            Tag = "subtle",
            Margin = new Padding(30, 0, 0, 16),
        };

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.RightToLeft,
            Dock = DockStyle.Fill,
            Margin = new Padding(0),
            WrapContents = false,
        };
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(80, 0) };
        var ok = new Button { Text = "확인", DialogResult = DialogResult.OK, AutoSize = true, MinimumSize = new Size(80, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        AcceptButton = ok;
        CancelButton = cancel;

        layout.Controls.Add(group);
        layout.Controls.Add(_hwAccel);
        layout.Controls.Add(hint);
        layout.Controls.Add(generalGroup);
        layout.Controls.Add(_runAtStartup);
        layout.Controls.Add(startupHint);
        layout.Controls.Add(buttons);
        Controls.Add(layout);

        ResumeLayout(true);
        Theme.Apply(this, dark);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this, _dark);
    }
}
