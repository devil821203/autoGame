using Godot;

namespace Cultivation.Presentation;

public partial class LocalSceneViewport : VBoxContainer
{
    private static readonly int[] ZoomLevels = [75, 100, 125, 150, 200, 250];
    private ScrollContainer viewport = null!;
    private OptionButton zoom = null!;
    private Control canvas = null!;
    private Node2D? scene;
    private Vector2 sceneSize;

    public override void _Ready()
    {
        var camera = new HFlowContainer();
        AddChild(camera);
        camera.AddChild(new Label { Text = "場景縮放" });
        zoom = new OptionButton { Name = "CourtyardZoom", TooltipText = "放大後可用場景捲軸平移。" };
        foreach (int level in ZoomLevels) zoom.AddItem($"{level}%");
        camera.AddChild(zoom);
        zoom.ItemSelected += index => ApplyZoom(ZoomLevels[index]);
        var reset = new Button { Name = "CourtyardReset", Text = "重設視野" };
        reset.Pressed += ResetView;
        camera.AddChild(reset);
        viewport = new ScrollContainer { Name = "CourtyardViewport", CustomMinimumSize = new(0, 325),
            SizeFlagsVertical = SizeFlags.ExpandFill };
        AddChild(viewport);
        canvas = new Control { MouseFilter = MouseFilterEnum.Ignore };
        viewport.AddChild(canvas);
        zoom.Select(1);
        Hide();
    }

    public void SetScene(Node2D? next, Vector2 size, bool reset)
    {
        if (scene is not null)
        {
            canvas.RemoveChild(scene);
            scene.QueueFree();
        }
        scene = next;
        if (scene is null)
        {
            Hide();
            return;
        }
        sceneSize = size;
        canvas.AddChild(scene);
        if (reset) ResetView();
        else ApplyZoom(ZoomLevels[zoom.Selected]);
        Show();
    }

    private void ResetView()
    {
        zoom.Select(1);
        ApplyZoom(100);
        viewport.ScrollHorizontal = 0;
        viewport.ScrollVertical = 0;
    }

    private void ApplyZoom(int percent)
    {
        if (scene is null) return;
        float factor = percent / 100f;
        scene.Scale = Vector2.One * factor;
        canvas.CustomMinimumSize = sceneSize * factor;
    }
}
