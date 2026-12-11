using Godot;

namespace Cultivation.Presentation;

internal static class PopupViewportLayout
{
    internal static void LimitToViewport(Window popup)
    {
        popup.AboutToPopup += () =>
            popup.MaxSize = (Vector2I)(popup.GetTree().Root.GetVisibleRect().Size * 0.9f);
    }
}
