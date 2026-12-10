using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class CourtyardPlacementGrid : Control
{
    private const int Pitch=20;
    private LocalConstructionSnapshot? layout;
    private Dictionary<LocalCell,BuildingStatus?> occupancy=[];
    private Dictionary<LocalCell,BuildingStatus?> nextOccupancy=[];
    private readonly HashSet<LocalCell> reserved=[];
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

    public void UpdateOccupancy(IEnumerable<(LocalCell Cell, BuildingStatus? Status)> buildings,
        IEnumerable<LocalCell> offers, long tick)
    {
        nextOccupancy.Clear();
        bool building = false;
        foreach (var (cell,status) in buildings)
        {
            if (status == BuildingStatus.Cancelled) continue;
            nextOccupancy[cell] = status;
            building |= status == BuildingStatus.Constructing;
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
            bool occupied = occupancy.TryGetValue(cell,out var status);
            var color=cell==layout.Entrance ? Colors.Gold : occupied ? Colors.SlateGray : Colors.DarkSeaGreen;
            if(reserved.Contains(cell)) color=Colors.MediumPurple;
            if(preview?.Footprint.Contains(cell)==true) color=Colors.SkyBlue;
            if(preview?.Entry==cell) color=Colors.Coral;
            if(start is { } first && cell.X>=Math.Min(first.X,end.X) && cell.X<=Math.Max(first.X,end.X) &&
                cell.Y>=Math.Min(first.Y,end.Y) && cell.Y<=Math.Max(first.Y,end.Y)) color=Colors.SkyBlue;
            var corner = new Vector2((cell.X-origin.X)*Pitch,(cell.Y-origin.Y)*Pitch);
            DrawRect(new Rect2(corner, new Vector2(Pitch-1,Pitch-1)),color);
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
