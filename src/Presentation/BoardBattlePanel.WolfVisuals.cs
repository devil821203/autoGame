using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

internal enum WolfPose { Idle, Alert, Step, Lunge, Hurt, Down }

public partial class BoardBattlePanel
{
    private const int WolfFrameSize = 128;
    private Texture2D[] wolfFrames = [];
    private readonly Dictionary<string, WolfView> wolfViews = new(StringComparer.Ordinal);
    private int wolfRefresh;

    private sealed record WolfView(Button Cell, int Health, WolfPose Reaction, ulong ReactionUntil, int Refresh);

    private void LoadWolfFrames()
    {
        const string path = "res://assets/monsters/mountain_wolf_combat_atlas_v01.png";
        if (!ResourceLoader.Exists(path)) return;
        var sheet = GD.Load<Texture2D>(path);
        if (sheet is null || sheet.GetWidth() != WolfFrameSize * 3 || sheet.GetHeight() != WolfFrameSize * 2) return;

        wolfFrames = Enum.GetValues<WolfPose>().Select(pose => (Texture2D)new AtlasTexture
        {
            Atlas = sheet, FilterClip = true,
            Region = new Rect2((int)pose % 3 * WolfFrameSize, (int)pose / 3 * WolfFrameSize, WolfFrameSize, WolfFrameSize)
        }).ToArray();
    }

    internal Texture2D WolfFrame(WolfPose pose) => wolfFrames.ElementAtOrDefault((int)pose) ?? wolfIcon;

    private void AnimateWolves()
    {
        if (!IsVisibleInTree() || wolfViews.Count == 0) return;
        ulong now = Time.GetTicksMsec();
        foreach (var view in wolfViews.Values) SetWolfFrame(view, now);
    }

    private void RefreshWolf(Button cell, CharacterState? actor, bool animateRound)
    {
        if (actor is not { MonsterKind: MonsterKind.Wolf })
        {
            cell.Icon = null;
            return;
        }

        var previous = wolfViews.GetValueOrDefault(actor.Id);
        var reaction = previous?.Reaction ?? WolfPose.Idle;
        ulong until = previous?.ReactionUntil ?? 0;
        ulong now = Time.GetTicksMsec();
        if (animateRound && previous is not null)
        {
            if (actor.Health < previous.Health)
            {
                reaction = WolfPose.Hurt;
                until = now + 420;
            }
            else if (previous.Cell != cell)
            {
                reaction = WolfPose.Step;
                until = now + 420;
            }
        }
        var view = new WolfView(cell, actor.Health, reaction, until, wolfRefresh);
        wolfViews[actor.Id] = view;
        SetWolfFrame(view, now);
    }

    private void SetWolfFrame(WolfView view, ulong now)
    {
        var pose = view.Health == 0 ? WolfPose.Down : view.ReactionUntil > now ? view.Reaction :
            now / 500 % 2 == 0 ? WolfPose.Idle : WolfPose.Alert;
        var frame = WolfFrame(pose);
        if (view.Cell.Icon != frame) view.Cell.Icon = frame;
    }
}
