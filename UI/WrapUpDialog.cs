using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>일정을 끝낼 때 남기는 마무리 기록: 이슈면 원인 + 조치, 아니면 결과만.</summary>
internal sealed class WrapUpDialog : Form
{
    private readonly TextBox _cause;
    private readonly TextBox _fix;

    public WrapUpDialog(EvalItem item)
    {
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "마무리 기록 - " + item.FullName;
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(16, 12, 16, 12);

        _cause = Box(item.Cause);
        _fix = Box(item.Fix);
        var rows = new List<Control>();
        if (item.IsIssue) { AddRow("원인", _cause); AddRow("조치", _fix); }
        else AddRow("결과", _fix);
        rows.Add(new Label
        {
            Text = "Ctrl+F 찾기·월간보고에 쓰여요 (비워도 됨)",
            Dock = DockStyle.Top, Height = 34, ForeColor = Theme.TextDim, Font = Theme.Small, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft,
        });
        ClientSize = new Size(460, item.IsIssue ? 330 : 220);

        var ok = DialogButton("저장", DialogResult.OK, Theme.Accent);
        var skip = DialogButton("건너뛰기", DialogResult.Cancel, Theme.TextDim);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0),
        };
        buttons.Controls.AddRange(new Control[] { ok, skip });
        AcceptButton = ok;
        CancelButton = skip;

        rows.Insert(0, buttons);
        UiFactory.AddDocked(this, rows.ToArray());

        void AddRow(string label, TextBox box)
        {
            rows.Add(new Label { Text = label, Dock = DockStyle.Top, Height = 24, ForeColor = Theme.TextDim, Font = Theme.Small, TextAlign = ContentAlignment.BottomLeft });
            var frame = new Panel { Dock = DockStyle.Top, Height = 64, BackColor = Theme.Input, Padding = new Padding(8, 6, 4, 4) };
            frame.Controls.Add(box);
            rows.Add(frame);
        }
    }

    public string Cause => _cause.Text.Trim();
    public string Fix => _fix.Text.Trim();

    private static TextBox Box(string text) => new()
    {
        Text = text,
        Multiline = true,
        AcceptsReturn = false, // Enter = 저장, 줄바꿈은 Ctrl+Enter
        Dock = DockStyle.Fill,
        BorderStyle = BorderStyle.None,
        BackColor = Theme.Input,
        ForeColor = Theme.Text,
        Font = Theme.Body,
    };

    private static Button DialogButton(string text, DialogResult result, Color color)
    {
        var b = UiFactory.TextButton(text, null);
        b.Dock = DockStyle.None;
        b.DialogResult = result;
        b.ForeColor = color;
        b.Font = Theme.Body;
        b.Padding = new Padding(10, 2, 10, 2);
        return b;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.ApplyDarkTitleBar(Handle, Theme.Background);
    }
}
