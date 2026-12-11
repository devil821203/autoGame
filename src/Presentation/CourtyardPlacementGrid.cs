using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class CourtyardPlacementGrid : Control
{
    private const int Pitch=20;
    private readonly record struct CellAppearance(BuildingStatus? Status, int Walls, bool Entry);
    private static readonly LocalCell[] Neighbors = [new(-1, 0), new(0, -1), new(1, 0), new(0, 1)];
    private static readonly Vector2[] WallCorners = [new(1, 18), new(1, 1), new(18, 1), new(18, 18)];
    private LocalConstructionSnapshot? layout;
    private Dictionary<LocalCell,CellAppearance> occupancy=[];
    private Dictionary<LocalCell,CellAppearance> nextOccupancy=[];
    private readonly HashSet<LocalCell> reserved=[];
    private bool showRoofs = true;
    private bool showWalls = true;
    private int workPhase;
    private LocalBlueprint? preview;
    private LocalCell origin;
    private LocalCell? start;
    private LocalCell end;
    public event Action<LocalCell,LocalCell>? Dragged;

    public void Bind(LocalConstructionSnapshot value)
    {
        layout=value;
        occupancy.Clear();
        reserved.Clear();
        preview=null;
        start=null;
        origin=new(value.Walkable.Min(c=>c.X),value.Walkable.Min(c=>c.Y));
        CustomMinimumSize=new((value.Walkable.Max(c=>c.X)-origin.X+1)*Pitch,
            (value.Walkable.Max(c=>c.Y)-origin.Y+1)*Pitch);
        QueueRedraw();
    }

    public void SetBuildingLayers(bool roofs, bool walls)
    {
        if (showRoofs == roofs && showWalls == walls) return;
        showRoofs = roofs;
        showWalls = walls;
        QueueRedraw();
    }

    public void UpdateOccupancy(IEnumerable<(LocalBlueprint Blueprint, BuildingStatus? Status)> buildings,
        IEnumerable<LocalCell> offers, long tick)
    {
        nextOccupancy.Clear();
        bool building = false;
        foreach (var (blueprint,status) in buildings)
        {
            if (status == BuildingStatus.Cancelled) continue;
            building |= status == BuildingStatus.Constructing;
            var finished = status == BuildingStatus.Complete ? blueprint.Footprint.ToHashSet() : null;
            foreach (var cell in blueprint.Footprint)
            {
                int walls = 0;
                bool entry = cell == blueprint.Entry;
                if (finished is not null && !entry)
                    for (int i = 0; i < Neighbors.Length; i++)
                    {
                        var offset = Neighbors[i];
                        if (!finished.Contains(new(cell.X + offset.X, cell.Y + offset.Y))) walls |= 1 << i;
                    }
                nextOccupancy[cell] = new(status, walls, entry);
            }
        }
        int phase = building ? (int)(tick % 4) : 0;
        if (phase == workPhase && occupancy.Count == nextOccupancy.Count && reserved.SetEquals(offers) &&
            nextOccupancy.All(entry => occupancy.TryGetValue(entry.Key,out var prior) && prior == entry.Value)) return;
        (occupancy,nextOccupancy) = (nextOccupancy,occupancy);
        reserved.Clear();
        reserved.UnionWith(offers);
        workPhase = phase;
        QueueRedraw();
    }
    public void ShowPreview(LocalBlueprint? blueprint)
    {
        if(ReferenceEquals(preview,blueprint)) return;
        preview=blueprint;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent input)
    {
        if(layout is null || input is not InputEventMouse mouse) return;
        LocalCell cell=new(origin.X+Mathf.FloorToInt(mouse.Position.X/Pitch),
            origin.Y+Mathf.FloorToInt(mouse.Position.Y/Pitch));
        if(input is InputEventMouseButton {ButtonIndex:MouseButton.Left} button)
        {
            if(button.Pressed) start=layout.Walkable.Contains(cell) ? cell : null;
            else if(start is { } first)
            {
                start=null;
                Dragged?.Invoke(first,cell);
            }
        }
        else if(start is null || input is not InputEventMouseMotion) return;
        end=cell;
        QueueRedraw();
        AcceptEvent();
    }

    public override void _Draw()
    {
        if(layout is null) return;
        foreach(var cell in layout.Walkable)
        {
            bool occupied = occupancy.TryGetValue(cell,out var appearance);
            var status = appearance.Status;
            var color=cell==layout.Entrance ? Colors.Gold : occupied ? Colors.SlateGray : Colors.DarkSeaGreen;
            if (status == BuildingStatus.Complete)
                color = showRoofs ? new Color("976e56") : appearance.Entry ? new Color("d69e6c") : new Color("c8b28d");
            if(reserved.Contains(cell)) color=Colors.MediumPurple;
            if(preview?.Footprint.Contains(cell)==true) color=Colors.SkyBlue;
            if(preview?.Entry==cell) color=Colors.Coral;
            if(start is { } first && cell.X>=Math.Min(first.X,end.X) && cell.X<=Math.Max(first.X,end.X) &&
                cell.Y>=Math.Min(first.Y,end.Y) && cell.Y<=Math.Max(first.Y,end.Y)) color=Colors.SkyBlue;
            var corner = new Vector2((cell.X-origin.X)*Pitch,(cell.Y-origin.Y)*Pitch);
            DrawRect(new Rect2(corner, new Vector2(Pitch-1,Pitch-1)),color);
            if (showWalls && status == BuildingStatus.Complete)
                for (int i = 0; i < WallCorners.Length; i++)
                    if ((appearance.Walls & (1 << i)) != 0)
                        DrawLine(corner + WallCorners[i], corner + WallCorners[(i + 1) % WallCorners.Length], new Color("3c322d"), 2);
            if (status is BuildingStatus.Constructing or BuildingStatus.Suspended)
            {
                var timber = new Color("deb882");
                DrawLine(corner+new Vector2(3,16),corner+new Vector2(3,4),timber,2);
                DrawLine(corner+new Vector2(15,16),corner+new Vector2(15,4),timber,2);
                DrawLine(corner+new Vector2(3,14),corner+new Vector2(15,6),timber,2);
                DrawLine(corner+new Vector2(2,5),corner+new Vector2(16,5),timber,2);
                if (status == BuildingStatus.Constructing)
                    DrawCircle(corner+new Vector2(4+3*workPhase,4),2,Colors.Gold);
            }
        }
    }
}
