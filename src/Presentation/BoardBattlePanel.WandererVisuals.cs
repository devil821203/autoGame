using Cultivation.Domain;
using Godot;

namespace Cultivation.Presentation;

internal enum WandererBattlePose { Strike, Cast, Hurt, Down }

public partial class BoardBattlePanel
{
    private const int WandererFrameSize = 128;
    private const int WandererFrameColumns = 4;
    private Texture2D[] wandererFrames = [];
    private readonly Dictionary<string, Texture2D?> battlePortraits = new(StringComparer.Ordinal);
    private WandererBattleView? wandererView;

    private sealed record WandererBattleView(Button Cell, string AppearanceId, WandererBattlePose? Pose, ulong Until);

    private void LoadWandererFrames()
    {
        const string atlasPath = "res://assets/characters/animations/wanderer_battle_poses_placeholder_v01.png";
        if (!ResourceLoader.Exists(atlasPath, "Texture2D")) return;
        var sheet = GD.Load<Texture2D>(atlasPath);
        if (sheet is null || sheet.GetWidth() != WandererFrameColumns * WandererFrameSize || sheet.GetHeight() != 2 * WandererFrameSize)
            return;
        wandererFrames = Enumerable.Range(0, WandererFrameColumns * 2).Select(index => (Texture2D)new AtlasTexture
        {
            Atlas = sheet, FilterClip = true,
            Region = new Rect2(index % WandererFrameColumns * WandererFrameSize, index / WandererFrameColumns * WandererFrameSize,
                WandererFrameSize, WandererFrameSize)
        }).ToArray();
    }

    internal Texture2D? WandererFrame(string appearance, WandererBattlePose pose)
    {
        int row = DemoAppearanceCatalog.BaseId(appearance) switch { "wanderer_male" => 0, "wanderer_female" => 1, _ => -1 };
        return row < 0 ? null : wandererFrames.ElementAtOrDefault(row * WandererFrameColumns + (int)pose);
    }

    private WandererBattlePose? ResolvedWandererAction(WorldState world, BoardBattle battle, string actor)
    {
        WandererBattlePose? result = null;
        for (int i = world.Events.Count - 1; i >= 0 && world.Events[i].Sequence >= displayedEventBoundary; i--)
        {
            var item = world.Events[i];
            if (item.ActionId != battle.Id) continue;
            if (item.Kind is "BoardEarthStepUsed" or "BoardReinforced" or "BoardWaterPushed" &&
                item.Detail.StartsWith(actor + "|", StringComparison.Ordinal))
                return WandererBattlePose.Cast;
            if (item.Kind == "BoardChannelAttack" && item.Detail.Split('|') is [_, var channel, var caster, ..] &&
                caster == actor && channel is "Spell" or "Spirit")
                return WandererBattlePose.Cast;
            if (item.Kind == "BoardAttackMissed" && item.Detail.StartsWith(actor + "->", StringComparison.Ordinal))
            {
                if (item.Detail.EndsWith(":Spell", StringComparison.Ordinal) || item.Detail.EndsWith(":Spirit", StringComparison.Ordinal))
                    return WandererBattlePose.Cast;
                result = WandererBattlePose.Strike;
            }
            if (item.Kind == "BoardAttacked" && item.Detail.StartsWith(actor + "->", StringComparison.Ordinal) ||
                item.Kind == "BoardTechniqueUsed" && item.Detail.StartsWith(actor + "|", StringComparison.Ordinal))
                result = WandererBattlePose.Strike;
        }
        return result;
    }

    private void RefreshWanderer(Button cell, CharacterState? actor, string controlledId, WandererBattlePose? action, bool newRound)
    {
        if (actor is not { DemoRole: not null } || actor.Id != controlledId)
        {
            cell.Icon = (actor?.DemoAppearanceParts?.BaseAppearanceId ?? actor?.DemoAppearanceId) is { } npcAppearance
                ? BattlePortrait(npcAppearance) : null;
            return;
        }

        string appearance = actor.DemoAppearanceParts?.BaseAppearanceId ?? actor.DemoAppearanceId ?? DemoAppearanceCatalog.DefaultId;
        ulong now = Time.GetTicksMsec();
        bool wasHit = newRound && displayedHealth.TryGetValue(actor.Id, out int lastHealth) && lastHealth > actor.Health;
        var next = actor.Health == 0 ? WandererBattlePose.Down : action ?? (wasHit ? WandererBattlePose.Hurt : null);
        var previous = wandererView is { Pose: not WandererBattlePose.Down } prior && prior.AppearanceId == appearance
            ? prior : null;
        var view = new WandererBattleView(cell, appearance, next ?? previous?.Pose,
            next == WandererBattlePose.Down ? ulong.MaxValue : next is not null ? now + 420 : previous?.Until ?? 0);
        wandererView = view;
        SetWandererFrame(view, now);
    }

    private void AnimateWanderer()
    {
        if (IsVisibleInTree() && wandererView is { } view)
            SetWandererFrame(view, Time.GetTicksMsec());
    }

    private void SetWandererFrame(WandererBattleView view, ulong now)
    {
        var reaction = view.Until > now && view.Pose is { } pose ? WandererFrame(view.AppearanceId, pose) : null;
        var frame = reaction ?? BattlePortrait(view.AppearanceId);
        if (view.Cell.Icon != frame) view.Cell.Icon = frame;
    }

    private Texture2D? BattlePortrait(string appearance)
    {
        if (!battlePortraits.TryGetValue(appearance, out var portrait))
            battlePortraits[appearance] = portrait = DemoAppearanceCatalog.Portrait(appearance);
        return portrait;
    }
}
