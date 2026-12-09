namespace Kkeujeok.UI;

/// <summary>
/// 입력칸 아래(자리 없으면 위)에 뜨는 자동완성 목록. 포커스를 뺏지 않아 계속 타이핑할 수 있다.
/// ↑↓ 로 고르고, 쓰는 쪽에서 Enter 때 <see cref="Selected"/> 를 가져간다. 클릭하면 <see cref="Picked"/>.
/// </summary>
internal sealed class SuggestBox : ListBox
{
    private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

    /// <summary>목록을 클릭해 고름.</summary>
    public event Action<string> Picked;

    /// <summary>우클릭: 이 후보를 기억에서 지우기.</summary>
    public event Action<string> ForgetRequested;

    public SuggestBox()
    {
        Visible = false;
        BorderStyle = BorderStyle.FixedSingle;
        BackColor = Theme.Input;
        ForeColor = Theme.Text;
        Font = Theme.Small;
        DrawMode = DrawMode.OwnerDrawFixed;
        IntegralHeight = false;
        TabStop = false;
        Theme.UseDarkScrollBars(this);
    }

    public bool IsOpen => Visible && Items.Count > 0;

    public string Selected => IsOpen && SelectedIndex >= 0 ? (string)Items[SelectedIndex] : null;

    /// <summary>후보를 보여 준다. 없으면 닫는다. anchor = 기준 입력칸.</summary>
    public void ShowFor(Control anchor, IReadOnlyList<string> items)
    {
        var form = anchor.FindForm();
        if (form == null || items.Count == 0) { Close(); return; }
        if (Parent != form) { Parent?.Controls.Remove(this); form.Controls.Add(this); }

        BeginUpdate();
        Items.Clear();
        foreach (var s in items) Items.Add(s);
        SelectedIndex = 0;
        EndUpdate();

        ItemHeight = LogicalToDeviceUnits(24);
        int width = Math.Clamp(anchor.Width, LogicalToDeviceUnits(160), LogicalToDeviceUnits(260));
        int height = ItemHeight * Math.Min(items.Count, 8) + 2;
        var below = form.PointToClient(anchor.PointToScreen(new Point(0, anchor.Height)));
        int top = below.Y + height <= form.ClientSize.Height ? below.Y : below.Y - anchor.Height - height;
        Bounds = new Rectangle(below.X, Math.Max(0, top), width, height);
        Visible = true;
        BringToFront();
    }

    public void Close()
    {
        if (Visible) Visible = false;
    }

    /// <summary>↑↓ 이동.</summary>
    public void MoveSelection(int delta)
    {
        if (!IsOpen) return;
        SelectedIndex = Math.Clamp(SelectedIndex + delta, 0, Items.Count - 1);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0) return;
        bool selected = (e.State & DrawItemState.Selected) != 0;
        using (var back = new SolidBrush(selected ? Theme.Selected : Theme.Input))
            e.Graphics.FillRectangle(back, e.Bounds);
        var r = Rectangle.Inflate(e.Bounds, -LogicalToDeviceUnits(6), 0);
        TextRenderer.DrawText(e.Graphics, (string)Items[e.Index], Font, r, Theme.Text,
                              TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE:
                m.Result = MA_NOACTIVATE; // 클릭해도 입력칸 포커스 유지
                return;
            case WM_LBUTTONDOWN:
            case WM_RBUTTONDOWN:
            {
                int x = (short)(m.LParam.ToInt64() & 0xFFFF), y = (short)((m.LParam.ToInt64() >> 16) & 0xFFFF);
                int index = IndexFromPoint(x, y);
                if (index >= 0)
                {
                    string text = (string)Items[index];
                    if (m.Msg == WM_LBUTTONDOWN) Picked?.Invoke(text);
                    else ForgetRequested?.Invoke(text);
                }
                return; // 기본 처리(포커스 이동) 생략
            }
        }
        base.WndProc(ref m);
    }
}
