using Kkeujeok.Native;

namespace Kkeujeok.UI;

/// <summary>마우스 위치에 뜨는 작은 달력. 날짜를 누르면 확정, 바깥을 누르거나 Esc 면 취소.</summary>
internal static class DueDatePicker
{
    public static DateTime? Show(IWin32Window owner, DateTime initial, Point screenPos)
    {
        DateTime? result = null;

        using var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.Manual,
            TopMost = true,
            KeyPreview = true,
            BackColor = Theme.Separator,
        };

        var calendar = new MonthCalendar
        {
            MaxSelectionCount = 1,
            ShowTodayCircle = true,
            SelectionStart = initial,
            Font = Theme.Small,
            Location = new Point(1, 1), // 바깥 1px 는 테두리 색(폼 배경)
        };
        // 비주얼 스타일을 끄면 달력 색을 직접 지정할 수 있다 (어두운 테마)
        calendar.HandleCreated += (_, _) => NativeMethods.DisableVisualStyles(calendar.Handle);
        calendar.BackColor = Theme.Input;
        calendar.ForeColor = Theme.Text;
        calendar.TitleBackColor = Theme.Background;
        calendar.TitleForeColor = Theme.Text;
        calendar.TrailingForeColor = Theme.TextDim;

        calendar.DateSelected += (_, e) => { result = e.Start.Date; form.Close(); };
        form.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) form.Close();
            else if (e.KeyCode == Keys.Enter) { result = calendar.SelectionStart.Date; form.Close(); } // 방향키로 고르고 Enter
        };
        // 우클릭 메뉴가 닫히는 순간의 포커스 이동으로 바로 닫히지 않도록, 한 번 활성화된 뒤부터만 "바깥 클릭 = 닫기"
        bool activated = false;
        form.Activated += (_, _) => activated = true;
        form.Deactivate += (_, _) => { if (activated) form.Close(); };
        form.Shown += (_, _) => { form.Activate(); calendar.Focus(); };
        form.Controls.Add(calendar);

        // 달력 크기에 맞춰 창 크기를 정하고 (AutoSize+Dock 은 창이 0 크기로 줄어듦), 화면 밖으로 나가지 않게 위치 보정
        form.Load += (_, _) =>
        {
            form.ClientSize = new Size(calendar.Width + 2, calendar.Height + 2);
            var area = Screen.FromPoint(screenPos).WorkingArea;
            int x = Math.Min(screenPos.X, area.Right - form.Width);
            int y = Math.Min(screenPos.Y, area.Bottom - form.Height);
            form.Location = new Point(Math.Max(area.Left, x), Math.Max(area.Top, y));
        };

        form.ShowDialog(owner);
        return result;
    }
}
