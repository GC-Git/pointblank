using PointBlank.Sim;

namespace PointBlank.Presentation;

/// <summary>
/// The scenario menu, the briefing and the plain end-of-battle text (item 2.7), as flat placeholder shapes and text.
/// Milestone 7 builds the real results screen. Only what the player may know is shown: the briefing is written text, and
/// the results are read from the battle only once it is over.
/// </summary>
public static class Screens
{
    private const float PanelWidth = 860;
    private const int Body = 15;

    /// <summary>The height of the results panel, in pixels.</summary>
    public const float ResultsHeight = 220;

    /// <summary>The scenario menu: one entry per playable scenario, each clickable and on its number key.</summary>
    public static IReadOnlyList<Prim> Menu(Layout layout, IReadOnlyList<ScenarioBriefing> scenarios)
    {
        var list = new List<Prim> { new RectPrim(0, 0, layout.Width, layout.Height, Palette.Backdrop) };
        var x = (layout.Width - PanelWidth) / 2;
        list.Add(new TextPrim(new Pt(x, 110), "POINT BLANK", Palette.Text, 40));
        list.Add(new TextPrim(new Pt(x, 145), "Normandy 1944. Choose a scenario: press its number or click it.", Palette.DimText, 16));
        foreach (var (id, area) in MenuEntries(layout, scenarios))
        {
            var number = scenarios.ToList().FindIndex(s => s.Id == id) + 1;
            var b = scenarios.First(s => s.Id == id);
            list.Add(new RectPrim(area.X, area.Y, area.W, area.H, Palette.Button));
            list.Add(new TextPrim(new Pt(area.X + 16, area.Y + 34), $"{number}   {b.Title}", Palette.Text, 22));
            list.Add(new TextPrim(new Pt(area.X + 16, area.Y + 62), b.Summary, Palette.DimText, 15));
        }

        list.Add(new TextPrim(new Pt(x, layout.Height - 60), "Prototype with placeholder graphics. Close the window to quit.", Palette.DimText, 13));
        return list;
    }

    /// <summary>The clickable entries of the menu, in order.</summary>
    public static IReadOnlyList<(string Id, Area Area)> MenuEntries(Layout layout, IReadOnlyList<ScenarioBriefing> scenarios)
    {
        var x = (layout.Width - PanelWidth) / 2;
        return scenarios.Select((s, i) => (s.Id, new Area(x, 200 + (i * 100), PanelWidth, 84))).ToArray();
    }

    /// <summary>The briefing panel; the battle waits behind it until the player starts.</summary>
    public static void Briefing(List<Prim> list, Layout layout, ScenarioBriefing b)
    {
        var panel = Panel(layout, 640);
        list.Add(new RectPrim(panel.X, panel.Y, panel.W, panel.H, Palette.Panel));
        list.Add(new RectPrim(panel.X, panel.Y, panel.W, panel.H, Palette.DimText, false, 2));
        var x = panel.X + 24;
        var y = panel.Y + 40f;
        list.Add(new TextPrim(new Pt(x, y), $"BRIEFING: {b.Title}", Palette.Text, 26));
        y += 36;
        var wide = panel.W - 48;
        Section(list, x, ref y, wide, "Objective", b.Objective, Palette.Selected);
        Section(list, x, ref y, wide, "Your forces", b.Forces, Palette.Text);
        Section(list, x, ref y, wide, "Not available yet", b.Missing, Palette.EnemyStale);
        Section(list, x, ref y, wide, "Controls", b.Controls, Palette.DimText);
        var start = StartButton(layout);
        list.Add(new RectPrim(start.X, start.Y, start.W, start.H, Palette.ButtonActive));
        list.Add(new TextPrim(new Pt(start.X + 24, start.Y + 28), "Start the battle  [Enter]", Palette.Text, 17));
    }

    /// <summary>The button that ends the briefing.</summary>
    public static Area StartButton(Layout layout)
    {
        var panel = Panel(layout, 640);
        return new Area(panel.X + 24, panel.Bottom - 64, 300, 40);
    }

    /// <summary>The plain results text; the battle is over behind it.</summary>
    public static void Results(List<Prim> list, Layout layout, BattleVerdict r)
    {
        var panel = Panel(layout, ResultsHeight);
        list.Add(new RectPrim(panel.X, panel.Y, panel.W, panel.H, Palette.Panel));
        list.Add(new RectPrim(panel.X, panel.Y, panel.W, panel.H, r.Outcome == BattleOutcome.Victory ? Palette.MoraleBar : Palette.EnemyTracked, false, 3));
        var x = panel.X + 24;
        var y = panel.Y + 44f;
        list.Add(new TextPrim(new Pt(x, y), r.Headline, r.Outcome == BattleOutcome.Victory ? Palette.MoraleBar : Palette.EnemyStale, 24));
        y += 12;
        foreach (var line in r.Lines.SelectMany(l => Wrap(l, panel.W - 48, Body)))
        {
            y += 26;
            list.Add(new TextPrim(new Pt(x, y), line, Palette.Text, Body));
        }

        list.Add(new TextPrim(new Pt(x, panel.Bottom - 22), "Press Enter to return to the scenario menu.", Palette.DimText, 14));
    }

    /// <summary>Breaks <paramref name="text"/> into lines that fit <paramref name="width"/> pixels (an estimate for the default font).</summary>
    public static IReadOnlyList<string> Wrap(string text, float width, int size)
    {
        var limit = Math.Max(8, (int)(width / (size * 0.56f)));
        var lines = new List<string>();
        var line = string.Empty;
        foreach (var word in text.Split(' '))
        {
            if (line.Length > 0 && line.Length + 1 + word.Length > limit)
            {
                lines.Add(line);
                line = word;
            }
            else
            {
                line = line.Length == 0 ? word : $"{line} {word}";
            }
        }

        lines.Add(line);
        return lines;
    }

    private static Area Panel(Layout layout, float height) =>
        new((layout.Width - PanelWidth) / 2, (layout.Height - height) / 2, PanelWidth, height);

    private static void Section(List<Prim> list, float x, ref float y, float width, string title, IReadOnlyList<string> lines, Rgb colour)
    {
        list.Add(new TextPrim(new Pt(x, y), title.ToUpperInvariant(), Palette.DimText, 12));
        y += 20;
        foreach (var line in lines)
        {
            foreach (var part in Wrap(line, width - 16, Body))
            {
                list.Add(new TextPrim(new Pt(x + 8, y), part, colour, Body));
                y += 20;
            }
        }

        y += 10;
    }
}
