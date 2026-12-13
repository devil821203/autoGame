using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Cultivation.Domain;

namespace Cultivation.Persistence;

internal static class SaveMigration
{
    internal const int DiscreteSaveVersion = 4;
    internal const int LifecycleSaveVersion = 5;
    internal const int DecisionSaveVersion = 6;
    internal const int ContentSaveVersion = 7;
    internal const int OrderSaveVersion = 8;
    internal const int RegionSaveVersion = 9;
    internal const int ControlSaveVersion = 10;
    internal const int RepairSaveVersion = 11;
    internal const int LifeEventSaveVersion = 23;
    private static readonly JsonSerializerOptions SaveOptions = BuildSaveOptions();

    private static JsonSerializerOptions BuildSaveOptions()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(WorldState))
                info.Properties.Single(p => p.Name == nameof(WorldState.SchemaVersion)).Get = value => WireVersion((WorldState)value);
        });
        return new JsonSerializerOptions { TypeInfoResolver = resolver };
    }

    private static int WireVersion(WorldState world)
    {
        if (world.Time?.DiscreteEvents is null) return world.SchemaVersion;
        if (world.Time.IndependentLifeEvents) return LifeEventSaveVersion;
        if (world.Time.EquipmentRepair is not null) return RepairSaveVersion;
        if (world.Time.PlayerControl is not null) return ControlSaveVersion;
        if (world.HexMap?.Regional is not null) return RegionSaveVersion;
        if (world.Time.MarketOrders is not null) return OrderSaveVersion;
        if (world.Time.Content is not null) return ContentSaveVersion;
        if (world.Time.EventDecisions is not null) return DecisionSaveVersion;
        return world.Time.ActionRuntime is null ? DiscreteSaveVersion : LifecycleSaveVersion;
    }

    internal static void Write(Stream stream, WorldState world) => JsonSerializer.Serialize(stream, world, SaveOptions);

    internal static WorldState Read(string json) => Read(() => JsonNode.Parse(json));

    internal static WorldState ReadUtf8(ReadOnlyMemory<byte> json) => Read(() => JsonNode.Parse(json.Span));

    // The segmented container is written only for current, validated worlds. Decode
    // directly so large arrays do not require a second copy of the complete JSON.
    internal static WorldState ReadSegmented(Stream payload)
    {
        try
        {
            var world = JsonSerializer.Deserialize<WorldState>(payload) ?? throw new InvalidDataException("Empty world.");
            var time = world.Time;
            var events = time?.DiscreteEvents;
            if (time?.Content is null || events is null || time.ActionRuntime is null || time.EventDecisions is null ||
                world.SchemaVersion != WireVersion(world) ||
                (time.IndependentLifeEvents && (time.PlayerControl is null ||
                 !events.IndependentWorldEvents || !time.IndependentScheduledEvents || !time.IndependentRecoveryEvents ||
                 !time.IndependentResourceEvents || !time.IndependentPayrollEvents ||
                 !time.IndependentMissionExpiryEvents || !time.IndependentSocialExpiryEvents)))
                throw new InvalidDataException("SQLite snapshot wire version does not match its world state");
            world.SchemaVersion = WorldState.CurrentSchemaVersion;
            NormalizeItemNames(world);
            return world;
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("存檔JSON損壞或欄位格式不符。", error);
        }
    }

    // Display-only rename. Resource IDs, quantities and historical configuration stay intact.
    private static void NormalizeItemNames(WorldState world)
    {
        for (int i = 0; i < world.Items.Count; i++)
        {
            var item = world.Items[i];
            if (item is { Id: "spirit-stone", Name: "靈石" }) world.Items[i] = item with { Name = "錢財" };
            else if (item is { Id: "beast-hide", Name: "狼皮" }) world.Items[i] = item with { Name = "獸皮" };
        }
    }

    private static WorldState Read(Func<JsonNode?> parse)
    {
        try
        {
            var root = parse() as JsonObject ?? throw new InvalidDataException("存檔根節點必須是物件。");
            if (root["SchemaVersion"] is not JsonValue versionNode || !versionNode.TryGetValue<int>(out int version))
                throw new InvalidDataException("存檔缺少有效的SchemaVersion。");
            if (version is not (1 or 2 or WorldState.CurrentSchemaVersion or DiscreteSaveVersion or LifecycleSaveVersion or
                DecisionSaveVersion or ContentSaveVersion or OrderSaveVersion or RegionSaveVersion or ControlSaveVersion or
                RepairSaveVersion or LifeEventSaveVersion))
                throw new InvalidDataException($"不支援存檔版本 {version}。");
            bool discrete = root["Time"] is JsonObject time && time["DiscreteEvents"] is JsonObject;
            bool lifecycle = root["Time"] is JsonObject lifeTime && lifeTime["ActionRuntime"] is JsonObject;
            bool decisions = root["Time"] is JsonObject decisionTime && decisionTime["EventDecisions"] is JsonObject;
            bool content=root["Time"] is JsonObject contentTime && contentTime["Content"] is JsonObject;
            bool orders=root["Time"] is JsonObject orderTime && orderTime["MarketOrders"] is JsonObject;
            bool regional=root["HexMap"] is JsonObject regionMap&&regionMap["Regional"] is JsonObject;
            bool control=root["Time"] is JsonObject controlTime&&controlTime["PlayerControl"] is JsonObject;
            bool repair=root["Time"] is JsonObject repairTime&&repairTime["EquipmentRepair"] is JsonObject;
            bool lifeEvents=root["Time"] is JsonObject preciseLife&&preciseLife["IndependentLifeEvents"]?.GetValue<bool>()==true;
            if(version==LifeEventSaveVersion){
                if(!lifeEvents||!discrete||!lifecycle||!control||root["Time"]!["DiscreteEvents"]!["IndependentWorldEvents"]?.GetValue<bool>()!=true||root["Time"]!["IndependentScheduledEvents"]?.GetValue<bool>()!=true||root["Time"]!["IndependentRecoveryEvents"]?.GetValue<bool>()!=true||root["Time"]!["IndependentResourceEvents"]?.GetValue<bool>()!=true||root["Time"]!["IndependentPayrollEvents"]?.GetValue<bool>()!=true||root["Time"]!["IndependentMissionExpiryEvents"]?.GetValue<bool>()!=true||root["Time"]!["IndependentSocialExpiryEvents"]?.GetValue<bool>()!=true)throw new InvalidDataException($"格式{LifeEventSaveVersion}需要最新工作／恢復／資源／發薪秒事件模式及共用核心快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(lifeEvents)throw new InvalidDataException($"工作秒事件僅使用最新格式{LifeEventSaveVersion}；不轉換舊檔");
            else if(version==RepairSaveVersion){
                if(!repair||!control||!content||!decisions||!lifecycle||!discrete)throw new InvalidDataException("格式11需要R8修理及R1～R6b快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(repair)throw new InvalidDataException("R8修理必須使用格式11，不遷移舊檔");
            else if(version==ControlSaveVersion)
            {
                if(!control||!content||!decisions||!lifecycle||!discrete)throw new InvalidDataException("格式10需要R6b控制資格及R1～R4快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(control)throw new InvalidDataException("R6b控制資格必須使用格式10，不自動轉換舊檔");
            else if(version==RegionSaveVersion)
            {
                if(!regional||!content||!decisions||!lifecycle||!discrete)throw new InvalidDataException("格式9需要R6a及R1～R4快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(regional)throw new InvalidDataException("R6a區域資料必須使用格式9，不轉換舊檔");
            else if(version==OrderSaveVersion)
            {
                if(!orders||!content||!decisions||!lifecycle||!discrete)throw new InvalidDataException("格式8需要R5及R1～R4快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(orders)throw new InvalidDataException("R5訂單必須使用格式8，不自動轉換舊檔");
            else if(version==ContentSaveVersion)
            {
                if(!discrete||!lifecycle||!decisions||!content)throw new InvalidDataException("格式7需要R1／R2／R3及內容版本快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(content)throw new InvalidDataException("R4內容快照必須使用存檔格式7；不轉換舊檔");
            else if(version==DecisionSaveVersion)
            {
                if(!discrete||!lifecycle||!decisions)throw new InvalidDataException("格式6需要R1／R2／R3快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(decisions)throw new InvalidDataException("R3事件決策必須使用存檔格式6；不轉換舊檔");
            else if (version == LifecycleSaveVersion)
            {
                if(!discrete||!lifecycle)throw new InvalidDataException("格式5需要秒制及行動生命週期快照");
                root["SchemaVersion"]=WorldState.CurrentSchemaVersion;
            }
            else if(lifecycle)throw new InvalidDataException("R2行動生命週期必須使用存檔格式5；不轉換舊檔");
            else if (version == DiscreteSaveVersion)
            {
                if (!discrete) throw new InvalidDataException("秒制存檔缺少DiscreteEvents，不可當作舊模式載入。");
                root["SchemaVersion"] = WorldState.CurrentSchemaVersion;
            }
            else if (discrete) throw new InvalidDataException("秒制事件模式必須使用存檔格式4；不自動轉換舊檔。");
            else if (version == 1)
            {
                // Retain fields present in later schema-1 saves; only fill absent legacy fields.
                if (!root.ContainsKey("DemoMapEnabled")) root["DemoMapEnabled"] = false;
                if (!root.ContainsKey("Notifications")) root["Notifications"] = new JsonArray();
                if (!root.ContainsKey("HerbRegeneration")) root["HerbRegeneration"] = null;
                if (root["Characters"] is JsonArray actors)
                    foreach (var actor in actors.OfType<JsonObject>())
                        if (!actor.ContainsKey("DemoLocationId")) actor["DemoLocationId"] = "town";
                root["SchemaVersion"] = WorldState.CurrentSchemaVersion;
            }
            else if (version == 2) root["SchemaVersion"] = WorldState.CurrentSchemaVersion;
            bool RemovedCountry(JsonNode? kind) => kind is JsonValue value &&
                (value.TryGetValue<int>(out int number) && number == 0 || value.TryGetValue<string>(out string? name) && name == "State");
            if (root["Organizations"] is JsonArray organizations && organizations.OfType<JsonObject>().Any(o => RemovedCountry(o["Kind"])) ||
                root["HexMap"] is JsonObject map &&
                (map["Sites"] is JsonArray sites && sites.OfType<JsonObject>().Any(s => RemovedCountry(s["Kind"])) ||
                 map["Tiles"] is JsonArray tiles && tiles.OfType<JsonObject>().Any(t => t["StateId"] is not null)))
                throw new InvalidDataException("此存檔含已移除的國家組織、國家領地或治所，無法直接載入新版；請建立新情境。原存檔不會被修改。");
            var world = root.Deserialize<WorldState>() ?? throw new InvalidDataException("Empty world.");
            NormalizeItemNames(world);
            return world;
        }
        catch (JsonException error) { throw new InvalidDataException("存檔JSON損壞或欄位格式不符。", error); }
    }
}
