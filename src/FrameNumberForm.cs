using System.Globalization;

namespace MyPlayer;

/// <summary>삭제 구간의 시작/끝을 프레임 번호로 입력받는 창.</summary>
internal sealed class FrameNumberForm : Form
{
    private readonly bool _dark;
    private readonly long _total;
    private readonly TextBox _input;
    private readonly Label _error;

    /// <summary>입력한 프레임 번호(1부터). 확인으로 닫혔을 때만 유효하다.</summary>
    public long Frame { get; private set; }

    /// <param name="value">처음에 넣어 둘 번호</param>
    /// <param name="current">지금 화면에 보이는 프레임 번호</param>
    /// <param name="total">마지막 프레임 번호</param>
    public FrameNumberForm(string title, string prompt, long value, long current, long total, bool dark)
    {
        _dark = dark;
        _total = total;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowIcon = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        var promptLabel = new Label { AutoSize = true, Text = $"{prompt} (1 ~ {total})", Margin = new Padding(0, 0, 0, 8) };
        _input = new TextBox
        {
            Text = value.ToString(CultureInfo.InvariantCulture),
            Width = 140,
            BorderStyle = BorderStyle.FixedSingle,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(0, 0, 8, 4),
        };
        var useCurrent = new Button { Text = $"지금 화면({current})", AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        useCurrent.Click += (_, _) =>
        {
            _input.Text = current.ToString(CultureInfo.InvariantCulture);
            _input.Focus();
            _input.SelectAll();
        };
        _error = new Label { AutoSize = true, Text = " ", Margin = new Padding(0, 0, 0, 10) };
        _input.TextChanged += (_, _) => _error.Text = " ";

        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            WrapContents = false,
        };
        var ok = new Button { Text = "확인", AutoSize = true, MinimumSize = new Size(80, 0), Margin = new Padding(8, 0, 0, 0) };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Text = "취소", DialogResult = DialogResult.Cancel, AutoSize = true, MinimumSize = new Size(80, 0), Margin = new Padding(8, 0, 0, 0) };
        row.Controls.Add(ok);
        row.Controls.Add(cancel);
        AcceptButton = ok;
        CancelButton = cancel;

        layout.Controls.Add(promptLabel, 0, 0);
        layout.SetColumnSpan(promptLabel, 2);
        layout.Controls.Add(_input, 0, 1);
        layout.Controls.Add(useCurrent, 1, 1);
        layout.Controls.Add(_error, 0, 2);
        layout.SetColumnSpan(_error, 2);
        layout.Controls.Add(row, 0, 3);
        layout.SetColumnSpan(row, 2);
        Controls.Add(layout);
        ResumeLayout(true);
        Theme.Apply(this, dark);
        _error.ForeColor = Color.FromArgb(220, 60, 60);
    }

    private void Accept()
    {
        string text = _input.Text.Trim().Replace(",", ""); // 화면의 프레임 정보처럼 쉼표가 들어간 번호도 받는다
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n < 1 || n > _total)
        {
            _error.Text = $"1부터 {_total}까지의 숫자를 입력해 주세요.";
            _input.Focus();
            _input.SelectAll();
            return;
        }
        Frame = n;
        DialogResult = DialogResult.OK;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _input.Focus();
        _input.SelectAll();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this, _dark);
    }
}
