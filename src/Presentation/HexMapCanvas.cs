using Cultivation.Domain;
using Cultivation.Simulation;
using Godot;

namespace Cultivation.Presentation;

public partial class HexMapCanvas : Control
{
    private readonly Font drawFont = PresentationFonts.Create();
    private Texture2D? wolfIcon;
    private readonly Dictionary<HexCoord, bool> monsterMarkers = [];
    private readonly HashSet<HexCoord> cityMarkers = [];
    private readonly HashSet<HexCoord> regionalResourceMarkers = [];
    private ILookup<HexCoord, HexBuilding>? buildingMarkers;
    public event Action<HexCoord>? Selected;
    private WorldState? world;
    private Dictionary<HexCoord, HexTile> tilesByCell = [];
    private readonly Dictionary<HexCoord, FreshWaterLevel> freshWaterLevels = new();
    private HexCoord? selected;
    private float zoom = 1;
    private Vector2 pan = new(55, 45);
    private bool dragging;
    private const float Radius = 26;
    private AnimatedSprite2D? playerAvatar;
    private (string Id, string BaseId, int Version, IReadOnlyList<string> Parts)? attemptedAppearance;
    internal string AvatarAppearance { get; init; } = DemoAppearanceCatalog.DefaultId;
    private HexCoord walkFrom;
    private HexCoord walkTo;
    private float walkFraction=1;
    private float walkDuration;
    private bool avatarPositionValid;
    private bool worldPaused;
    private string avatarActivity = "";
    private long avatarEventBoundary;
    private bool mealPending;
    private float mealSeconds;
    private string? settledWorkPose;
    private float settledWorkSeconds;

    private bool ShowingSettledWork => settledWorkSeconds > 0 && avatarActivity.Length == 0 &&
        walkFraction >= 1 && IsVisibleInTree();

    internal void ShowSettledWork(string pose)
    {
        if (avatarActivity.Length > 0) return;
        settledWorkPose = pose;
        settledWorkSeconds = .55f;
        if (ShowingSettledWork && avatarPositionValid) ShowStationaryPose();
    }

    internal void ClearSettledWork(bool refreshPose = true)
    {
        if (settledWorkPose is null) return;
        settledWorkPose = null;
        settledWorkSeconds = 0;
        if (refreshPose && avatarPositionValid && walkFraction >= 1) ShowStationaryPose();
    }

    public void SetWorldPaused(bool paused)
    {
        if (worldPaused == paused) return;
        worldPaused = paused;
        if (playerAvatar is not { Visible: true, SpriteFrames: not null } avatar || !avatarPositionValid) return;
        if (ShowingSettledWork)
        {
            ShowStationaryPose();
            return;
        }
        if (paused)
        {
            avatar.Pause();
            SetProcess(false);
        }
        else
        {
            avatar.Play(avatar.Animation);
            SetProcess(walkFraction < 1 || mealSeconds > 0);
        }
    }

    public void ResetAvatarPosition()
    {
        avatarPositionValid = false;
        mealPending = false;
        mealSeconds = 0;
        ClearSettledWork(refreshPose: false);
        SetProcess(false);
    }
    public bool FollowPlayer { get; set; } = true;
    private bool PlayerMap => GetParent() is HexMapPanel { ObservationOnly: true };
    private int SightRadius => PlayerMap ? HexMapPanel.NormalSightRadius : 1;
    public IReadOnlySet<HexCoord>? KnownCells { get; set; }
    public bool ShowControl { get; set; } = true;
    public Dictionary<HexCoord, string> SettlementInfluence { get; } = new();
    public bool ShowInfluence { get; set; } = true;
    public bool ShowTerrain { get; set; } = true;
    public bool ShowResources { get; set; } = true;
    public bool ShowSpiritField { get; set; }
    public bool ShowFreshWater { get; set; }
    public bool ShowMonsters { get; set; } = true;
    public bool ShowRoutes { get; set; } = true;
    private bool IsKnown(HexCoord cell) => KnownCells?.Contains(cell) ?? true;
    internal IReadOnlySet<HexCoord> MapBookmarks { get; set; } = new HashSet<HexCoord>();
    public void CenterOn(HexCoord coord){pan+=Size/2-Center(coord);QueueRedraw();}
    public Vector2 PlayerScreenPosition => world?.HexMap is { } map ? Center(HexNavigation.Position(map,
        world.Characters.Single(c => c.Id == world.ControlledCharacterId))) : Vector2.Zero;
    private void Follow()
    {
        if (!FollowPlayer || world?.HexMap is not { } map) return;
        var point = HexNavigation.Position(map, world.Characters.Single(c => c.Id == world.ControlledCharacterId));
        pan += Size / 2 - Center(point);
    }
    public override void _Ready()
    {
        CustomMinimumSize = GetParent() is HexMapPanel { ObservationOnly: true } ? new(0, 315) : new(850, 430);
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Stop;
        VisibilityChanged += () =>
        {
            if (settledWorkPose is not null && avatarPositionValid && walkFraction >= 1) ShowStationaryPose();
        };
        wolfIcon = GD.Load<Texture2D>("res://assets/monsters/mountain_wolf_v01.png");
        SetProcess(false);
    }

    private void UpdateAvatar(WorldState snapshot)
    {
        if(snapshot.HexMap?.Regional?.Frontier is null)
        {
            if(playerAvatar is not null) playerAvatar.Hide();
            SetProcess(false);
            return;
        }
        var actor = snapshot.Characters.Single(c => c.Id == snapshot.ControlledCharacterId);
        string appearance = actor.DemoAppearanceId ?? AvatarAppearance;
        var saved = actor.DemoAppearanceParts;
        var legacyVariant = saved is null ? DemoAppearanceCatalog.Variant(appearance) : null;
        string baseAppearance = saved?.BaseAppearanceId ?? legacyVariant?.BaseAppearanceId ?? appearance;
        int version = saved?.Version ?? legacyVariant?.Version ?? 0;
        IReadOnlyList<string> parts = saved is not null ? saved.PartIds : legacyVariant?.PartIds ?? [];
        if (attemptedAppearance is not { } attempted || attempted.Id != appearance ||
            attempted.BaseId != baseAppearance || attempted.Version != version || !attempted.Parts.SequenceEqual(parts))
        {
            attemptedAppearance = (appearance, baseAppearance, version, parts);
            if (playerAvatar is { } oldAvatar)
            {
                RemoveChild(oldAvatar);
                oldAvatar.QueueFree();
                playerAvatar = null;
            }
            ResetAvatarPosition();
            const string controllerPath = "res://ArtDemo/FourWayAvatar.gd";
            var controller = ResourceLoader.Exists(controllerPath) ? GD.Load<GDScript>(controllerPath) : null;
            if (controller is null || !controller.CanInstantiate())
            {
                GD.PushWarning($"地圖角色動畫控制器無法載入，改用待機標記：{controllerPath}");
                return;
            }
            var sprite = controller.New().As<AnimatedSprite2D>();
            sprite.Name = "WorldPlayerAvatar";
            AddChild(sprite);
            if (!sprite.Call("configure_appearance", baseAppearance, new Godot.Collections.Array<string>(parts)).AsBool())
            {
                RemoveChild(sprite);
                sprite.QueueFree();
                GD.PushWarning($"地圖角色動畫無法載入，改用待機標記：{appearance}");
                return;
            }
            playerAvatar = sprite;
        }
        if (playerAvatar?.SpriteFrames is null) return;
        playerAvatar.Show();
        var next=HexNavigation.Position(snapshot.HexMap,actor);
        bool sameActor = SameAvatarWorld(snapshot);
        avatarPositionValid = true;
        if(sameActor && next==walkTo) return;
        walkFrom=walkTo;
        walkTo=next;
        if(sameActor && walkFrom.DistanceTo(next)==1)
        {
            playerAvatar.Call("update_motion",(Center(next)-Center(walkFrom)).Normalized()*Radius,false);
            if (worldPaused)
            {
                // A manual step has already moved the actor while the clock is paused.
                playerAvatar.Call("update_motion",Vector2.Zero,false);
                walkFraction = 1;
                SetProcess(false);
            }
            else
            {
                walkDuration=playerAvatar.SpriteFrames.GetFrameCount(playerAvatar.Animation)/
                    (float)playerAvatar.SpriteFrames.GetAnimationSpeed(playerAvatar.Animation);
                walkFraction=0;
                SetProcess(true);
            }
        }
        else
        {
            if (sameActor) playerAvatar.Call("update_motion", Vector2.Zero, false);
            else playerAvatar.Call("reset_facing");
            walkFraction=1;
            SetProcess(false);
        }
        if (worldPaused) playerAvatar.Pause();
    }

    public override void _Process(double delta)
    {
        if (!avatarPositionValid) return;
        if (ShowingSettledWork)
        {
            settledWorkSeconds = Math.Max(0, settledWorkSeconds - (float)delta);
            if (settledWorkSeconds == 0) ClearSettledWork();
        }
        if (worldPaused) return;
        if (walkFraction < 1)
        {
            walkFraction = Math.Min(1, walkFraction + (float)delta / walkDuration);
            PositionAvatar();
            if (walkFraction >= 1) ShowStationaryPose();
        }
        else if (mealSeconds > 0)
        {
            mealSeconds = Math.Max(0, mealSeconds - (float)delta);
            if (mealSeconds == 0) ShowStationaryPose();
        }
        SetProcess(walkFraction < 1 || mealSeconds > 0 || ShowingSettledWork);
    }

    private bool SameAvatarWorld(WorldState snapshot) =>
        avatarPositionValid && world?.HexMap?.Regional?.Frontier is not null &&
        world.HexMap.Regional.Seed == snapshot.HexMap?.Regional?.Seed &&
        world.ControlledCharacterId == snapshot.ControlledCharacterId &&
        snapshot.Time?.DiscreteEvents?.WorldTime >= world.Time?.DiscreteEvents?.WorldTime &&
        snapshot.NextSequence >= avatarEventBoundary;

    private void ShowStationaryPose()
    {
        if (mealPending)
        {
            mealPending = false;
            if (avatarActivity.Length == 0) mealSeconds = .45f;
        }
        bool completion = ShowingSettledWork;
        string pose = avatarActivity.Length > 0 ? avatarActivity : completion ? settledWorkPose! : mealSeconds > 0 ? "eat" : "";
        // Settlement feedback uses presentation time while the world clock is paused.
        playerAvatar!.Call("update_activity", pose, worldPaused && !completion);
        SetProcess(completion || !worldPaused && mealSeconds > 0);
    }

    private void PositionAvatar()
    {
        if(playerAvatar is not {Visible:true} sprite || sprite.SpriteFrames is null) return;
        sprite.Position=Center(walkFrom).Lerp(Center(walkTo),walkFraction);
        sprite.Scale=Vector2.One*(2*Radius*zoom/sprite.Get("cell_size").AsInt32());
    }
    private Vector2 Center(HexCoord c) => new Vector2(Mathf.Sqrt(3) * Radius * (c.Q + c.R / 2f), Radius * 1.5f * c.R) * zoom + pan;
    private static readonly Vector2[] CornerOffsets = Enumerable.Range(0, 6)
        .Select(i => Vector2.FromAngle(Mathf.DegToRad(60 * i - 30)) * Radius).ToArray();
    private readonly Vector2[] polygon = new Vector2[6];
    private readonly Vector2[] outline = new Vector2[7];

    private Vector2[] SetPolygon(Vector2 center)
    {
        for (int i = 0; i < CornerOffsets.Length; i++)
            outline[i] = polygon[i] = center + CornerOffsets[i] * zoom;
        outline[6] = polygon[0];
        return polygon;
    }
    public void Refresh(WorldState snapshot, HexCoord? selection)
    {
        var previousMap = world?.HexMap;
        var map = snapshot.HexMap;
        if (!ReferenceEquals(previousMap, map))
        {
            if (map is null || previousMap is null || !SameTiles(previousMap.Tiles, map.Tiles))
                tilesByCell = map?.Tiles.ToDictionary(tile => tile.Coord) ?? [];
            freshWaterLevels.Clear();
        }
        monsterMarkers.Clear();
        cityMarkers.Clear();
        regionalResourceMarkers.Clear();
        if (map is not null)
        {
            foreach (var site in map.Sites)
                if (site.Kind == SiteKind.City) cityMarkers.Add(site.Anchor);
            if (map.Regional is { } topology)
                foreach (var region in topology.Regions) regionalResourceMarkers.Add(region.Resource);
        }
        buildingMarkers = map?.Buildings.Where(building => building.Status != BuildingStatus.Cancelled).ToLookup(building => building.Coord);
        if (snapshot.HexMap?.Ecology is { } ecology)
        {
            foreach (var group in ecology.Populations)
                if (group.Count > 0) RecordMonster(group.Cell, group.Species);
            foreach (var elite in ecology.Individuals)
                if (elite.Health > 0) RecordMonster(elite.Cell, elite.Species);
        }
        bool sameAvatar = SameAvatarWorld(snapshot);
        if (!sameAvatar)
        {
            mealPending = false;
            mealSeconds = 0;
            ClearSettledWork(refreshPose: false);
        }
        else
        {
            for (int index = snapshot.Events.Count - 1; index >= 0 && snapshot.Events[index].Sequence >= avatarEventBoundary; index--)
            {
                var item = snapshot.Events[index];
                if (item.Kind != "TravelRationConsumed" || item.Detail != snapshot.ControlledCharacterId) continue;
                mealPending = true;
                break;
            }
        }
        UpdateAvatar(snapshot);
        avatarEventBoundary = snapshot.NextSequence;
        if (playerAvatar is { Visible: true, SpriteFrames: not null })
        {
            var actor = snapshot.Characters.Single(character => character.Id == snapshot.ControlledCharacterId);
            avatarActivity = ActivePose(snapshot, actor);
            if (avatarActivity.Length > 0) ClearSettledWork(refreshPose: false);
            if (walkFraction >= 1) ShowStationaryPose();
        }
        world = snapshot;
        selected = selection;
        Follow();
        PositionAvatar();
        QueueRedraw();
    }

    private static bool SameTiles(List<HexTile> before, List<HexTile> after)
    {
        if (before.Count != after.Count) return false;
        // WorldCodec clones the list but preserves its immutable tiles.
        for (int index = 0; index < before.Count; index++)
            if (!ReferenceEquals(before[index], after[index])) return false;
        return true;
    }

    private static string ActivePose(WorldState snapshot, CharacterState actor)
    {
        if (actor.Health <= 0) return "";
        if (actor.Stamina is { Resting: true } || snapshot.Time?.ApRestingActors.Contains(actor.Id) == true) return "rest";
        if (snapshot.MortalTrainingWork.Any(training => training.Intent.ActorId == actor.Id)) return "cultivate";
        if (snapshot.Time?.Deferred.Any(task => task.Intent.ActorId == actor.Id && task.Intent.Kind == ActionKind.DeliverMission) == true)
            return "carry";
        if (snapshot.LifeSystem is { } life &&
            life.Work.FirstOrDefault(task => task.Intent.ActorId == actor.Id && task.Intent.Kind == ActionKind.CraftLifeItem) is { } craft)
            return life.Recipes.FirstOrDefault(recipe => recipe.Id == craft.Intent.ResourceId)?.Skill switch
            {
                LifeSkillKind.Pharmacy => "pharmacy",
                LifeSkillKind.Smithing => "smith",
                _ => ""
            };
        var work = snapshot.Scheduled.FirstOrDefault(task => task.Intent.ActorId == actor.Id)?.Intent.Kind;
        return work switch
        {
            ActionKind.ConstructBuilding => "build",
            ActionKind.Gather or ActionKind.SectGather or ActionKind.GatherWildFood => "gather",
            ActionKind.Cultivate or ActionKind.StudyWithMentor => "cultivate",
            _ => ""
        };
    }

    private void RecordMonster(HexCoord cell, string species) =>
        monsterMarkers[cell] = species == "wolf" || monsterMarkers.GetValueOrDefault(cell);

    private IEnumerable<HexTile> TilesInRect(Vector2 from, Vector2 to)
    {
        float radius = Radius * zoom;
        float columnWidth = Mathf.Sqrt(3) * radius;
        int firstRow = Mathf.CeilToInt((from.Y - pan.Y - radius) / (1.5f * radius));
        int lastRow = Mathf.FloorToInt((to.Y - pan.Y + radius) / (1.5f * radius));
        for (int r = firstRow; r <= lastRow; r++)
        {
            float offset = r / 2f;
            int firstColumn = Mathf.CeilToInt((from.X - pan.X) / columnWidth - offset - .5f);
            int lastColumn = Mathf.FloorToInt((to.X - pan.X) / columnWidth - offset + .5f);
            for (int q = firstColumn; q <= lastColumn; q++)
                if (tilesByCell.TryGetValue(new(q,r),out var tile)) yield return tile;
        }
    }
    public override void _GuiInput(InputEvent input)
    {
        if (input is InputEventMouseButton button)
        {
            if (button.ButtonIndex == MouseButton.Middle) { dragging = button.Pressed; AcceptEvent(); }
            if (button.Pressed && button.ButtonIndex is MouseButton.WheelUp or MouseButton.WheelDown)
            {
                float next = Mathf.Clamp(zoom * (button.ButtonIndex == MouseButton.WheelUp ? 1.15f : 1 / 1.15f), .6f, 2.2f);
                pan = button.Position - (button.Position - pan) * next / zoom; zoom = next; Follow(); QueueRedraw(); AcceptEvent();
            }
            if (button.Pressed && button.ButtonIndex == MouseButton.Left && world?.HexMap is not null)
            {
                var tile = TilesInRect(button.Position,button.Position).FirstOrDefault(t =>
                    Geometry2D.IsPointInPolygon(button.Position, SetPolygon(Center(t.Coord))));
                if (tile is not null) Selected?.Invoke(tile.Coord); AcceptEvent();
            }
        }
        if (input is InputEventMouseMotion motion && dragging && !FollowPlayer) { pan += motion.Relative; QueueRedraw(); AcceptEvent(); }
    }
    private static Color TerrainColor(HexTile tile, Color daylight)
    {
        var color = tile.Terrain == HexTerrain.Ocean ? new Color("2d5387") : tile.Mountain ? new Color("747e83") : tile.Terrain == HexTerrain.Lake ? new Color("407db2") :
            tile.Terrain == HexTerrain.Desert ? new Color("c1a86b") : tile.Forest ? new Color("315e43") : new Color("809a59");
        return color * daylight;
    }

    private static double? DayPhase(WorldState world)
    {
        if (world.Time?.DiscreteEvents is not { } clock || world.Time.ActionDriven?.MinutesPerDay is not > 0)
            return null;
        long daySeconds = world.Time.ActionDriven.MinutesPerDay.Value * 60L;
        return (double)(clock.WorldTime % daySeconds) / daySeconds;
    }

    private static Color TerrainDaylight(double? dayPhase)
    {
        if (dayPhase is not { } phase) return Colors.White;
        float sunlight = (float)(0.5 - 0.5 * Math.Cos(phase * 2 * Math.PI));
        return new Color(0.55f,0.64f,0.82f).Lerp(Colors.White,sunlight);
    }

    private void DrawLakeRipples(HexCoord cell, Vector2 center, long seconds, Color daylight)
    {
        // Offset adjacent lakes so each ripple keeps its phase while the camera pans.
        float phase = Mathf.Tau * ((seconds % 37) / 37f + cell.Q * .13f + cell.R * .21f);
        var tint = new Color("9cd0e1") * daylight;
        for (int row = 0; row < 2; row++)
        {
            float offset = Mathf.Sin(phase + row * 2) * 4;
            var start = center + new Vector2(-9 + offset, -8 + row * 16) * zoom;
            DrawLine(start, start + new Vector2(6, -1) * zoom, tint, zoom, true);
            DrawLine(start + new Vector2(6, -1) * zoom, start + new Vector2(13, 0) * zoom, tint, zoom, true);
        }
    }

    private void DrawForest(HexCoord cell, Vector2 center, long seconds, Color daylight)
    {
        float phase = Mathf.Tau * ((seconds % 43) / 43f + cell.Q * .17f + cell.R * .09f);
        for (int tree = 0; tree < 2; tree++)
        {
            var root = center + new Vector2(-11 + 18 * tree, -3 - 3 * tree) * zoom;
            var crown = root + new Vector2(2 * Mathf.Sin(phase + tree), -5) * zoom;
            DrawLine(root, crown, new Color("775e40") * daylight, 2 * zoom, true);
            DrawCircle(crown, 4 * zoom, new Color("477953") * daylight);
            DrawCircle(crown + new Vector2(-1, -1) * zoom, 2 * zoom, new Color("77a365") * daylight);
        }
    }

    public override void _Draw()
    {
        Follow();
        DrawRect(new(Vector2.Zero, Size), new Color("182625"));
        if (world?.HexMap is not { } map) { Text(new(20, 40), "請建立「六角世界／領地測試」情境", Colors.White); return; }
        var player = world.Characters.Single(c => c.Id == world.ControlledCharacterId);
        var position = HexNavigation.Position(map, player);
        var dayPhase = DayPhase(world);
        var daylight = TerrainDaylight(dayPhase);
        bool playerMap = PlayerMap;
        bool intelligenceView = playerMap && KnownCells is not null && world.ExplorationIntelligence is not null;
        var sites = playerMap && !intelligenceView ? map.Sites.ToLookup(site => site.Anchor) : null;
        var visiblePlaces = new List<(Vector2 Position, SiteKind Kind, string Name)>();
        float mist = ShowWeather && dayPhase is { } progress ? MorningMistStrength(progress) : 0;
        foreach (var currentTile in TilesInRect(Vector2.Zero,Size))
        {
            var geography = intelligenceView ? ExplorationIntelligence.Known(world, player.Id, currentTile.Coord,
                IntelligenceField.Geography)?.Geography : null;
            var tile = geography is null ? currentTile : currentTile with { Terrain = geography.Terrain,
                Mountain = geography.Mountain, Forest = geography.Forest, Settlement = null, PlaceId = null, LocalOrganizationId = null };
            var p = Center(tile.Coord);
            SetPolygon(p);
            bool inSight = KnownCells is null || position.DistanceTo(tile.Coord) <= SightRadius;
            var color = !IsKnown(tile.Coord) ? new Color("27302e") : !inSight && !intelligenceView || !ShowTerrain ? new Color("53605c") :
                TerrainColor(tile,daylight);
            int? spiritLevel = null;
            if (ShowSpiritField && IsKnown(tile.Coord))
            {
                if (!intelligenceView && inSight) spiritLevel = DemoSpiritField.At(world, tile.Coord)?.EffectiveLevel;
                else if (intelligenceView && ExplorationIntelligence.Known(world, player.Id, tile.Coord, IntelligenceField.Spirit)
                             is { } spirit && !ExplorationIntelligence.IsStale(world, spirit))
                    spiritLevel = spirit.Amount;
            }
            if (spiritLevel is > 0 && map.DemoSpiritField is { } field)
            {
                float intensity = Mathf.Clamp((float)spiritLevel.Value / field.Rules.VeinGrade, 0, 1);
                color = color.Lerp(new Color("65e5bb"), 0.10f + 0.28f * intensity);
            }
            DrawColoredPolygon(polygon, color);
            DrawPolyline(outline, new Color("293e37"), 1, true);
            if (selected == tile.Coord && !playerMap) DrawPolyline(outline, Colors.Gold, 3, true);
            if (selected == tile.Coord && playerMap) DrawPolyline(outline, new Color("#e5ac63"), 2, true);
            if (MapBookmarks.Contains(tile.Coord) && IsKnown(tile.Coord))
            {
                var pin = p + new Vector2(-13, -10) * zoom;
                DrawCircle(pin, 5 * zoom, new Color("123a36"));
                DrawCircle(pin, 3 * zoom, new Color("8dedce"));
            }
            if (!IsKnown(tile.Coord) || !inSight && !intelligenceView)
            {
                if (playerMap && selected == tile.Coord) DrawPolyline(outline, new Color("#e5ac63"), 2, true);
                continue;
            }
            if (mist > 0) DrawMorningMist(tile, p, mist, world.Time!.DiscreteEvents!.WorldTime);
            if (ShowTerrain && tile.Terrain == HexTerrain.Lake && world.Time?.DiscreteEvents is { } lakeClock)
                DrawLakeRipples(tile.Coord, p, lakeClock.WorldTime, daylight);
            else if (ShowTerrain && tile.Forest && world.Time?.DiscreteEvents is { } forestClock)
                DrawForest(tile.Coord, p, forestClock.WorldTime, daylight);
            if (!intelligenceView && ShowTerrain && map.Regional?.Frontier?.Rules.Rivers is not null)
                foreach (var next in tile.Coord.Neighbors())
                {
                    if (!IsKnown(next) || KnownCells is not null && position.DistanceTo(next) > SightRadius ||
                        !tilesByCell.ContainsKey(next) || !RegionGeometry.HasRiverEdge(map,tile.Coord,next)) continue;
                    var offset = Center(next) - p;
                    var middle = p + offset / 2;
                    var tangent = offset.Orthogonal().Normalized() * Radius * zoom / 2;
                    DrawLine(middle - tangent,middle + tangent,new Color("63b6d2"),3 * zoom,true);
                }
            if (!intelligenceView && ShowRoutes && RegionGeometry.HasRoad(map,tile))
                foreach (var next in tile.Coord.Neighbors())
                {
                    if (!IsKnown(next) || KnownCells is not null && position.DistanceTo(next) > SightRadius ||
                        !tilesByCell.TryGetValue(next,out var adjacent) ||
                        !RegionGeometry.HasRoad(map,adjacent) || !RegionGeometry.Allows(map,tile.Coord,next)) continue;
                    DrawLine(p,(p + Center(next)) / 2,new Color("bbac87"),2 * zoom,true);
                }
            if (intelligenceView && ShowRoutes && geography is { HasRoad: true })
                DrawLine(p - new Vector2(6, 2) * zoom, p + new Vector2(6, 2) * zoom, new Color("bbac87"), 2 * zoom, true);
            if (!intelligenceView && ShowInfluence && SettlementInfluence.ContainsKey(tile.Coord))
                DrawCircle(p + new Vector2(-12, 11) * zoom, 4 * zoom, Colors.Violet);
            if (!intelligenceView && ShowControl && tile.LocalOrganizationId is not null)
            {
                var border = tile.LocalOrganizationId switch
                {
                    "sect" => playerMap ? new Color("#86dfdc") : Colors.Cyan,
                    "gang" => playerMap ? new Color("#c3a4f4") : Colors.Orange,
                    _ => Colors.IndianRed
                };
                DrawPolyline(polygon.Select(v => p + (v - p) * .83f).Append(p + (polygon[0] - p) * .83f).ToArray(), border, 2, true);
            }
            string icon = !ShowTerrain ? "" : tile.Terrain == HexTerrain.Ocean ? "海" : tile.Mountain ? "山" : tile.Terrain == HexTerrain.Lake ? "水" : tile.Forest ? "林" : "";
            if (tile.Settlement is not null) icon = tile.PlaceId == "sect" ? "宗" : tile.PlaceId == "town" ? "鎮" : "村";
            if (cityMarkers.Contains(tile.Coord)) icon = "城";
            if (tile.PlaceId is "alchemy" or "dungeon") icon = tile.PlaceId == "alchemy" ? "丹" : "險";
            if (ShowResources && (tile.PlaceId == "grove" || regionalResourceMarkers.Contains(tile.Coord)))
                icon = "藥";
            if (sites is not null || intelligenceView)
            {
                string terrain = tile.Terrain switch
                {
                    HexTerrain.Ocean => "海", HexTerrain.Lake => "水", HexTerrain.Desert => "砂",
                    _ when tile.Mountain => "山", _ when tile.Forest => "林", _ => "草"
                };
                if (zoom >= .65f) Text(p + new Vector2(-15, 12) * zoom, terrain, new Color("#eef0c4"));
                if (geography is { SiteKind: { } kind, SiteName: { } name }) visiblePlaces.Add((p, kind, name));
                else if (sites is not null && HexMapPanel.PrimaryPlace(sites[tile.Coord]) is { } site) visiblePlaces.Add((p, site.Kind, site.Name));
                bool resourceKnown = intelligenceView ? ExplorationIntelligence.Known(world, player.Id, tile.Coord, IntelligenceField.Food)
                    is { Amount: > 0 } resource && !ExplorationIntelligence.IsStale(world, resource) :
                    tile.PlaceId == "grove" || regionalResourceMarkers.Contains(tile.Coord);
                if (ShowResources && resourceKnown)
                    DrawCircle(p + new Vector2(11, 10) * zoom, 3 * zoom, new Color("#b8d67f"));
                if (ShowResources && intelligenceView &&
                    ExplorationIntelligence.Known(world, player.Id, tile.Coord, IntelligenceField.Herbs) is { Amount: > 0 } herbs &&
                    !ExplorationIntelligence.IsStale(world, herbs))
                    DrawCircle(p + new Vector2(17, 10) * zoom, 3 * zoom, new Color("#75d8bf"));
            }
            else if (icon.Length > 0) Text(p + new Vector2(-8, 5), icon, Colors.White);
            if (!intelligenceView && ShowFreshWater)
            {
                if (!freshWaterLevels.TryGetValue(tile.Coord, out var water))
                    freshWaterLevels[tile.Coord] = water = FreshWater.At(map, tile.Coord);
                var badgeColor = water switch
                {
                    FreshWaterLevel.Abundant => new Color("77d9f2"),
                    FreshWaterLevel.Ordinary => new Color("a39ce9"),
                    _ => new Color("9d897b")
                };
                var badge = p + new Vector2(14, 13) * zoom;
                DrawCircle(badge, 5 * zoom, new Color("263937"));
                DrawCircle(badge, 3 * zoom, badgeColor);
            }
            if (!intelligenceView)
                foreach (var b in buildingMarkers![tile.Coord])
                    DrawRect(new(p + new Vector2(7, -17) * zoom, new Vector2(9, 9) * zoom), b.Status == BuildingStatus.Complete ? Colors.White : Colors.Yellow);
        }
        foreach (var (point, kind, name) in visiblePlaces)
        {
            Vector2 marker = point + new Vector2(0, -13) * zoom;
            DrawCircle(marker, 9 * zoom, new Color("#17312a"));
            Text(marker + new Vector2(-7, 5) * zoom, SiteCourtyard.KindName(kind)[..1], new Color("#ffd895"));
            if (zoom >= .85f) Text(marker + new Vector2(12, 4) * zoom, name, Colors.White);
        }
        if (ShowMonsters && intelligenceView)
        {
            foreach (var observation in ExplorationIntelligence.Known(world, player.Id, IntelligenceField.Wildlife))
                if (observation.Amount is > 0 && IsKnown(observation.Cell) && !ExplorationIntelligence.IsStale(world, observation))
                    DrawMonster(observation.Wolves is > 0, Center(observation.Cell));
        }
        else if (ShowMonsters)
            foreach (var (cell, wolfPresent) in monsterMarkers)
                if (IsKnown(cell) && (KnownCells is null || position.DistanceTo(cell) <= SightRadius))
                    DrawMonster(wolfPresent, Center(cell));
        var trip = map.Journeys.SingleOrDefault(t => t.ActorId == player.Id);
        if (ShowRoutes && trip is not null)
        {
            var points = new[] { position }.Concat(trip.Remaining.TakeWhile(IsKnown)).Select(Center).ToArray();
            if (points.Length > 1) DrawPolyline(points, playerMap ? new Color("#76c5eb") : Colors.Gold, 3, true);
        }
        if (!intelligenceView && ShowRoutes && map.Regional is { } topology)
            foreach (var route in topology.Routes.Where(r => IsKnown(r.From) && IsKnown(r.To) &&
                (KnownCells is null || position.DistanceTo(r.From) <= SightRadius && position.DistanceTo(r.To) <= SightRadius)))
                DrawLine(Center(route.From), Center(route.To), route.Open ? Colors.Gold : Colors.Red, 4, true);
        if (world.MortalTrainingWork.Any(work => work.Intent.ActorId == player.Id))
        {
            var feet = Center(position);
            DrawArc(feet, 15 * zoom, 0, Mathf.Tau, 36, new Color("74e2da99"), 3 * zoom, true);
        }
        if (playerMap) DrawArc(Center(position), 14 * zoom, 0, Mathf.Tau, 28, new Color("#83dcb4"), 2, true);
        if (WorkProgress(world, player.Id) is { } work)
        {
            var bar = new Rect2(Center(position) + new Vector2(-13, 17) * zoom, new Vector2(26, 4) * zoom);
            DrawRect(bar.Grow(zoom), new Color("25332e"));
            DrawRect(bar, new Color("51665b"));
            if (work.Fraction > 0) DrawRect(new Rect2(bar.Position, new Vector2(bar.Size.X * work.Fraction, bar.Size.Y)),
                work.Crafting ? new Color("efbf73") : new Color("c9e79b"));
        }
        if(playerAvatar is {Visible:true,SpriteFrames:not null}) PositionAvatar();
        else DrawCircle(Center(position) + new Vector2(-10, -9), 6 * zoom, Colors.Gold);
        if (player.Health > 0 && (player.Stamina?.Resting == true || world.Time?.ApRestingActors.Contains(player.Id) == true))
        {
            bool unconscious = player.Stamina?.Unconscious == true;
            Text(Center(position) + new Vector2(-16, -54 * zoom), unconscious ? "昏厥" : "休息",
                unconscious ? new Color("ffc29b") : new Color("b9caff"));
        }
    }
    private void DrawMonster(bool wolfPresent, Vector2 center)
    {
        if (wolfPresent && wolfIcon is { } texture)
            DrawTextureRect(texture, new Rect2(center + new Vector2(1, -22) * zoom, new Vector2(25, 25) * zoom), false);
        else Text(center + new Vector2(6, 15), "獸", Colors.Salmon);
    }

    private static (float Fraction, bool Crafting)? WorkProgress(WorldState world, string actorId)
    {
        if (world.Time is not { } time) return null;
        var craft = world.LifeSystem?.Work.FirstOrDefault(work => work.Intent.ActorId == actorId &&
            work.Intent.Kind == ActionKind.CraftLifeItem);
        var gather = craft is null ? world.Scheduled.FirstOrDefault(work => work.Intent.ActorId == actorId &&
            work.Intent.Kind is ActionKind.Gather or ActionKind.SectGather) : null;
        if (craft is null && gather is null) return null;
        string id = craft?.Intent.Id ?? gather!.Intent.Id;
        long dueTick = craft?.DueTick ?? gather!.DueTick;
        long? dueAtSeconds = craft is not null ? craft.DueAtSeconds : gather!.DueAtSeconds;

        long started, due, now;
        if (time.DiscreteEvents is { } clock)
        {
            long step = Cultivation.Simulation.DiscreteTime.SecondsPerStep(world);
            now = clock.WorldTime;
            due = dueAtSeconds ?? checked(dueTick * step);
            if (time.ActionRuntime?.Actions.GetValueOrDefault(id) is { } action)
                started = action.StartedAt;
            else if (time.Charges.FindLast(charge => charge.ActionId == id) is { } legacy)
                started = checked(legacy.Tick * step);
            else return null;
        }
        else
        {
            if (time.Charges.FindLast(charge => charge.ActionId == id) is not { } charge) return null;
            started = charge.Tick;
            due = dueTick;
            now = world.Clock.Tick;
        }
        return due > started ? ((float)Math.Clamp((now - started) / (double)(due - started), 0, 1), craft is not null) : null;
    }
    private void Text(Vector2 position, string text, Color color) => DrawString(drawFont, position, text, fontSize: 16, modulate: color);
}
