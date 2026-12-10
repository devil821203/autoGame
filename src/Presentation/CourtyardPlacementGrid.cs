using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class CourtyardPlacementGrid : Control
{
    private const int Pitch=20;
    private LocalConstructionSnapshot? layout;
    private readonly HashSet<LocalCell> occupied=[];
    private readonly HashSet<LocalCell> reserved=[];
    private LocalBlueprint? preview;
    private LocalCell origin;
    private LocalCell? start;
    private LocalCell end;
    public event Action<LocalCell,LocalCell>? Dragged;

    public void Bind(LocalConstructionSnapshot value)
    {
        layout=value;
        occupied.Clear();
        reserved.Clear();
        preview=null;
        start=null;
        origin=new(value.Walkable.Min(c=>c.X),value.Walkable.Min(c=>c.Y));
        CustomMinimumSize=new((value.Walkable.Max(c=>c.X)-origin.X+1)*Pitch,
            (value.Walkable.Max(c=>c.Y)-origin.Y+1)*Pitch);
        QueueRedraw();
    }

    public void UpdateOccupancy(IEnumerable<LocalCell> buildings,IEnumerable<LocalCell> offers)
    {
        if(occupied.SetEquals(buildings) && reserved.SetEquals(offers)) return;
        occupied.Clear();
        occupied.UnionWith(buildings);
        reserved.Clear();
        reserved.UnionWith(offers);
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
            var color=cell==layout.Entrance ? Colors.Gold : occupied.Contains(cell) ? Colors.SlateGray : Colors.DarkSeaGreen;
            if(reserved.Contains(cell)) color=Colors.MediumPurple;
            if(preview?.Footprint.Contains(cell)==true) color=Colors.SkyBlue;
            if(preview?.Entry==cell) color=Colors.Coral;
            if(start is { } first && cell.X>=Math.Min(first.X,end.X) && cell.X<=Math.Max(first.X,end.X) &&
                cell.Y>=Math.Min(first.Y,end.Y) && cell.Y<=Math.Max(first.Y,end.Y)) color=Colors.SkyBlue;
            DrawRect(new Rect2((cell.X-origin.X)*Pitch,(cell.Y-origin.Y)*Pitch,Pitch-1,Pitch-1),color);
        }
    }
}
