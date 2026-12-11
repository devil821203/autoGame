using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

public partial class HexMapCanvas
{
    public bool ShowWeather { get; set; } = true;

    private static float MorningMistStrength(double dayPhase)
    {
        // Fade in and out around dawn using the same day phase as terrain lighting.
        float fade = Mathf.Clamp(1 - Math.Abs((float)dayPhase - 0.23f) / 0.09f, 0, 1);
        return Mathf.SmoothStep(0, 1, fade);
    }

    private void DrawMorningMist(HexTile tile, Vector2 center, float mist, long seconds)
    {
        float density = tile.Terrain == HexTerrain.Lake || tile.Forest ? 1 : 0.55f;
        float phase = Mathf.Tau * ((seconds % 180) / 180f + tile.Coord.Q * 0.17f + tile.Coord.R * 0.11f);
        for (int band = 0; band < 2; band++)
        {
            float shift = Mathf.Sin(phase + band * 2) * 4;
            float height = -8 + band * 16;
            var from = center + new Vector2(shift - 13, height) * zoom;
            var to = center + new Vector2(shift + 13, height) * zoom;
            var tint = new Color(0.76f, 0.86f, 0.87f, mist * density * 0.22f);
            DrawLine(from, to, tint, 4 * zoom, antialiased: true);
            DrawLine(from.Lerp(to, 0.18f), from.Lerp(to, 0.82f), tint, 6 * zoom, antialiased: true);
        }
    }
}
