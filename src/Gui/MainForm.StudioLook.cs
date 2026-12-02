using System.Runtime.InteropServices;

namespace OotModStudio.Gui;

// The Studio design's list layouts (canvas "OoT Mod Studio – Hyrule Ornaments"): lists that read better as two
// columns scaled to the panel's width (Files' model list and its details).
public sealed partial class MainForm
{
    const int LVM_SETCOLUMNWIDTH = 0x1000 + 30;
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

    /// Lays <paramref name="lv"/> out as two columns that each take half its width (Windows' list view, which flows
    /// items down one column and on into the next), following the list as it is resized. Names too long for a
    /// column are cut with "…" by Windows.
    static void TwoColumns(ListView lv)
    {
        lv.View = View.List;
        void Fit()
        {
            if (!lv.IsHandleCreated) return;
            int w = Math.Max(40, (lv.ClientSize.Width - 2) / 2);
            SendMessage(lv.Handle, LVM_SETCOLUMNWIDTH, IntPtr.Zero, (IntPtr)w);
        }
        lv.HandleCreated += (_, _) => Fit();
        lv.ClientSizeChanged += (_, _) => Fit();
        Fit();
    }

    /// A two-column read-out of a multi-line text box's lines (the Files details): the box keeps its text (everything
    /// that writes or reads it is unchanged) and this list shows it, line by line, in its place.
    static ListView TwoColumnLines(TextBox source)
    {
        var lv = new ListView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.None, MultiSelect = false, HideSelection = true, ShowItemToolTips = true };
        TwoColumns(lv);
        void Fill()
        {
            lv.BeginUpdate();
            try
            {
                lv.Items.Clear();
                foreach (var line in source.Lines.Select(l => l.TrimEnd()).Where(l => l.Length > 0))
                    lv.Items.Add(new ListViewItem(line.Trim()) { ToolTipText = line.Trim() });
            }
            finally { lv.EndUpdate(); }
        }
        source.TextChanged += (_, _) => Fill();
        Fill();
        return lv;
    }
}
