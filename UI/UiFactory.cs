namespace Kkeujeok.UI;

/// <summary>반복되는 컨트롤 생성/배치 코드.</summary>
internal static class UiFactory
{
    /// <summary>
    /// Dock 배치용. 바깥쪽(먼저 자리잡을) 컨트롤부터 순서대로 넘기고, Fill 은 마지막에 넘긴다.
    /// WinForms 는 Z-order 뒤쪽부터 도킹하므로 역순으로 Add 한다.
    /// </summary>
    public static void AddDocked(Control parent, params Control[] outermostFirst)
    {
        for (int i = outermostFirst.Length - 1; i >= 0; i--)
            parent.Controls.Add(outermostFirst[i]);
    }

    public static Button IconButton(string glyph, Color background, ToolTip tips, string tip, EventHandler onClick)
    {
        var button = new Button
        {
            Text = glyph,
            Font = Theme.Icon,
            Size = new Size(32, 30),
            Margin = Padding.Empty,
            FlatStyle = FlatStyle.Flat,
            BackColor = background,
            ForeColor = Theme.TextDim,
            Cursor = Cursors.Hand,
            TabStop = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.Hover;
        button.FlatAppearance.MouseDownBackColor = Theme.Selected;
        button.Click += onClick;
        tips.SetToolTip(button, tip);
        return button;
    }

    public static Button TextButton(string text, EventHandler onClick)
    {
        var button = new Button
        {
            Text = text,
            Font = Theme.Small,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Right,
            FlatStyle = FlatStyle.Flat,
            BackColor = Theme.Surface,
            ForeColor = Theme.Accent,
            Cursor = Cursors.Hand,
            TabStop = false,
        };
        button.FlatAppearance.BorderSize = 0;
        button.FlatAppearance.MouseOverBackColor = Theme.Hover;
        button.FlatAppearance.MouseDownBackColor = Theme.Selected;
        button.Click += onClick;
        return button;
    }

    /// <summary>한 줄 입력칸 (어두운 둥근 느낌의 박스 안에 TextBox).</summary>
    public static Panel InputRow(TextBox textBox, string placeholder)
    {
        textBox.BorderStyle = BorderStyle.None;
        textBox.BackColor = Theme.Input;
        textBox.ForeColor = Theme.Text;
        textBox.Font = Theme.Body;
        textBox.PlaceholderText = placeholder;
        textBox.Dock = DockStyle.Fill;

        var box = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Input,
            Padding = new Padding(10, 7, 8, 0),
            Cursor = Cursors.IBeam,
        };
        box.Controls.Add(textBox);
        box.Click += (_, _) => textBox.Focus();

        var row = new Panel
        {
            Dock = DockStyle.Top,
            Height = 48,
            BackColor = Theme.Surface,
            Padding = new Padding(10, 10, 10, 6),
        };
        row.Controls.Add(box);
        return row;
    }

    /// <summary>하단 상태줄: 왼쪽 상태 텍스트 + 오른쪽 버튼들.</summary>
    public static Panel Footer(out Label status, params Control[] rightButtons)
    {
        status = new Label
        {
            Dock = DockStyle.Fill,
            Font = Theme.Small,
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
        };

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            BackColor = Theme.Surface,
            Padding = new Padding(12, 4, 6, 4),
        };

        var controls = new List<Control>(rightButtons) { status };
        AddDocked(footer, controls.ToArray());
        return footer;
    }
}
