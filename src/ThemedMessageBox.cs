using System.Media;

namespace MyPlayer;

/// <summary>
/// 앱 테마(라이트/다크)를 따르는 메시지 창. Windows의 <see cref="MessageBox"/>는 다크 테마를 지원하지 않는다.
/// 지원하는 버튼은 확인, 예/아니요. Ctrl+C로 내용을 복사할 수 있다.
/// </summary>
internal sealed class ThemedMessageBox : Form
{
    private const int IconSize = 32;       // 96 DPI 기준
    private const int MaxTextWidth = 420;

    private readonly bool _dark;
    private readonly string _message;
    private readonly PictureBox _icon;
    private readonly Label _label;
    private readonly StockIconId _iconId;

    public static DialogResult Show(IWin32Window owner, bool dark, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        using var box = new ThemedMessageBox(dark, text, caption, buttons, icon);
        (icon switch
        {
            MessageBoxIcon.Warning => SystemSounds.Exclamation,
            MessageBoxIcon.Error => SystemSounds.Hand,
            MessageBoxIcon.Question => SystemSounds.Question,
            _ => SystemSounds.Asterisk,
        }).Play();
        return box.ShowDialog(owner);
    }

    private ThemedMessageBox(bool dark, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        _dark = dark;
        _message = text;
        _iconId = icon switch
        {
            MessageBoxIcon.Warning => StockIconId.Warning,
            MessageBoxIcon.Error => StockIconId.Error,
            MessageBoxIcon.Question => StockIconId.Help,
            _ => StockIconId.Info,
        };

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = caption;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowIcon = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 2,
            Dock = DockStyle.Fill,
        };
        _icon = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, 0, 14, 0) };
        _label = new Label { AutoSize = true, Text = text, UseMnemonic = false, Margin = new Padding(0, 4, 8, 18) };
        var row = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right,
            Margin = new Padding(0),
            WrapContents = false,
        };
        Button Add(string caption, DialogResult result)
        {
            var b = new Button { Text = caption, DialogResult = result, AutoSize = true, MinimumSize = new Size(88, 0), Margin = new Padding(8, 0, 0, 0) };
            row.Controls.Add(b);
            return b;
        }
        if (buttons == MessageBoxButtons.YesNo)
        {
            AcceptButton = Add("예(&Y)", DialogResult.Yes);
            CancelButton = Add("아니요(&N)", DialogResult.No);
        }
        else
        {
            Button ok = Add("확인", DialogResult.OK);
            AcceptButton = ok;
            CancelButton = ok;
        }

        layout.Controls.Add(_icon, 0, 0);
        layout.Controls.Add(_label, 1, 0);
        layout.Controls.Add(row, 0, 1);
        layout.SetColumnSpan(row, 2);
        Controls.Add(layout);
        ResumeLayout(true);
        Theme.Apply(this, dark);
    }

    /// <summary>글꼴과 무관한 크기(아이콘, 글의 최대 너비)를 지금 DPI에 맞춘다.</summary>
    private void ApplyDpiSizes()
    {
        int size = LogicalToDeviceUnits(IconSize);
        _icon.Size = new Size(size, size);
        Image? old = _icon.Image;
        using (Icon icon = SystemIcons.GetStockIcon(_iconId, size)) _icon.Image = icon.ToBitmap();
        old?.Dispose();
        _label.MaximumSize = new Size(LogicalToDeviceUnits(MaxTextWidth), 0);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this, _dark);
        ApplyDpiSizes();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyDpiSizes();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData != (Keys.Control | Keys.C)) return base.ProcessCmdKey(ref msg, keyData);
        try { Clipboard.SetText($"{Text}\r\n\r\n{_message.ReplaceLineEndings()}"); }
        catch (System.Runtime.InteropServices.ExternalException) { /* 다른 프로그램이 클립보드를 잡고 있음 */ }
        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _icon.Image?.Dispose();
        base.Dispose(disposing);
    }
}
