using PointBlank.Presentation;
using PointBlank.Sim.Map;

namespace PointBlank.Sim.Tests.Presentation;

/// <summary>Item 2.13 flicker fix: the drawn offset of a crowded man is smoothed, and never carries a figure across a hedge or wall.</summary>
public class StablePlacesTests
{
    private static float F(Fixed v) => v.Raw / 4294967296f;

    private static float Dist(Pt a, Pt b) => MathF.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    /// <summary>The largest one-tick jump of a man who did not move, over a battle at the opening zoom.</summary>
    private static float MaxStationaryJump(string scenario, ulong seed, int ticks, out int samples)
    {
        var c = new GameController(PlayerBattle.Create(scenario, seed, true));
        c.FrameOwnForces();
        var last = new Dictionary<int, (Pt Drawn, float X, float Y)>();
        var worst = 0f;
        samples = 0;
        for (var t = 0; t < ticks; t++)
        {
            c.Step();
            var placed = c.Placed();
            foreach (var m in c.Battle.View.Squads.SelectMany(q => q.Soldiers))
            {
                if (!placed.TryGetValue(m.Id, out var at))
                {
                    last.Remove(m.Id);
                    continue;
                }

                if (last.TryGetValue(m.Id, out var before) && before.X == F(m.X) && before.Y == F(m.Y))
                {
                    worst = MathF.Max(worst, Dist(before.Drawn, at));
                    samples++;
                }

                last[m.Id] = (at, F(m.X), F(m.Y));
            }
        }

        return worst;
    }

    [Theory]
    [InlineData("fix-assault", 1UL)]
    [InlineData("fix-assault", 2UL)]
    [InlineData("fix-assault", 3UL)]
    [InlineData("fix-assault", 4UL)]
    [InlineData("fix-assault", 5UL)]
    [InlineData("bombard-creep", 1UL)]
    [InlineData("bombard-creep", 2UL)]
    [InlineData("bombard-creep", 3UL)]
    public void A_man_who_stands_still_never_jumps_more_than_a_pixel_between_ticks(string scenario, ulong seed)
    {
        var worst = MaxStationaryJump(scenario, seed, 900, out var samples);
        Assert.True(samples > 1000, $"only {samples} stationary samples");
        Assert.True(worst <= PlaceSmoother.MaxStepPixels + 0.05f, $"{scenario} seed {seed}: a still man jumped {worst:0.00} px in one tick");
    }

    [Fact]
    public void A_man_first_seen_starts_at_his_eased_place_so_the_opening_view_is_right()
    {
        var c = new GameController(PlayerBattle.Create("fix-assault", 1, true));
        c.FrameOwnForces();
        var raw = Places.Of(c.Battle.View.Squads, c.Camera);
        var placed = c.Placed();
        Assert.All(raw, p => Assert.True(Dist(p.Value, placed[p.Key]) < 0.01f, $"man {p.Key} not at his target on opening"));
    }

    [Fact]
    public void A_large_zoom_step_puts_every_man_at_his_target_again()
    {
        var c = new GameController(PlayerBattle.Create("fix-assault", 1, true));
        c.FrameOwnForces();
        for (var i = 0; i < 30; i++)
        {
            c.Step();
        }

        c.Camera.Set(c.Camera.CentreX, c.Camera.CentreY, c.Camera.Scale * 0.5f);
        var raw = Places.Of(c.Battle.View.Squads, c.Camera);
        var placed = c.Placed();
        Assert.All(raw, p => Assert.True(Dist(p.Value, placed[p.Key]) < 0.01f));
    }

    [Fact]
    public void A_men_drawn_place_is_never_more_than_six_metres_from_his_true_place()
    {
        var c = new GameController(PlayerBattle.Create("fix-assault", 2, true));
        c.FrameOwnForces();
        for (var i = 0; i < 400; i++)
        {
            c.Step();
            var placed = c.Placed();
            foreach (var m in c.Battle.View.Squads.SelectMany(q => q.Soldiers).Where(m => placed.ContainsKey(m.Id)))
            {
                Assert.True(Dist(placed[m.Id], c.Camera.ToScreen(F(m.X), F(m.Y))) <= (Places.MaxShiftMetres * c.Camera.Scale) + 0.05f);
            }
        }
    }

    private static MapView Field(int width, int height, Func<int, int, MapTileView> tile, IReadOnlyList<BuildingView>? buildings = null) =>
        new("t", width, height, Fixed.FromInt(2),
            Enumerable.Range(0, width * height).Select(i => tile(i % width, i / width)).ToArray(), buildings ?? []);

    [Fact]
    public void A_hedge_or_wall_between_two_points_blocks_them_and_open_ground_does_not()
    {
        var hedged = Field(4, 4, (x, y) => new MapTileView(default, 0, x == 1, false)); // a hedge on the east edge of column 1
        var barriers = new Barriers(hedged);
        Assert.True(barriers.Blocked(3, 3, 5.5f, 3), "across the hedge");
        Assert.True(barriers.Blocked(5.5f, 3, 3, 3), "across the hedge the other way");
        Assert.True(barriers.Blocked(3, 3, 5.5f, 5), "across the hedge on a slant");
        Assert.False(barriers.Blocked(0.5f, 3, 3.5f, 3), "short of the hedge");
        Assert.False(barriers.Blocked(4.5f, 1, 7, 7), "wholly beyond the hedge");

        var walled = Field(4, 4, (_, _) => new MapTileView(default, 0, false, false),
            [new BuildingView("b", 1, [new TilePos(1, 1)], [])]);
        var wall = new Barriers(walled);
        Assert.True(wall.Blocked(3, 3, 1, 3), "out of the building through its wall");
        Assert.False(wall.Blocked(2.2f, 2.2f, 3.8f, 3.8f), "within the building");
    }

    [Theory]
    [InlineData("fix-assault", 1UL)]
    [InlineData("fix-assault", 3UL)]
    [InlineData("bombard-creep", 2UL)]
    public void No_figure_is_drawn_across_a_hedge_or_wall_from_its_true_place(string scenario, ulong seed)
    {
        var c = new GameController(PlayerBattle.Create(scenario, seed, true));
        var barriers = new Barriers(c.Battle.View.Map!);
        c.FrameOwnForces();
        // Zoomed in on the men, where the whole map's hedges are close to the figures, and out at the opening view.
        foreach (var zoom in new[] { 0f, 14f, 5f })
        {
            if (zoom > 0)
            {
                var men = c.Battle.View.Squads.SelectMany(q => q.Soldiers).ToArray();
                c.Camera.Set(men.Average(m => F(m.X)), men.Average(m => F(m.Y)), zoom);
            }

            for (var i = 0; i < 150; i++)
            {
                c.Step();
                var placed = c.Placed();
                foreach (var m in c.Battle.View.Squads.SelectMany(q => q.Soldiers).Where(m => placed.ContainsKey(m.Id)))
                {
                    var (x, y) = c.Camera.ToWorld(placed[m.Id]);
                    Assert.False(barriers.Blocked(F(m.X), F(m.Y), x, y), $"man {m.Id} drawn across an edge at tick {i}");
                }
            }
        }
    }
}
