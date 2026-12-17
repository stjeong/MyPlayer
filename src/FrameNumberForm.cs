using System.Globalization;

namespace MyPlayer;

/// <summary>삭제 구간의 시작/끝을 프레임 번호로 입력받는 창.</summary>
internal sealed class FrameNumberForm : Form
{
    private readonly bool _dark;
    private readonly long _total;
    private readonly TextBox _input;
    private readonly Label _error;
    private readonly Button _useCurrent;
    private long _current;

    /// <summary>창을 닫지 않고 이 번호의 화면을 보여 달라는 요청("보기", "-", "+").</summary>
    public event Action<long>? PreviewRequested;

    /// <summary>입력한 프레임 번호(1부터). 확인으로 닫혔을 때만 유효하다.</summary>
    public long Frame { get; private set; }

    /// <param name="value">처음에 넣어 둘 번호</param>
    /// <param name="current">지금 화면에 보이는 프레임 번호</param>
    /// <param name="total">마지막 프레임 번호</param>
    public FrameNumberForm(string title, string prompt, long value, long current, long total, bool dark)
    {
        _dark = dark;
        _total = total;
        _current = current;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowIcon = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual; // OnLoad에서 정한다
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(14);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 5,
            Dock = DockStyle.Fill,
        };
        var promptLabel = new Label { AutoSize = true, Text = $"{prompt} (1 ~ {total})", Margin = new Padding(0, 0, 0, 8) };
        _input = new TextBox
        {
            Text = value.ToString(CultureInfo.InvariantCulture),
            Width = 110,
            BorderStyle = BorderStyle.FixedSingle,
            Anchor = AnchorStyles.Left | AnchorStyles.Right,
            Margin = new Padding(4, 0, 4, 4),
        };
        var minus = new Button { Text = "-", AutoSize = true, MinimumSize = new Size(36, 0), Margin = new Padding(0, 0, 0, 4) };
        minus.Click += (_, _) => Step(-1);
        var plus = new Button { Text = "+", AutoSize = true, MinimumSize = new Size(36, 0), Margin = new Padding(0, 0, 8, 4) };
        plus.Click += (_, _) => Step(+1);
        var view = new Button { Text = "보기", AutoSize = true, MinimumSize = new Size(60, 0), Margin = new Padding(0, 0, 8, 4) };
        view.Click += (_, _) => { if (TryReadFrame(out long n)) Preview(n); };
        _useCurrent = new Button { Text = $"지금 화면({current})", AutoSize = true, Margin = new Padding(0, 0, 0, 4) };
        _useCurrent.Click += (_, _) =>
        {
            _input.Text = _current.ToString(CultureInfo.InvariantCulture);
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
        layout.SetColumnSpan(promptLabel, 5);
        layout.Controls.Add(minus, 0, 1);
        layout.Controls.Add(_input, 1, 1);
        layout.Controls.Add(plus, 2, 1);
        layout.Controls.Add(view, 3, 1);
        layout.Controls.Add(_useCurrent, 4, 1);
        layout.Controls.Add(_error, 0, 2);
        layout.SetColumnSpan(_error, 5);
        layout.Controls.Add(row, 0, 3);
        layout.SetColumnSpan(row, 5);
        Controls.Add(layout);
        ResumeLayout(true);
        Theme.Apply(this, dark);
        _error.ForeColor = Color.FromArgb(220, 60, 60);
    }

    /// <summary>번호를 delta만큼 옮기고 그 화면을 보여 준다. 처음과 끝에서는 멈춘다.</summary>
    private void Step(int delta)
    {
        if (!TryReadFrame(out long n)) return;
        n = Math.Clamp(n + delta, 1, _total);
        _input.Text = n.ToString(CultureInfo.InvariantCulture);
        Preview(n);
    }

    private void Preview(long frame)
    {
        _current = frame;
        _useCurrent.Text = $"지금 화면({frame})";
        PreviewRequested?.Invoke(frame);
    }

    private void Accept()
    {
        if (!TryReadFrame(out long n)) return;
        Frame = n;
        DialogResult = DialogResult.OK;
    }

    /// <summary>입력한 번호를 읽는다. 잘못된 값이면 안내를 표시하고 false.</summary>
    private bool TryReadFrame(out long n)
    {
        string text = _input.Text.Trim().Replace(",", ""); // 화면의 프레임 정보처럼 쉼표가 들어간 번호도 받는다
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 1 || n > _total)
        {
            _error.Text = $"1부터 {_total}까지의 숫자를 입력해 주세요.";
            _input.Focus();
            _input.SelectAll();
            return false;
        }
        return true;
    }

    /// <summary>보기로 바뀌는 화면을 되도록 가리지 않게 주 창의 왼쪽 아래에 띄운다.</summary>
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Owner == null) return;
        int gap = LogicalToDeviceUnits(12);
        Rectangle area = Screen.FromControl(Owner).WorkingArea;
        Location = new Point(
            Math.Max(area.Left, Math.Min(Owner.Left + gap, area.Right - Width)),
            Math.Max(area.Top, Math.Min(Owner.Bottom - gap - Height, area.Bottom - Height)));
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
