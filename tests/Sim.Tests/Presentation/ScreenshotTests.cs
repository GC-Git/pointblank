using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.CompilerServices;
using PointBlank.Presentation;
using PointBlank.Sim;
using PointBlank.Sim.Map;
using PointBlank.Sim.Org;
using PointBlank.Sim.Sight;

namespace PointBlank.Sim.Tests.Presentation;

/// <summary>Runs only with <c>PB_SCREENSHOT=1</c>: it opens Godot with a real renderer (a small window appears briefly).</summary>
public sealed class ScreenshotFactAttribute : FactAttribute
{
    public ScreenshotFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("PB_SCREENSHOT") != "1")
        {
            Skip = "Screenshot test: set PB_SCREENSHOT=1 (needs Godot and a real renderer).";
        }
    }
}

/// <summary><see cref="ScreenshotFactAttribute"/>, for a theory.</summary>
public sealed class ScreenshotTheoryAttribute : TheoryAttribute
{
    public ScreenshotTheoryAttribute() => Skip = new ScreenshotFactAttribute().Skip;
}

/// <summary>
/// Item 2.5 screenshot-mode tests. The game saves frames; the same battle is run here (it is deterministic), where the
/// truth is visible, and the frames' pixels are checked against it. The frames stay in <c>TestResults/screens</c>.
/// </summary>
[Collection("dotnet-build")]
[Trait("Category", "Screenshot")]
public class ScreenshotTests
{
    private static string Root([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", ".."));

    private static float F(Fixed v) => v.Raw / 4294967296f;

    private static readonly Lazy<bool> Built = new(() =>
    {
        // Godot runs the project's Debug assemblies whatever configuration the tests use, so build exactly those first:
        // a frame from a stale game proves nothing.
        Start("dotnet", ["build", Path.Combine("game", "PointBlank.csproj"), "-c", "Debug", "--disable-build-servers", "-nologo"], null);
        return true;
    });

    /// <summary>A marker for <see cref="Capture"/>: keep the game's own opening view.</summary>
    private const string Opening = "(opening view)";

    private static void Capture(params string[] options)
    {
        Assert.True(Built.Value);
        var godot = Environment.GetEnvironmentVariable("PB_GODOT")
            ?? @"C:\Godot_v4.7-stable_mono_win64\Godot_v4.7-stable_mono_win64_console.exe";
        string[] launch = ["--path", "game", "--audio-driver", "Dummy", "--windowed", "--resolution", "320x180", "--", "--screenshot"];

        // The twins here look at the whole map, unless a test asks for the game's own opening view.
        string[] view = options.Contains(Opening) ? [] : ["--whole-map"];
        Start(godot, [.. launch, .. options.Where(o => o != Opening), .. view], "ERROR");
    }

    private static void Start(string program, IEnumerable<string> arguments, string? forbidden)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Root() };
        foreach (var a in arguments)
        {
            start.ArgumentList.Add(a);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(180_000))
        {
            process.Kill(entireProcessTree: true);
            Assert.Fail($"{program} did not finish within three minutes.");
        }

        var output = stdout.Result + stderr.Result;
        Assert.True(
            process.ExitCode == 0 && (forbidden == null || !output.Contains(forbidden, StringComparison.Ordinal)),
            $"{program}: exit {process.ExitCode}\n{output}");
    }

    private static GameController Twin(string scenario, bool script, params int[] select)
    {
        var c = new GameController(PlayerBattle.Create(scenario, 1, script));
        c.Select(select);
        return c;
    }

    private static void StepTo(GameController c, int tick)
    {
        while (c.Battle.View.Tick < tick)
        {
            c.Step();
        }
    }

    private static IReadOnlyList<Soldier> Men(GameController c, string side) =>
        c.Battle.World.GetSystem<OrgSystem>().Squads.Where(q => q.Side == side).SelectMany(q => q.Soldiers).ToArray();

    private static Pt ScreenOf(GameController c, Soldier s) => c.Camera.ToScreen(F(s.X), F(s.Y));

    private static float Gap(Pt a, Pt b) => MathF.Max(MathF.Abs(a.X - b.X), MathF.Abs(a.Y - b.Y));

    /// <summary>Where a squad's label and bars start: above its topmost man, centred on its able men.</summary>
    private static Pt LabelOf(GameController c, SquadView q)
    {
        var able = q.Soldiers.Where(s => s.Health is HealthState.Ok or HealthState.Wounded).ToArray();
        var centre = able.Average(s => c.Camera.ToScreen(F(s.X), F(s.Y)).X);
        return new Pt(centre - 30, q.Soldiers.Min(s => c.Camera.ToScreen(F(s.X), F(s.Y)).Y) - 30);
    }

    /// <summary>A bar's pixels: its colour over the given fraction of the area, the dark background over the rest.</summary>
    private static void BarShows(Png frame, Area bar, Rgb colour, float fraction, string what)
    {
        var all = bar.W * bar.H;
        var filled = frame.Count(bar, p => p == colour);
        var dark = frame.Count(bar, p => p == Palette.BarBack);
        Assert.True(
            Math.Abs(filled - (fraction * all)) <= all / 5 && Math.Abs(dark - ((1 - fraction) * all)) <= all / 5,
            $"{what} at {fraction:0.00}: {filled} filled and {dark} dark of {all}");
    }

    /// <summary>
    /// Of the points around a man's ring that no man's shape covers (rings are drawn under the men), how many have about
    /// the selection colour within a pixel.
    /// </summary>
    private static (int Ringed, int Open) OnRing(Png frame, Pt centre, float radius, (Pt At, Posture Posture)[] men, GameController c)
    {
        bool Covers((Pt At, Posture Posture) man, Pt p)
        {
            // The ground a figure of this posture can take, whichever way it faces (its weapon line apart, which is thin
            // and under which the ring would fail the count, not pass it).
            var reach = (man.Posture == Posture.Prone ? 1.2f : 0.9f) * Math.Clamp(0.8f * c.Camera.Scale, 4, 14);
            return MathF.Abs(man.At.X - p.X) <= reach + 1 && MathF.Abs(man.At.Y - p.Y) <= reach + 1;
        }

        var open = Enumerable.Range(0, 64)
            .Select(i => MathF.SinCos(i * MathF.Tau / 64))
            .Select(a => new Pt(centre.X + (radius * a.Cos), centre.Y + (radius * a.Sin)))
            .Where(p => !men.Any(m => Covers(m, p)))
            .ToArray();
        return (open.Count(p => frame.Near(p, 1, q => q.R > 200 && q.G > 180 && q.B < 110)), open.Length);
    }

    /// <summary>The panel shows the squad's two bars, and a line per man in its suppression and rounds columns.</summary>
    private static void PanelShowsTheSquad(Png frame, GameController c, int squad)
    {
        var view = c.Battle.View.Squads.Single(q => q.Id == squad);

        // The morale and suppression bars (200 by 5, in a dark frame one pixel wider all round).
        var (morale, suppression) = (F(view.MoraleLevel) / 100, F(view.SuppressionLevel) / 100);
        var dark = frame.Count(c.Layout.Panel, p => p == Palette.BarBack);
        var expected = (2 * 202 * 7) - (1000 * (morale + suppression));
        Assert.True(Math.Abs(dark - expected) <= 150, $"panel bars: {dark} dark pixels, expected {expected:0}");
        var filled = frame.Count(c.Layout.Panel, p => p == Palette.SuppressionBar);
        Assert.True(Math.Abs(filled - (1000 * suppression)) <= 100, $"panel suppression bar: {filled} at {suppression:0.00}");

        var men = view.Soldiers.Count;
        foreach (var (name, offset) in new[] { ("suppression", 245), ("rounds", 278) })
        {
            var column = new Area(c.Layout.Panel.X + 10 + offset, c.Layout.Panel.Y, 22, c.Layout.Panel.H);
            var rows = frame.Find(column, p => p.R > 190 && p.G > 190 && p.B > 180).Select(p => (int)p.Y).Distinct().Order().ToArray();
            var lines = rows.Where((y, i) => i == 0 || y > rows[i - 1] + 2).Count();
            Assert.True(lines == men, $"panel {name} column: {lines} lines for {men} men");
        }
    }

    [ScreenshotFact]
    public void Fix_assault_frames_show_own_units_orders_and_only_spotted_enemies()
    {
        var out_ = Path.Combine(Root(), "TestResults", "screens");
        Capture("--scenario", "fix-assault", "--seed", "1", "--ticks", "0,15,200,600", "--scripted", "--select", "2", "--out", out_);
        var c = Twin("fix-assault", true, 2);
        Png Frame(int tick) => Png.Load(Path.Combine(out_, $"fix-assault-seed1-tick{tick}.png"));
        var ground = Palette.Terrain(TerrainType.Open, 0);

        var first = Frame(0);
        Assert.Equal((1280, 720), (first.Width, first.Height));
        Assert.True(first.Is(c.Camera.ToScreen(390, 110), ground), "open ground");
        var whole = Places.Of(c.Battle.View.Squads, c.Camera);
        Assert.All(Men(c, "us"), s => Assert.True(first.Near(whole[s.Id], 3, p => p == Palette.Own), "own man drawn"));
        Assert.All(Men(c, "de"), s => Assert.True(first.Is(ScreenOf(c, s), ground), "unspotted enemy not drawn"));
        Assert.Equal(0, first.Count(new Area(0, 0, 1280, 720), Palette.IsEnemy));
        Assert.True(first.Count(c.Layout.Map, p => p == Palette.MoraleBar) >= 100, "morale bars on the units");
        Assert.True(first.Count(c.Layout.Panel, p => p == Palette.Panel) > 50_000, "panel");
        Assert.True(first.Count(c.Layout.Panel, p => p == Palette.Text) > 200, "panel text");

        PanelShowsTheSquad(first, c, 2);

        // 1.5 s in, the scripted orders are still travelling down the chain of command.
        StepTo(c, 15);
        Assert.Contains(c.Battle.View.Squads, q => c.Battle.View.StatusOf(q.Id)!.Status == global::PointBlank.Sim.Orders.OrderStatus.Pending);
        Assert.True(Frame(15).Count(c.Layout.Map, p => p == Palette.DelayBar) > 60, "order delay shown on the unit");
        Assert.True(Frame(15).Count(c.Layout.Panel, p => p == Palette.DelayBar) > 30, "order delay shown in the panel");
        var waiting = c.Battle.View.Squads
            .Where(q => c.Battle.View.StatusOf(q.Id)!.Status == global::PointBlank.Sim.Orders.OrderStatus.Pending).ToArray();
        Assert.All(waiting, q =>
        {
            // The delay progress bar, right of the morale bar: filled as far as the delay has run, dark beyond.
            var order = c.Battle.View.StatusOf(q.Id)!;
            var done = 1 - (order.TicksRemaining / (float)order.TotalDelayTicks);
            var at = LabelOf(c, q);
            BarShows(Frame(15), new Area(at.X + 64, at.Y + 4, 30, 9), Palette.DelayBar, done, $"delay bar of squad {q.Id}");
        });

        // 20 s in, spotted enemies are up: every one not seen to fall has its marker.
        StepTo(c, 200);
        var standing = c.Battle.View.KnownEnemies.Where(k => !c.Effects.Fallen.ContainsKey(k.EnemyId)).ToArray();
        Assert.NotEmpty(standing);
        Assert.All(standing, k => Assert.True(
            Frame(200).Near(c.Camera.ToScreen(F(k.X), F(k.Y)), 8, Palette.IsEnemy), $"contact marker at {k.X},{k.Y}"));

        StepTo(c, 600);
        var late = Frame(600);
        PanelShowsTheSquad(late, c, 2);

        // Suppression bars on every squad, as long as its suppression; the battle must have suppressed someone.
        Assert.Contains(c.Battle.View.Squads, q => F(q.SuppressionLevel) > 10);
        Assert.All(c.Battle.View.Squads, q =>
        {
            var at = LabelOf(c, q);
            BarShows(late, new Area(at.X, at.Y + 10, 60, 3), Palette.SuppressionBar, F(q.SuppressionLevel) / 100, $"suppression bar of squad {q.Id}");
        });
        var contacts = c.Battle.View.KnownEnemies.Select(k => c.Camera.ToScreen(F(k.X), F(k.Y))).ToArray();
        Assert.NotEmpty(contacts);
        // A contact seen to fall is drawn as a body instead (item 2.13); every other one has its marker.
        Assert.All(c.Battle.View.KnownEnemies, k => Assert.True(
            late.Near(c.Camera.ToScreen(F(k.X), F(k.Y)), 8, c.Effects.Fallen.ContainsKey(k.EnemyId) ? p => p == Palette.EnemyDown : Palette.IsEnemy),
            "contact drawn"));
        Assert.All(
            late.Find(new Area(0, 0, 1280, 720), Palette.IsEnemy),
            p => Assert.True(contacts.Any(at => Gap(at, p) <= 40), $"enemy colour away from every contact at {p}"));
        Assert.All(
            Men(c, "de").Select(s => ScreenOf(c, s)).Where(at => contacts.All(k => Gap(at, k) > 40)),
            at => Assert.False(late.Near(at, 2, Palette.IsEnemy), "an unspotted enemy is drawn"));
    }

    [ScreenshotTheory]
    [InlineData("fix-and-assault", 3)]
    [InlineData("bombard-and-creep", 1)]
    public void The_briefing_the_battle_and_the_end_screen_are_drawn(string scenario, int seed)
    {
        // The scripted US plan ends the battle somewhere before the time limit, or at it; the twin finds the tick.
        var twin = new GameController(PlayerBattle.Create(scenario, (ulong)seed, true));
        while (!twin.Over)
        {
            twin.Step();
        }

        var end = (int)twin.Battle.Result!.Tick;
        var out_ = Path.Combine(Root(), "TestResults", "screens", "playable");
        Capture("--scenario", scenario, "--seed", $"{seed}", "--ticks", $"0,{end / 2},{end + 5}", "--scripted", "--briefing", "--out", out_, Opening);
        Png Frame(int tick) => Png.Load(Path.Combine(out_, $"{scenario}-seed{seed}-tick{tick}.png"));
        var layout = twin.Layout;
        var start = Screens.StartButton(layout);

        // The briefing is up at the start: the start button is drawn, and the battle is not on the clock yet.
        Assert.True(Frame(0).Count(start, p => p == Palette.ButtonActive) > start.W * start.H * 0.8f, "briefing's start button");

        // Mid-battle there is neither a briefing nor results.
        var mid = Frame(end / 2);
        Assert.True(mid.Count(start, p => p == Palette.ButtonActive) < start.W * start.H * 0.1f, "no briefing while it is fought");

        var panel = new Area((layout.Width - 860) / 2f, (layout.Height - Screens.ResultsHeight) / 2f, 860, Screens.ResultsHeight);

        // At the end the results panel stands in the middle in the colour of the outcome.
        var colour = twin.Battle.Result!.Outcome == BattleOutcome.Victory ? Palette.MoraleBar : Palette.EnemyTracked;
        var ended = Frame(end + 5);
        Assert.True(ended.Count(new Area(panel.X, panel.Y - 4, panel.W, 8), p => p == colour) > panel.W * 2, "results panel border");
        Assert.True(ended.Count(panel, p => p == Palette.Panel) > panel.W * panel.H * 0.5f, "results panel body");
    }

    [ScreenshotFact]
    public void Selection_rings_are_drawn_round_the_selected_squads_men_only()
    {
        // Close in on the selected squad: at the default zoom its men stand on top of one another's rings.
        var c = Twin("fix-assault", true, 2);
        var us = c.Battle.World.GetSystem<OrgSystem>().Squads.Where(q => q.Side == "us").ToArray();
        var squad = us.Single(q => q.Id == 2).Soldiers;
        var (x, y) = (MathF.Round(squad.Average(s => F(s.X))), MathF.Round(squad.Average(s => F(s.Y))));
        const float zoom = 20;
        var out_ = Path.Combine(Root(), "TestResults", "screens", "zoomed");
        Capture(
            "--scenario", "fix-assault", "--seed", "1", "--ticks", "0", "--scripted", "--select", "2",
            "--zoom", $"{zoom}", "--center", $"{x},{y}", "--out", out_);
        c.Camera.Set(x, y, zoom);
        var frame = Png.Load(Path.Combine(out_, "fix-assault-seed1-tick0.png"));

        var radius = (Math.Clamp(0.8f * zoom, 4, 14) * 1.6f) + 2;
        var men = Men(c, "us").Select(m => (At: ScreenOf(c, m), m.Posture)).ToArray();
        var picked = squad.Select(m => ScreenOf(c, m)).Where(c.Layout.Map.Contains).ToArray();
        Assert.True(picked.Length >= squad.Count / 2, "the selected squad is in view");
        var rings = picked.Select(at => (At: at, Seen: OnRing(frame, at, radius, men, c))).ToArray();
        Assert.True(rings.Sum(r => r.Seen.Open) >= 32 * picked.Length, $"most of each ring is in the open: {rings.Sum(r => r.Seen.Open)} points, {picked.Length} men");
        Assert.All(rings, r => Assert.True(r.Seen.Ringed >= r.Seen.Open * 3 / 4, $"selection ring at {r.At}: {r.Seen}"));

        var apart = us.Where(q => q.Id != 2).SelectMany(q => q.Soldiers).Select(m => ScreenOf(c, m))
            .Where(at => c.Layout.Map.Contains(at) && picked.All(p => Gap(p, at) > 3 * radius)).ToArray();
        Assert.All(apart, at => Assert.True(OnRing(frame, at, radius, men, c).Ringed < 8, $"ring on an unselected man at {at}"));
    }

    [ScreenshotFact]
    public void The_test_map_frame_shows_terrain_hedges_and_buildings()
    {
        var out_ = Path.Combine(Root(), "TestResults", "screens");
        Capture("--scenario", "view-sandbox", "--seed", "1", "--ticks", "0", "--out", out_);
        var c = Twin("view-sandbox", false);
        var frame = Png.Load(Path.Combine(out_, "view-sandbox-seed1-tick0.png"));
        var map = c.Battle.View.Map!;
        var tile = F(map.TileSize);
        var men = Men(c, "us").Select(s => ScreenOf(c, s)).ToArray();
        var built = map.Buildings.SelectMany(b => b.Tiles).ToHashSet();
        Pt At(int x, int y, float dx = 0.5f, float dy = 0.5f) => c.Camera.ToScreen((x + dx) * tile, (y + dy) * tile);
        var tiles = (from y in Enumerable.Range(0, map.Height) from x in Enumerable.Range(0, map.Width) select new TilePos(x, y))
            .Where(t => men.All(m => Gap(m, At(t.X, t.Y)) > 90))
            .ToArray();

        foreach (var type in new[] { TerrainType.Open, TerrainType.Road, TerrainType.LightWoods })
        {
            var sample = tiles.Where(t => map.Tile(t.X, t.Y).Terrain == type && !built.Contains(t)).Take(25).ToArray();
            Assert.NotEmpty(sample);
            Assert.All(sample, t => Assert.True(
                frame.Is(At(t.X, t.Y), Palette.Terrain(type, map.Tile(t.X, t.Y).ElevationDm)), $"{type} at {t}"));
        }

        var buildings = tiles.Where(built.Contains).ToArray();
        Assert.NotEmpty(buildings);
        Assert.All(buildings, t => Assert.True(frame.Is(At(t.X, t.Y), Palette.Building), $"building at {t}"));

        var hedges = tiles.Where(t => map.Tile(t.X, t.Y).HedgeEast).Take(25).ToArray();
        Assert.NotEmpty(hedges);
        Assert.All(hedges, t => Assert.True(frame.Is(At(t.X, t.Y, 1), Palette.Hedge), $"hedge at {t}"));
        Assert.Equal(0, frame.Count(new Area(0, 0, 1280, 720), Palette.IsEnemy));
    }

    [ScreenshotTheory]
    [InlineData("F1", "sight", 500)]
    [InlineData("F2", "values", 40)]
    [InlineData("F3", "truth", 100)]
    [InlineData("F4", "intent", 60)]
    public void Each_overlay_key_puts_its_overlay_on_the_screen_and_no_other(string key, string name, int least)
    {
        var colours = new Dictionary<string, Rgb>
        {
            ["sight"] = Palette.Sight, ["values"] = Palette.Values, ["truth"] = Palette.Truth, ["intent"] = Palette.Intent,
        };
        var map = Twin("fix-assault", true).Layout.Map;
        Png Frame(string folder, params string[] keys)
        {
            var out_ = Path.Combine(Root(), "TestResults", "screens", "overlays", folder);
            string[] options = ["--scenario", "fix-assault", "--seed", "1", "--ticks", "600", "--scripted", "--select", "2", "--out", out_];
            Capture(keys.Length == 0 ? options : [.. options, "--press", string.Join(",", keys)]);
            return Png.Load(Path.Combine(out_, "fix-assault-seed1-tick600.png"));
        }

        var on = Frame(name, key);
        var pixels = on.Count(map, p => p == colours[name]);
        Assert.True(pixels >= least, $"{name}: {pixels} pixels on, at least {least} expected");
        Assert.All(colours.Where(c => c.Key != name), c => Assert.Equal(0, on.Count(map, p => p == c.Value)));

        // Off, both never pressed and pressed twice.
        foreach (var off in new[] { Frame($"{name}-never"), Frame($"{name}-twice", key, key) })
        {
            Assert.All(colours.Values, c => Assert.Equal(0, off.Count(new Area(0, 0, 1280, 720), p => p == c)));
        }
    }

    private static bool Shows(Png frame, TextPrim t) =>
        frame.Count(TextBox.Of(t), p => p == t.Colour) >= 8;

    [ScreenshotFact]
    public void The_opening_view_shows_men_apart_every_selected_squads_orders_and_incoming_fire()
    {
        var c = Twin("fix-assault", true);
        c.FrameOwnForces();
        c.Select(c.Battle.View.Squads.Select(q => q.Id));
        c.Press(Command.CycleRoe);
        StepTo(c, 5);
        var early = c.Frame();
        var incomingAt = 5;
        while (incomingAt < 1800 && !c.Frame().Any(p => p is LinePrim l && l.Colour == Palette.Incoming
            && c.Layout.Map.Contains(l.A) && c.Layout.Map.Contains(l.B)))
        {
            c.Step();
            incomingAt = (int)c.Battle.View.Tick;
        }

        var late = c.Frame();
        var out_ = Path.Combine(Root(), "TestResults", "screens", "followups", "opening");
        var ids = string.Join(",", c.Battle.View.Squads.Select(q => q.Id));
        Capture(Opening, "--scenario", "fix-assault", "--seed", "1", "--scripted", "--select", ids, "--press", "R",
            "--ticks", $"5,{incomingAt}", "--out", out_);
        var first = Png.Load(Path.Combine(out_, "fix-assault-seed1-tick5.png"));
        var fired = Png.Load(Path.Combine(out_, $"fix-assault-seed1-tick{incomingAt}.png"));
        var map = c.Layout.Map;

        // Every squad's heading, order and pending rules change are in the panel.
        var panel = early.OfType<TextPrim>().Where(t => t.At.X >= c.Layout.Panel.X && t.At.Y > c.Layout.Panel.Y).ToArray();
        var wanted = panel.Where(t => t.Text.StartsWith('#') || t.Text.StartsWith("Order:", StringComparison.Ordinal)
            || t.Text.StartsWith("RoE change:", StringComparison.Ordinal)).ToArray();
        Assert.True(wanted.Length >= 3 * c.Battle.View.Squads.Count, $"{wanted.Length} lines");
        Assert.All(wanted, t => Assert.True(Shows(first, t), t.Text));

        // Every own man is on the opening view, drawn at (or eased a little from) his own place.
        var places = Places.Of(c.Battle.View.Squads, c.Camera);
        var men = c.Battle.View.Squads.SelectMany(q => q.Soldiers)
            .Where(m => m.Health is HealthState.Ok or HealthState.Wounded)
            .ToArray();
        Assert.All(men, m => Assert.True(map.Contains(c.Camera.ToScreen(F(m.X), F(m.Y))), $"man {m.Id} off the opening view"));
        Assert.All(men, m => Assert.True(fired.Near(places[m.Id], 5, p => p == Palette.Own), $"man at {places[m.Id]}"));

        var arrows = late.OfType<LinePrim>().Where(l => l.Colour == Palette.Incoming && map.Contains(l.A) && map.Contains(l.B)).ToArray();
        Assert.NotEmpty(arrows);
        Assert.All(arrows, l => Assert.True(
            fired.Near(new Pt((l.A.X + l.B.X) / 2, (l.A.Y + l.B.Y) / 2), 2, p => p == Palette.Incoming), $"arrow {l.A} {l.B}"));
        Assert.Equal(0, first.Count(map, p => p == Palette.Incoming));
    }

    [ScreenshotFact]
    public void A_refused_order_is_marked_on_the_screen()
    {
        var (scenario, seed) = ("fix-assault", 1UL);
        GameController? c = null;
        var tick = 0;
        for (; seed <= 30 && c == null; seed++)
        {
            var twin = new GameController(PlayerBattle.Create(scenario, seed, true));
            twin.FrameOwnForces();
            for (tick = 1; tick <= 1800; tick++)
            {
                twin.Step();
                if (tick % 10 == 0 && twin.Frame().Any(p => p.Colour == Palette.Rejected && p is LinePrim))
                {
                    c = twin;
                    break;
                }
            }
        }

        Assert.NotNull(c);
        seed--;
        var out_ = Path.Combine(Root(), "TestResults", "screens", "followups", "refused");
        Capture(Opening, "--scenario", scenario, "--seed", $"{seed}", "--scripted", "--ticks", $"{tick}", "--out", out_);
        var png = Png.Load(Path.Combine(out_, $"{scenario}-seed{seed}-tick{tick}.png"));
        var pixels = png.Count(c.Layout.Map, p => p == Palette.Rejected);
        Assert.True(pixels >= 20, $"{pixels} pixels of the refused order, seed {seed} tick {tick}");
    }

    /// <summary>The first tick (every second one is tried) at which the twin's frame, over the whole map, has the colour.</summary>
    private static (GameController Twin, int Tick) FirstShowing(string scenario, Rgb colour)
    {
        var c = Twin(scenario, true);
        for (var tick = 2; tick <= 1800; tick += 2)
        {
            StepTo(c, tick);
            if (c.Frame().Any(p => p.Colour == colour && p is not TextPrim && InMap(c, p)))
            {
                return (c, tick);
            }
        }

        throw new InvalidOperationException($"{scenario} never showed {colour}.");
    }

    private static bool InMap(GameController c, Prim p) => p switch
    {
        LinePrim l => c.Layout.Map.Contains(l.A) || c.Layout.Map.Contains(l.B),
        CirclePrim k => c.Layout.Map.Contains(k.Centre),
        RectPrim r => c.Layout.Map.Contains(new Pt(r.X, r.Y)),
        PolyPrim g => c.Layout.Map.Contains(g.Points[0]),
        _ => false,
    };

    private static Png Shot(string folder, string scenario, int tick, params string[] more)
    {
        var out_ = Path.Combine(Root(), "TestResults", "screens", "graphics", folder);
        Capture(["--scenario", scenario, "--seed", "1", "--scripted", "--ticks", $"{tick}", "--out", out_, .. more]);
        return Png.Load(Path.Combine(out_, $"{scenario}-seed1-tick{tick}.png"));
    }

    [ScreenshotTheory]
    [InlineData("own-fire", "fix-assault", "tracer", 40)]
    [InlineData("enemy-fire", "fix-assault", "enemy tracer", 40)]
    [InlineData("flash", "fix-assault", "flash", 8)]
    [InlineData("burst", "bombard-creep", "fireball", 40)]
    [InlineData("enemy-fallen", "fix-assault", "enemy down", 6)]
    [InlineData("wounded", "fix-assault", "wounded", 3)]
    public void Fire_bursts_and_casualties_appear_on_the_screen(string folder, string scenario, string what, int least)
    {
        var colour = what switch
        {
            "tracer" => Palette.OwnTracer,
            "enemy tracer" => Palette.EnemyTracer,
            "flash" => Palette.Flash,
            "fireball" => Palette.Fireball,
            "enemy down" => Palette.EnemyDown,
            _ => Palette.RedCross,
        };
        var (c, tick) = FirstShowing(scenario, colour);
        var frame = Shot(folder, scenario, tick);
        var pixels = frame.Count(c.Layout.Map, p => p == colour);
        Assert.True(pixels >= least, $"{what} at tick {tick}: {pixels} pixels");

        // Before anything happened, none of it.
        Assert.Equal(0, Shot(folder + "-before", scenario, 0).Count(c.Layout.Map, p => p == colour));
    }

    /// <summary>
    /// The opening view as the battle goes on: where the fight is stays on screen without the camera moving. The truth is
    /// used here, so the check does not lean on the view code.
    /// </summary>
    [ScreenshotTheory]
    [InlineData("fix-assault")]
    [InlineData("bombard-creep")]
    public void The_opening_view_still_holds_the_fight_a_minute_and_more_in(string scenario)
    {
        var c = Twin(scenario, true);
        c.FrameOwnForces();
        var out_ = Path.Combine(Root(), "TestResults", "screens", "graphics", "opening");
        Capture(Opening, "--scenario", scenario, "--seed", "1", "--scripted", "--ticks", "0,200,600,900", "--out", out_);
        var map = c.Layout.Map;
        foreach (var tick in new[] { 0, 200, 600, 900 })
        {
            StepTo(c, tick);
            var frame = Png.Load(Path.Combine(out_, $"{scenario}-seed1-tick{tick}.png"));
            Assert.All(Men(c, "us").Concat(Men(c, "de")), s => Assert.True(map.Contains(ScreenOf(c, s)), $"man {s.Id} at tick {tick}"));
            var places = Places.Of(c.Battle.View.Squads, c.Camera);
            Assert.All(places.Values, at => Assert.True(frame.Near(at, 5, p => p == Palette.Own), $"own man at {at}, tick {tick}"));
            var contacts = c.Battle.View.KnownEnemies.Where(k => !c.Effects.Fallen.ContainsKey(k.EnemyId)).ToArray();
            Assert.All(contacts, k => Assert.True(
                frame.Near(c.Camera.ToScreen(F(k.X), F(k.Y)), 10, Palette.IsEnemy), $"contact at {k.X},{k.Y}, tick {tick}"));
            if (scenario == "bombard-creep" && tick >= 600)
            {
                Assert.True(frame.Count(map, p => p == Palette.Mission) >= 20, $"target mark at tick {tick}");
                Assert.True(frame.Count(map, p => p == Palette.Crater) >= 60, $"craters at tick {tick}");
            }

            if (scenario == "fix-assault" && tick == 200)
            {
                Assert.NotEmpty(contacts);
            }
        }
    }

    [ScreenshotFact]
    public void Craters_stay_on_the_screen_where_shells_burst()
    {
        var c = Twin("bombard-creep", true);
        StepTo(c, 900);
        var frame = Shot("craters", "bombard-creep", 900);
        Assert.NotEmpty(c.Effects.Craters);
        var seen = c.Effects.Craters.Count(k => frame.Near(c.Camera.ToScreen(F(k.X), F(k.Y)), 5, p => p == Palette.Crater));
        Assert.True(seen >= (c.Effects.Craters.Count + 1) / 2, $"{seen} of {c.Effects.Craters.Count} craters");
    }

    [ScreenshotFact]
    public void Own_men_who_are_down_are_on_the_screen()
    {
        var (scenario, seed, tick) = FirstOwnCasualty();
        var c = new GameController(PlayerBattle.Create(scenario, seed, true));
        StepTo(c, tick);
        var down = c.Battle.View.Squads.SelectMany(q => q.Soldiers).Where(Down).ToArray();
        Assert.NotEmpty(down);
        var out_ = Path.Combine(Root(), "TestResults", "screens", "graphics", "own-down");
        Capture("--scenario", scenario, "--seed", $"{seed}", "--scripted", "--ticks", $"{tick}", "--out", out_);
        var frame = Png.Load(Path.Combine(out_, $"{scenario}-seed{seed}-tick{tick}.png"));
        c.Camera.Fit(c.Battle.View.Map!);
        Assert.All(down, m => Assert.True(
            frame.Near(c.Camera.ToScreen(F(m.X), F(m.Y)), 6, p => p == Palette.Down), $"{m.Health} man {m.Id} at tick {tick}"));
    }

    private static bool Down(SoldierView m) => m.Health is HealthState.Incapacitated or HealthState.Dead;

    private static (string Scenario, ulong Seed, int Tick) FirstOwnCasualty()
    {
        for (var seed = 1UL; seed <= 20; seed++)
        {
            foreach (var scenario in new[] { "fix-assault", "bombard-creep" })
            {
                var battle = PlayerBattle.Create(scenario, seed, true);
                for (var tick = 1; tick <= 1800; tick++)
                {
                    battle.Step();
                    if (tick % 10 == 0 && battle.View.Squads.SelectMany(q => q.Soldiers).Any(Down))
                    {
                        return (scenario, seed, tick);
                    }
                }
            }
        }

        throw new InvalidOperationException("No scripted battle has an own casualty.");
    }

    /// <summary>
    /// Whether the man's pixels have the side's colour at a place beside him, given in figure half-sizes along and across
    /// the way he faces. The places below are the shapes as the legend describes them, not asked of the drawing code.
    /// </summary>
    private static bool Blue(Png frame, Pt at, (float X, float Y) way, float along, float across) =>
        frame.Is(
            new Pt(at.X + (14 * ((way.X * along) - (way.Y * across))), at.Y + (14 * ((way.Y * along) + (way.X * across)))),
            Palette.Own);

    private static int Corners(Png frame, Pt at, float x, float y) =>
        new[] { (x, y), (-x, y), (x, -y), (-x, -y) }.Count(p => Blue(frame, at, (1, 0), p.Item1, p.Item2));

    [ScreenshotTheory]
    [InlineData("fix-assault", 0, Posture.Standing)]
    [InlineData("fix-assault", 0, Posture.Kneeling)]
    [InlineData("bombard-creep", 1, Posture.Kneeling)]
    [InlineData("bombard-creep", 0, Posture.Prone)]
    public void Men_with_no_known_direction_show_their_posture_and_no_facing(string scenario, int squad, Posture posture)
    {
        var c = Twin(scenario, true);
        var men = c.Battle.View.Squads.Single(q => q.Id == (scenario == "fix-assault" && posture == Posture.Kneeling ? 2 : squad)).Soldiers;
        var (x, y) = (MathF.Round(men.Average(m => F(m.X))), MathF.Round(men.Average(m => F(m.Y))));
        c.Camera.Set(x, y, 20);
        var frame = Shot($"unknown-{posture}-{scenario}", scenario, 0, "--zoom", "20", "--center", $"{x},{y}");
        Assert.All(men, m => Assert.Equal(posture, m.Posture));
        Assert.All(men, m =>
        {
            var at = c.Camera.ToScreen(F(m.X), F(m.Y));
            // A disc reaches (0, .6) only; a square its corners at .62 too; a sprawl the far corners and not the sides.
            var (side, corner, far) = (Corners(frame, at, 0, 0.58f), Corners(frame, at, 0.62f, 0.62f), Corners(frame, at, 0.84f, 0.84f));
            var seen = posture switch
            {
                Posture.Standing => side == 4 && corner == 0 && far == 0,
                Posture.Kneeling => side == 4 && corner == 4 && far == 0,
                _ => side == 0 && far == 4,
            };
            Assert.True(seen, $"{posture} man {m.Id}: side {side}, corner {corner}, far {far}");
            Assert.False(frame.Near(at, 14, p => p == Palette.Weapon), "a weapon line on a man whose direction is not known");
        });
    }

    [ScreenshotTheory]
    [InlineData(150, Posture.Kneeling)]
    [InlineData(600, Posture.Standing)]
    public void Walking_men_show_their_posture_and_point_the_way_they_go(int tick, Posture expected)
    {
        var c = Twin("fix-assault", true);
        StepTo(c, tick - 1);
        var before = c.Battle.View.Squads.SelectMany(q => q.Soldiers).ToDictionary(m => m.Id);
        StepTo(c, tick);
        var squad = c.Battle.View.Squads.Single(q => q.Id == 0).Soldiers;
        var (x, y) = (MathF.Round(squad.Average(m => F(m.X))), MathF.Round(squad.Average(m => F(m.Y))));
        c.Camera.Set(x, y, 20);
        var frame = Shot($"walking-zoomed-{tick}", "fix-assault", tick, "--zoom", "20", "--center", $"{x},{y}");
        var walkers = squad.Where(m => (m.X != before[m.Id].X || m.Y != before[m.Id].Y) && m.Posture != Posture.Prone
            && c.Layout.Map.Contains(c.Camera.ToScreen(F(m.X), F(m.Y)))).ToArray();
        Assert.True(walkers.Length >= 4, $"{walkers.Length} walkers");
        int ahead = 0, behind = 0, shaped = 0;
        foreach (var m in walkers)
        {
            var (dx, dy) = (F(m.X - before[m.Id].X), F(m.Y - before[m.Id].Y));
            var length = MathF.Sqrt((dx * dx) + (dy * dy));
            var way = (X: dx / length, Y: dy / length);
            var at = c.Camera.ToScreen(F(m.X), F(m.Y));
            bool Gun(float sign) => frame.Near(
                new Pt(at.X + (sign * 14 * ((way.X * 1.5f) - (way.Y * 0.31f))), at.Y + (sign * 14 * ((way.Y * 1.5f) + (way.X * 0.31f)))),
                3, p => p == Palette.Weapon);
            ahead += Gun(1) ? 1 : 0;
            behind += Gun(-1) ? 1 : 0;
            // Standing: shoulders out to the sides. Kneeling: wide at the back, behind the shoulders' line.
            var shoulders = Blue(frame, at, way, -0.2f, 0.95f) || Blue(frame, at, way, -0.2f, -0.95f);
            var haunches = Blue(frame, at, way, -0.65f, 0.75f) || Blue(frame, at, way, -0.65f, -0.75f);
            shaped += (m.Posture == Posture.Standing ? shoulders && !haunches : haunches) ? 1 : 0;
        }

        Assert.True(ahead >= walkers.Length * 3 / 4 && behind <= walkers.Length / 4, $"{walkers.Length} walkers: weapon ahead {ahead}, behind {behind}");
        Assert.True(shaped >= walkers.Length * 3 / 4, $"{shaped} of {walkers.Length} drawn in their posture");
        Assert.Contains(walkers, m => m.Posture == expected);
    }

    [ScreenshotFact]
    public void The_legend_key_puts_the_legend_on_the_screen()
    {
        var map = Twin("fix-assault", true).Layout.Map;
        var on = Shot("legend", "fix-assault", 0, "--press", "L");
        var off = Shot("legend-off", "fix-assault", 0, "--press", "L,L");
        Assert.True(on.Count(map, p => p == Palette.Panel) > 50_000, "legend panel");
        Assert.True(on.Count(map, p => p == Palette.OwnTracer) > 20 && on.Count(map, Palette.IsEnemy) > 20, "legend symbols");
        Assert.Equal(0, off.Count(map, p => p == Palette.Panel));
    }

    /// <summary>A reader for the 8-bit RGB or RGBA, non-interlaced PNG files Godot writes.</summary>
    private sealed class Png(int width, int height, int channels, byte[] pixels)
    {
        public int Width => width;

        public int Height => height;

        private Rgb this[int x, int y]
        {
            get
            {
                var i = ((y * width) + x) * channels;
                return new Rgb(pixels[i], pixels[i + 1], pixels[i + 2]);
            }
        }

        public bool Is(Pt at, Rgb colour) => this[(int)at.X, (int)at.Y] == colour;

        public IEnumerable<Pt> Find(Area area, Func<Rgb, bool> wanted)
        {
            for (var y = Math.Max(0, (int)area.Y); y < Math.Min(height, (int)area.Bottom); y++)
            {
                for (var x = Math.Max(0, (int)area.X); x < Math.Min(width, (int)area.Right); x++)
                {
                    if (wanted(this[x, y]))
                    {
                        yield return new Pt(x, y);
                    }
                }
            }
        }

        public int Count(Area area, Func<Rgb, bool> wanted) => Find(area, wanted).Count();

        public bool Near(Pt at, float radius, Func<Rgb, bool> wanted) =>
            Find(new Area(at.X - radius, at.Y - radius, (2 * radius) + 1, (2 * radius) + 1), wanted).Any();

        public static Png Load(string path)
        {
            var file = File.ReadAllBytes(path).AsSpan();
            int width = 0, height = 0, channels = 0;
            var data = new MemoryStream();
            for (var at = 8; at < file.Length;)
            {
                var length = BinaryPrimitives.ReadInt32BigEndian(file[at..]);
                var type = System.Text.Encoding.ASCII.GetString(file.Slice(at + 4, 4));
                var body = file.Slice(at + 8, length);
                if (type == "IHDR")
                {
                    width = BinaryPrimitives.ReadInt32BigEndian(body);
                    height = BinaryPrimitives.ReadInt32BigEndian(body[4..]);
                    Assert.True(body[8] == 8 && body[9] is 2 or 6 && body[12] == 0, "unexpected PNG format");
                    channels = body[9] == 2 ? 3 : 4;
                }
                else if (type == "IDAT")
                {
                    data.Write(body);
                }

                at += length + 12;
            }

            data.Position = 0;
            using var zlib = new ZLibStream(data, CompressionMode.Decompress);
            var stride = width * channels;
            var pixels = new byte[stride * height];
            for (var y = 0; y < height; y++)
            {
                var filter = zlib.ReadByte();
                var row = pixels.AsSpan(y * stride, stride);
                zlib.ReadExactly(row);
                for (var i = 0; i < stride; i++)
                {
                    int a = i >= channels ? row[i - channels] : 0;
                    int b = y > 0 ? pixels[((y - 1) * stride) + i] : 0;
                    int c = y > 0 && i >= channels ? pixels[((y - 1) * stride) + i - channels] : 0;
                    int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - (2 * c));
                    row[i] += (byte)(filter switch
                    {
                        1 => a,
                        2 => b,
                        3 => (a + b) / 2,
                        4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c,
                        _ => 0,
                    });
                }
            }

            return new Png(width, height, channels, pixels);
        }
    }
}
