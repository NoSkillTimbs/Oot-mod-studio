namespace OotModStudio.Gui;

// OWNER: B
/// The live progress under the Terminal's log: one row per running job that reports to the terminal (its title, a
/// <see cref="MagicMeter"/>, the share and what it is working on). A finished row stays a moment in its end colour,
/// then goes; the log itself only gets the one line saying how the job ended. Rows are a line and a half tall (L + S)
/// and the columns follow the font, so they keep their shape at 150%.
public sealed class JobMeters : Panel
{
    internal sealed class Row : Panel
    {
        public readonly Label Title = new() { AutoSize = false, Dock = DockStyle.Left, Width = 150, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
        public readonly MagicMeter Meter = new() { Dock = DockStyle.Fill };
        public readonly Label Detail = new() { AutoSize = false, Dock = DockStyle.Right, Width = 300, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false };
        public long EndedAt;   // TickCount64 when the job ended (0: running)

        public Row()
        {
            Height = 24; Dock = DockStyle.Top; Padding = new Padding(0, 5, 0, 5);
            var meterHolder = new Panel { Dock = DockStyle.Fill, Padding = new Padding(4, 0, 10, 0) };
            meterHolder.Controls.Add(Meter);
            Controls.Add(meterHolder); Controls.Add(Detail); Controls.Add(Title);
        }
    }

    readonly Dictionary<Job, Row> _rows = [];
    const int LingerMs = 1600;

    public JobMeters()
    {
        Dock = DockStyle.Bottom;
        Height = 0;
        Padding = new Padding(0, 4, 0, 2);
        Visible = false;
    }

    /// Shows the jobs running now; rows of jobs that have ended stay until they have lingered.
    public void Show(IEnumerable<Job> running)
    {
        var now = running.ToList();
        foreach (var job in now)
        {
            if (!_rows.TryGetValue(job, out var row))
            {
                row = new Row();
                row.Title.Text = job.Title;
                row.Title.ForeColor = Theme.Text; row.Detail.ForeColor = Theme.Muted;
                _rows[job] = row;
                Controls.Add(row);
                row.BringToFront();   // newest at the bottom
            }
            var (frac, counts, text) = job.Progress;
            row.Meter.Value = frac;
            string amount = counts is { } c ? $"{c.Done:N0}/{c.Total:N0}" : frac is { } f ? f.ToString("P0") : "";
            string detail = string.Join("   ", new[] { amount, text }.Where(s => s.Length > 0));
            if (row.Detail.Text != detail) row.Detail.Text = detail;
        }
        long t = Environment.TickCount64;
        foreach (var (job, row) in _rows.ToList())
            if (row.EndedAt > 0 && t - row.EndedAt > LingerMs) { _rows.Remove(job); Controls.Remove(row); row.Dispose(); }
        Fit();
    }

    /// The job ended: its row shows how (a full green meter, red, or grey) for a moment.
    public void Ended(Job job, JobOutcome outcome, bool reachedEnd)
    {
        if (!_rows.TryGetValue(job, out var row)) return;
        row.EndedAt = Environment.TickCount64;
        row.Meter.State = outcome switch
        {
            JobOutcome.Done when reachedEnd => MagicMeter.MeterState.Done,
            JobOutcome.Failed => MagicMeter.MeterState.Failed,
            _ => MagicMeter.MeterState.Stopped,
        };
        if (outcome == JobOutcome.Done && reachedEnd) row.Meter.Value = 1;
        row.Detail.Text = outcome switch { JobOutcome.Done => reachedEnd ? "done" : "stopped reporting", JobOutcome.Cancelled => "cancelled", JobOutcome.Failed => "failed", _ => "" };
    }

    /// True while a row is still shown (running, or lingering after its end).
    public bool Busy => _rows.Count > 0;

    /// The rows shown (tests).
    internal IReadOnlyCollection<Row> Rows => _rows.Values;

    /// A row's height: a line and half a line.
    public int RowHeight => Shell2.Metrics.L(this) + Shell2.Metrics.S(this);

    void Fit()
    {
        int l = Shell2.Metrics.L(this), s = Shell2.Metrics.S(this);
        Padding = new Padding(0, s / 2, 0, s / 4);
        foreach (var r in _rows.Values)
        {
            if (r.Height != RowHeight) r.Height = RowHeight;
            r.Padding = new Padding(0, s / 2, 0, s / 2);
            if (r.Title.Width != 9 * l) r.Title.Width = 9 * l;
            int detail = Math.Clamp(Width / 3, 8 * l, 25 * l);
            if (r.Detail.Width != detail) r.Detail.Width = detail;
            r.Meter.Parent!.Padding = new Padding(s / 2, 0, s, 0);
        }
        int h = _rows.Count == 0 ? 0 : _rows.Values.Sum(r => r.Height) + Padding.Vertical;
        if (Height != h) Height = h;
        Visible = h > 0;
    }

    protected override void OnResize(EventArgs e) { base.OnResize(e); Fit(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Fit(); }
}
