using Kkeujeok.Model;
using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>Jira 이슈의 '진행' 칸에 붙일 줄 입력. 줄마다 글머리표 하나.</summary>
internal sealed class JiraProgressDialog : Form
{
    private readonly TextBox _box;

    public JiraProgressDialog(EvalItem item)
    {
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"Jira {item.JiraKey} 진행 추가 - {item.FullName}";
        BackColor = Theme.Surface;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Padding = new Padding(16, 12, 16, 12);
        ClientSize = new Size(460, 250);

        _box = new TextBox
        {
            Text = DateTime.Today.ToString("MM'/'dd") + " ",
            Multiline = true, AcceptsReturn = true, WordWrap = true,
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            BackColor = Theme.Input, ForeColor = Theme.Text, Font = Theme.Body,
        };
        var frame = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Input, Padding = new Padding(8, 6, 4, 4) };
        frame.Controls.Add(_box);
        var hint = new Label
        {
            Text = "한 줄 = 글머리표 하나 · Ctrl+Enter 추가",
            Dock = DockStyle.Top, Height = 26, ForeColor = Theme.TextDim, Font = Theme.Small,
            TextAlign = ContentAlignment.TopLeft, AutoEllipsis = true,
        };

        var ok = Button("추가", DialogResult.OK, Theme.Accent);
        var cancel = Button("취소", DialogResult.Cancel, Theme.TextDim);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true,
            BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0),
        };
        buttons.Controls.AddRange(new Control[] { ok, cancel });
        CancelButton = cancel;
        _box.KeyDown += (_, e) =>
        {
            if (e.Control && e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ok.PerformClick(); }
        };
        ok.Click += (_, e) => { if (Lines.Count == 0) DialogResult = DialogResult.None; };

        UiFactory.AddDocked(this, buttons, hint, frame);
    }

    /// <summary>적은 줄 (날짜만 있는 줄은 뺌).</summary>
    public List<string> Lines =>
        _box.Text.Replace("\r\n", "\n").Split('\n').Select(l => l.Trim())
            .Where(l => l.Length > 0 && !System.Text.RegularExpressions.Regex.IsMatch(l, @"^\d{1,2}/\d{1,2}$")).ToList();

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _box.Focus();
        _box.SelectionStart = _box.TextLength;
    }

    private static Button Button(string text, DialogResult result, Color color)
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
