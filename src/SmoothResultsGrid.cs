using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class SmoothResultsGrid : DataGridView, IMessageFilter
    {
        private double remainingRows;
        private int updateDepth;
        private bool filterInstalled;
        private bool redrawSuspended;
        private bool keyboardRowFocus;
        private int paintedKeyboardRow = -1;
        internal event Action UserScrolledDown;
        internal event Action KeyboardRowNavigation;
        internal event KeyEventHandler RowDialogKey;
        internal int KeyboardRow { get { return keyboardRowFocus && ContainsFocus ? CurrentCellAddress.Y : -1; } }
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        internal SmoothResultsGrid()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (!filterInstalled) { Application.AddMessageFilter(this); filterInstalled = true; }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            RemoveFilter();
            redrawSuspended = false;
            base.OnHandleDestroyed(e);
        }

        public bool PreFilterMessage(ref Message message)
        {
            if (message.Msg != 0x20A || IsDisposed || Disposing || !Visible || !Enabled || !IsHandleCreated) return false;
            Form owner = FindForm();
            if (owner == null || owner.IsDisposed || !owner.ContainsFocus) return false;
            Point point = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(point)) return false;
            long value = message.WParam.ToInt64();
            if ((value & 0x0C) != 0) return false;
            int delta = (short)((value >> 16) & 0xffff);
            ScrollWheelDelta(delta);
            return true;
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            if ((ModifierKeys & (Keys.Control | Keys.Shift)) != Keys.None) { base.OnMouseWheel(e); return; }
            ScrollWheelDelta(e.Delta);
        }

        internal bool ScrollWheelDelta(int delta)
        {
            if (IsDisposed || Disposing || !IsHandleCreated || RowCount == 0 || delta == 0) return false;
            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines == 0) return false;
            int displayed;
            try { displayed = Math.Max(1, DisplayedRowCount(false)); }
            catch (InvalidOperationException) { return false; }
            int step = lines < 0 ? Math.Max(1, displayed - 1) : lines;
            remainingRows += -delta / 120d * step;
            int rows = (int)remainingRows;
            if (rows == 0) return false;
            remainingRows -= rows;
            int current;
            try { current = Math.Max(0, FirstDisplayedScrollingRowIndex); }
            catch (InvalidOperationException) { return false; }
            int maximum = Math.Max(0, RowCount - displayed);
            int target = Math.Max(0, Math.Min(maximum, current + rows));
            while (target > 0 && (!Rows[target].Visible || Rows[target].Frozen)) target--;
            if (target == current) { remainingRows = 0; if (delta < 0) NotifyUserDown(); return false; }
            try { FirstDisplayedScrollingRowIndex = target; if (delta < 0) NotifyUserDown(); return true; }
            catch (InvalidOperationException) { return false; }
            catch (ArgumentOutOfRangeException) { return false; }
        }

        private void NotifyUserDown() { Action handler = UserScrolledDown; if (handler != null) handler(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (IsRowNavigation(e.KeyCode)) RevealKeyboardRow();
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Down || e.KeyCode == Keys.PageDown || e.KeyCode == Keys.End) NotifyUserDown();
        }

        protected override bool ProcessDataGridViewKey(KeyEventArgs e)
        {
            if (IsRowNavigation(e.KeyCode)) RevealKeyboardRow();
            return base.ProcessDataGridViewKey(e);
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if (IsRowNavigation(keyData & Keys.KeyCode)) RevealKeyboardRow();
            if (RowDialogKey != null && (keyData == Keys.Enter || keyData == Keys.Space ||
                keyData == (Keys.Control | Keys.Enter) || keyData == Keys.Apps || keyData == (Keys.Shift | Keys.F10)))
            {
                var command = new KeyEventArgs(keyData);
                RowDialogKey(this, command);
                if (command.Handled) return true;
            }
            return base.ProcessDialogKey(keyData);
        }

        private static bool IsRowNavigation(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.Home ||
                key == Keys.End || key == Keys.PageUp || key == Keys.PageDown || key == Keys.Tab;
        }

        private void RevealKeyboardRow()
        {
            if (keyboardRowFocus || KeyboardRowNavigation == null) return;
            keyboardRowFocus = true;
            Action handler = KeyboardRowNavigation;
            if (handler != null) handler();
            RefreshKeyboardRow();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            keyboardRowFocus = false;
            RefreshKeyboardRow();
            base.OnMouseDown(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            keyboardRowFocus = false;
            RefreshKeyboardRow();
            base.OnLostFocus(e);
        }

        protected override void OnCurrentCellChanged(EventArgs e)
        {
            base.OnCurrentCellChanged(e);
            RefreshKeyboardRow();
        }

        private void RefreshKeyboardRow()
        {
            int row = KeyboardRow;
            if (row == paintedKeyboardRow) return;
            if (paintedKeyboardRow >= 0 && paintedKeyboardRow < RowCount) InvalidateRow(paintedKeyboardRow);
            paintedKeyboardRow = row;
            if (row >= 0 && row < RowCount) InvalidateRow(row);
        }
        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == 0x0115)
            { int command = (int)(message.WParam.ToInt64() & 0xffff); if (command == 1 || command == 3 || command == 5 || command == 7) NotifyUserDown(); }
        }

        internal void BeginRowsUpdate()
        {
            updateDepth++;
            if (updateDepth != 1 || !Visible || !IsHandleCreated || IsDisposed || Disposing) return;
            SendMessage(Handle, 0x0B, IntPtr.Zero, IntPtr.Zero);
            redrawSuspended = true;
            SuspendLayout();
        }

        internal void EndRowsUpdate()
        {
            if (updateDepth == 0) return;
            updateDepth--;
            if (updateDepth != 0) return;
            if (redrawSuspended && IsHandleCreated && !IsDisposed && !Disposing)
            {
                SendMessage(Handle, 0x0B, (IntPtr)1, IntPtr.Zero);
                ResumeLayout(false);
                Invalidate();
            }
            redrawSuspended = false;
        }

        private void RemoveFilter()
        {
            if (filterInstalled) { Application.RemoveMessageFilter(this); filterInstalled = false; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) RemoveFilter();
            base.Dispose(disposing);
        }
    }
}
