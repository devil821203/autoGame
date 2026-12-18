using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class KnownWorldOverview : Control
{
    private WorldRegion[] regions = [];
    private RegionRoute[] routes = [];
    private Dictionary<string, string> observedNames = new(StringComparer.Ordinal);
    private string? currentRegion;
    private bool usesIntelligence;
    public event Action<string>? RegionSelected;

    public void Refresh(WorldState world, CharacterState player)
    {
        usesIntelligence = world.ExplorationIntelligence is not null;
        var observations = !usesIntelligence ? null :
            ExplorationIntelligence.Known(world, player.Id, IntelligenceField.Geography)
                .ToDictionary(fact => fact.Cell, fact => fact.Geography!);
        var known = observations is null ? HexTravelKnowledge.Observe(world, player.Id, HexMapPanel.NormalSightRadius)
            : observations.Where(pair => pair.Value is
                { SiteKind: SiteKind.Town or SiteKind.City or SiteKind.Village, SiteName: not null })
                .Select(pair => pair.Key).ToHashSet();
        var topology = world.HexMap?.Regional;
        regions = topology?.Regions.Where(region => known.Contains(region.Town)).ToArray() ?? [];
        observedNames = observations is null ? new(StringComparer.Ordinal)
            : regions.ToDictionary(region => region.Id, region => observations[region.Town].SiteName!, StringComparer.Ordinal);
        var ids = regions.Select(region => region.Id).ToHashSet(StringComparer.Ordinal);
        routes = topology?.Routes.Where(route => ids.Contains(route.FromRegion) && ids.Contains(route.ToRegion) &&
            KnowsRoad(route.From) && KnowsRoad(route.To)).ToArray() ?? [];
        currentRegion = player.RegionId;
        QueueRedraw();

        bool KnowsRoad(HexCoord cell) => observations is null ? known.Contains(cell) :
            observations.GetValueOrDefault(cell) is { HasRoad: true, TerrainOnly: false };
    }

    public override void _Ready() => Resized += QueueRedraw;

    private Dictionary<string, Vector2> LayoutPositions()
    {
        if (regions.Length == 0) return [];
        var points = regions.ToDictionary(region => region.Id,
            region => new Vector2(region.Town.Q + region.Town.R / 2f, region.Town.R * 0.866f));
        var lo = new Vector2(points.Values.Min(point => point.X), points.Values.Min(point => point.Y));
        var hi = new Vector2(points.Values.Max(point => point.X), points.Values.Max(point => point.Y));
        var span = hi - lo;
        float scale = Math.Min(Math.Max(1, Size.X - 160) / Math.Max(1, span.X), Math.Max(1, Size.Y - 105) / Math.Max(1, span.Y));
        return points.ToDictionary(item => item.Key, item => Size / 2 + (item.Value - (lo + hi) / 2) * scale);
    }

    public override void _Draw()
    {
        DrawRect(new(Vector2.Zero, Size), new Color("#132825"));
        var font = GetThemeDefaultFont();
        var points = LayoutPositions();
        string heading = points.Count == 0 ? "尚無已知區域" : "已知世界　點選聚落返回區域地圖";
        if (usesIntelligence && routes.Length > 0) heading += "　虛線為已觀察路段";
        DrawString(font, new(20, 30), heading, fontSize: 17,
            modulate: new Color("#e8e6d7"));
        foreach (var route in routes)
            DrawDashedLine(points[route.FromRegion], points[route.ToRegion],
                new Color(usesIntelligence || route.Open ? "#91aa9d" : "#ad7970"), 2);
        foreach (var region in regions)
        {
            var point = points[region.Id];
            var color = new Color(region.Id == currentRegion ? "#89dbba" : "#e4c78a");
            DrawCircle(point, 13, color);
            DrawCircle(point, 8, new Color("#213e36"));
            DrawString(font, point + new Vector2(18, 5), observedNames.GetValueOrDefault(region.Id, region.Name),
                fontSize: 17, modulate: color);
        }
    }

    public override void _GuiInput(InputEvent input)
    {
        if (input is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        foreach (var (region, point) in LayoutPositions())
        {
            if (click.Position.DistanceTo(point) > 22) continue;
            RegionSelected?.Invoke(region);
            AcceptEvent();
            return;
        }
    }
}
