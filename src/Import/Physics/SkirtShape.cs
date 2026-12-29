using System.Numerics;

namespace OotModStudio.Import.Physics;

/// How a garment stands round the hips: for each direction where it starts, where it ends, and how far out it is at each
/// height between. A direction with no fabric is open: nothing of the cloth is tied across it. Layers over one another are
/// one shape here, half way between them; each corner keeps its own distance from it.
public sealed class SkirtShape
{
    const int Around = 48, Down = 24;
    readonly float[] _top = new float[Around], _hem = new float[Around]; readonly bool[] _open = new bool[Around]; readonly float[,] _out = new float[Around, Down];
    public Vector3 Middle { get; }

    /// The share of all directions that have fabric.
    public float Closed => 1 - _open.Count(o => o) / (float)Around;
    public float Length => Enumerable.Range(0, Around).Where(a => !_open[a]).Select(a => _top[a] - _hem[a]).DefaultIfEmpty(0).Average();

    /// <param name="fabric">points all over the garment, evenly spread (<see cref="Spread"/>)</param>
    public SkirtShape(IReadOnlyList<Vector3> fabric, Vector3 middle)
    {
        Middle = middle; var at = new List<Vector3>[Around]; for (int a = 0; a < Around; a++) at[a] = [];
        foreach (var p in fabric) at[(int)(Turn(p) / MathF.Tau * Around) % Around].Add(p);
        float tall = fabric.Max(p => p.Y) - fabric.Min(p => p.Y);
        for (int a = 0; a < Around; a++)
        {
            var near = at[a]; if (near.Count < 4) { _open[a] = true; continue; }
            var y = near.Select(p => p.Y).Order().ToList(); _hem[a] = y[(int)(0.02f * (y.Count - 1))]; _top[a] = y[(int)(0.98f * (y.Count - 1))];
            // a seam's edge or a bow, not a piece of the garment
            _open[a] = _top[a] - _hem[a] < 0.25f * tall;
        }
        if (_open.All(o => o)) return;
        // one direction alone among others is a thin spot of the mesh, not an opening
        for (int a = 0; a < Around; a++) if (_open[a] && !_open[(a + 1) % Around] && !_open[(a + Around - 1) % Around]) { _open[a] = false; _top[a] = (_top[(a + 1) % Around] + _top[(a + Around - 1) % Around]) / 2; _hem[a] = (_hem[(a + 1) % Around] + _hem[(a + Around - 1) % Around]) / 2; }
        Across(_top); Across(_hem);
        for (int a = 0; a < Around; a++)
        {
            var sum = new float[Down]; var n = new int[Down];
            foreach (var p in at[a]) { int d = Math.Clamp((int)(Share(a, p.Y) * Down), 0, Down - 1); sum[d] += Far(p); n[d]++; }
            var known = Enumerable.Range(0, Down).Where(d => n[d] > 0).ToList();
            for (int d = 0; d < Down; d++) _out[a, d] = _open[a] || known.Count == 0 ? float.NaN : known.OrderBy(k => Math.Abs(k - d)).Take(2).Where((k, i) => i == 0 || n[d] == 0).Average(k => sum[k] / n[k]);
        }
        for (int d = 0; d < Down; d++) { var row = Enumerable.Range(0, Around).Select(a => _out[a, d]).ToArray(); Across(row); for (int a = 0; a < Around; a++) _out[a, d] = row[a]; }
        Smooth(_top); Smooth(_hem);
        for (int d = 0; d < Down; d++) { var row = Enumerable.Range(0, Around).Select(a => _out[a, d]).ToArray(); Smooth(row); for (int a = 0; a < Around; a++) _out[a, d] = row[a]; }
    }

    float Share(int a, float y) => (_top[a] - y) / MathF.Max(_top[a] - _hem[a], 0.01f);
    float Far(Vector3 p) => new Vector2(p.X - Middle.X, p.Z - Middle.Z).Length();

    /// Fills the open directions from their edges, so that the cloth's points there have a place too.
    void Across(float[] v)
    {
        for (int a = 0; a < Around; a++)
        {
            if (!_open[a]) continue; int l = a, r = a; while (_open[(l + Around) % Around]) l--; while (_open[r % Around]) r++;
            v[a] = float.Lerp(v[(l + Around) % Around], v[r % Around], (a - l) / (float)(r - l));
        }
    }

    /// Pleats and teeth of the hem are too fine for the cloth's points.
    void Smooth(float[] v) { var was = (float[])v.Clone(); for (int a = 0; a < Around; a++) { int l = (a + Around - 1) % Around, r = (a + 1) % Around; v[a] = _open[a] ? was[a] : (2 * was[a] + (_open[l] ? was[a] : was[l]) + (_open[r] ? was[a] : was[r])) / 4; } }

    /// The direction of a point from the middle, 0 straight ahead, once round is 2 pi.
    public float Turn(Vector3 p) { float t = MathF.Atan2(p.X - Middle.X, p.Z - Middle.Z); return t < 0 ? t + MathF.Tau : t; }

    static float Between(float[] v, float turn) { float at = turn / MathF.Tau * Around - 0.5f; int i = (int)MathF.Floor(at); return float.Lerp(v[(i + Around) % Around], v[(i + 1 + Around) % Around], at - i); }

    /// How far down the garment a point is, 0 at its top there, 1 at its hem.
    public float Along(Vector3 p) { float t = Turn(p), top = Between(_top, t); return (top - p.Y) / MathF.Max(top - Between(_hem, t), 0.01f); }

    /// The place a share of the way down in a direction.
    public Vector3 Point(float turn, float share)
    {
        float y = float.Lerp(Between(_top, turn), Between(_hem, turn), share), at = Math.Clamp(share * Down - 0.5f, 0, Down - 1); int d = Math.Min((int)at, Down - 2);
        float Row(int r) { float x = turn / MathF.Tau * Around - 0.5f; int i = (int)MathF.Floor(x); return float.Lerp(_out[(i + Around) % Around, r], _out[(i + 1 + Around) % Around, r], x - i); }
        float far = float.Lerp(Row(d), Row(d + 1), at - d); return new(Middle.X + MathF.Sin(turn) * far, y, Middle.Z + MathF.Cos(turn) * far);
    }

    public bool Open(float turn) => _open[(int)(turn / MathF.Tau * Around) % Around];

    /// The nearest direction with fabric.
    public float Nearest(float turn)
    {
        if (!Open(turn)) return turn; const float Step = MathF.Tau / Around; int a = (int)(turn / Step);
        for (int k = 1; k < Around; k++)
        {
            bool l = !_open[(a - k + Around) % Around], r = !_open[(a + k) % Around]; if (!l && !r) continue;
            float left = (a - k + 1) * Step, right = (a + k) * Step; float to = !r || l && turn - left <= right - turn ? left - 0.02f : right + 0.02f; return (to + MathF.Tau) % MathF.Tau;
        }
        return turn;
    }

    /// Whether the way from one direction to the other, the short way round, goes over an opening.
    public bool Parted(float a, float b) { float d = Apart(a, b); for (int i = 1; i < 12; i++) if (Open((a + d * i / 12 + MathF.Tau) % MathF.Tau)) return true; return false; }

    /// From one direction to the other the short way round, -pi to pi.
    public static float Apart(float a, float b) { float d = (b - a) % MathF.Tau; return d > MathF.PI ? d - MathF.Tau : d < -MathF.PI ? d + MathF.Tau : d; }

    /// Points no further than <paramref name="step"/> apart all over the triangles a test picks: corners alone lie thick at a frill and thin on a plain piece.
    public static List<Vector3> Spread(IEnumerable<(MeshData Mesh, Func<int, bool> Mine)> parts, float step)
    {
        var res = new List<Vector3>();
        foreach (var (m, mine) in parts)
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int i = (int)m.Indices[t], j = (int)m.Indices[t + 1], k = (int)m.Indices[t + 2]; if (!mine(i) || !mine(j) || !mine(k)) continue;
                Vector3 a = m.Positions[i], b = m.Positions[j], c = m.Positions[k]; int n = Math.Clamp((int)MathF.Ceiling(MathF.Max(Vector3.Distance(a, b), MathF.Max(Vector3.Distance(b, c), Vector3.Distance(a, c))) / step), 1, 40);
                for (int u = 0; u <= n; u++) for (int v = 0; v <= n - u; v++) res.Add(a + (b - a) * u / n + (c - a) * v / n);
            }
        return res;
    }
}
