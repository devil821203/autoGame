using Godot;

namespace Cultivation.Presentation;

internal static class PopupViewportLayout
{
    internal static void LimitToViewport(Window popup)
    {
        popup.AboutToPopup += () =>
        {
            var viewport = popup.GetTree().Root.GetVisibleRect().Size;
            var maximum = (Vector2I)(viewport * 0.9f);
            int titleHeight = popup.GetThemeConstant("title_height");
            // Centering accounts for the content rectangle, so keep its top clear of the title bar.
            maximum.Y = Math.Max(1, Math.Min(maximum.Y, (int)viewport.Y - 2 * titleHeight));
            popup.MaxSize = maximum;
        };
    }
}
