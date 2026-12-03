using PointBlank.Sim;
using PointBlank.Sim.Org;

namespace PointBlank.Presentation;

/// <summary>
/// The hedges and building walls that a drawn figure must not be moved across (item 2.13). Doors and windows count as
/// wall: a figure is only ever nudged, never carried through an opening.
/// </summary>
public sealed class Barriers
{
    private readonly MapView _map;
    private readonly Dictionary<(int X, int Y), int> _building = [];

    public Barriers(MapView map)
    {
        _map = map;
        for (var i = 0; i < map.Buildings.Count; i++)
        {
            foreach (var t in map.Buildings[i].Tiles)
            {
                _building[(t.X, t.Y)] = i;
            }
        }
    }

    /// <summary>Whether a hedge or wall lies between two points, in metres.</summary>
    public bool Blocked(float x0, float y0, float x1, float y1)
    {
        var tile = _map.TileSize.F();
        var length = MathF.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0)));
        var steps = Math.Max(1, (int)MathF.Ceiling(length / (tile * 0.2f)));
        var prev = (X: (int)MathF.Floor(x0 / tile), Y: (int)MathF.Floor(y0 / tile));
        for (var i = 1; i <= steps; i++)
        {
            var t = i / (float)steps;
            var next = (X: (int)MathF.Floor((x0 + ((x1 - x0) * t)) / tile), Y: (int)MathF.Floor((y0 + ((y1 - y0) * t)) / tile));
            if (next != prev && Step(prev, next))
            {
                return true;
            }

            prev = next;
        }

        return false;
    }

    private bool Step((int X, int Y) a, (int X, int Y) b)
    {
        if (a.X == b.X || a.Y == b.Y)
        {
            return Edge(a, b);
        }

        // A diagonal step is blocked if either way round it is.
        return (Edge(a, (b.X, a.Y)) || Edge((b.X, a.Y), b)) || (Edge(a, (a.X, b.Y)) || Edge((a.X, b.Y), b));
    }

    private bool Edge((int X, int Y) a, (int X, int Y) b)
    {
        if (a == b)
        {
            return false;
        }

        if (_building.GetValueOrDefault(a, -1) != _building.GetValueOrDefault(b, -1))
        {
            return true;
        }

        return (a.X < b.X && Hedge(a, east: true)) || (b.X < a.X && Hedge(b, east: true))
            || (a.Y < b.Y && Hedge(a, east: false)) || (b.Y < a.Y && Hedge(b, east: false));
    }

    private bool Hedge((int X, int Y) t, bool east) =>
        t.X >= 0 && t.Y >= 0 && t.X < _map.Width && t.Y < _map.Height
        && (east ? _map.Tile(t.X, t.Y).HedgeEast : _map.Tile(t.X, t.Y).HedgeSouth);
}

/// <summary>
/// Keeps the drawn offset of each man (item 2.13), view side only. The target is the crowd-easing of
/// <see cref="Places.Of"/>; the offset that is drawn creeps toward it by at most <see cref="MaxStepPixels"/> a tick, so
/// a man standing still never jumps however the crowd round him shifts. A man seen for the first time, or any man after
/// a large change of zoom, starts at his target. A figure is never drawn across a hedge or wall from his true place.
/// </summary>
public sealed class PlaceSmoother(MapView map)
{
    public const float MaxStepPixels = 1;

    private readonly Barriers _barriers = new(map);
    private readonly Dictionary<int, (float X, float Y)> _offset = [];

    /// <summary>The camera's zoom when the offsets were last updated (0 before the first update).</summary>
    public float Scale { get; private set; }

    /// <summary>Moves every man's offset one tick toward the target for the squads as they now are.</summary>
    public void Update(IReadOnlyList<SquadView> squads, Camera camera)
    {
        var snap = Scale <= 0 || MathF.Abs((camera.Scale / Scale) - 1) > 0.03f;
        Scale = camera.Scale;
        var target = Places.Of(squads, camera);
        var men = squads.SelectMany(q => q.Soldiers).Where(s => target.ContainsKey(s.Id)).ToDictionary(s => s.Id);
        foreach (var gone in _offset.Keys.Where(id => !men.ContainsKey(id)).ToArray())
        {
            _offset.Remove(gone);
        }

        foreach (var (id, s) in men)
        {
            var home = camera.ToScreen(s.X.F(), s.Y.F());
            var (tx, ty) = (target[id].X - home.X, target[id].Y - home.Y);
            if (snap || !_offset.TryGetValue(id, out var now))
            {
                _offset[id] = (tx, ty);
                continue;
            }

            var (dx, dy) = (tx - now.X, ty - now.Y);
            var far = MathF.Sqrt((dx * dx) + (dy * dy));
            if (far <= 0.0001f)
            {
                continue;
            }

            var move = MathF.Min(far, MathF.Min(MaxStepPixels, (0.25f * far) + 0.1f));
            _offset[id] = (now.X + (dx * move / far), now.Y + (dy * move / far));
        }
    }

    /// <summary>Where each man with an offset is drawn now: his true place plus the offset, held short of any hedge or wall.</summary>
    public Dictionary<int, Pt> Positions(IReadOnlyList<SquadView> squads, Camera camera)
    {
        var result = new Dictionary<int, Pt>();
        foreach (var s in squads.SelectMany(q => q.Soldiers))
        {
            if (!_offset.TryGetValue(s.Id, out var off))
            {
                continue;
            }

            var home = camera.ToScreen(s.X.F(), s.Y.F());
            var (hx, hy) = (s.X.F(), s.Y.F());
            var (ox, oy) = (off.X / camera.Scale, off.Y / camera.Scale);
            var fraction = 1f;
            if (_barriers.Blocked(hx, hy, hx + ox, hy + oy))
            {
                var (lo, hi) = (0f, 1f);
                for (var i = 0; i < 8; i++)
                {
                    var mid = (lo + hi) / 2;
                    if (_barriers.Blocked(hx, hy, hx + (ox * mid), hy + (oy * mid)))
                    {
                        hi = mid;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                fraction = lo;
            }

            result[s.Id] = new Pt(home.X + (off.X * fraction), home.Y + (off.Y * fraction));
        }

        return result;
    }
}
