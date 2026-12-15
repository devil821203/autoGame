using Cultivation.Domain;
using Cultivation.Simulation;

internal static class SettlementTests
{
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static WorldState Create()
    {
        var w = HexWorldScenario.Create();
        var site = w.HexMap!.Sites.First(s => s.Kind == SiteKind.Village);
        var plains = w.HexMap.Tiles.First(t => t.Terrain == HexTerrain.Plains && !t.Forest && !t.Mountain);
        w.SettlementBuildingRules = SettlementIntegrity.ReadRules(GameConfiguration.Find());
        w.Settlements.Add(new()
        {
            Id = "settlement-test", SiteId = site.Id, OrganizationId = "sect", Level = 1,
            Happiness = 50, Population = 10, WorkingPopulation = 6, PopulationCapacity = 20,
            Territory = w.HexMap.Tiles.Select(t => t.Coord).ToList(),
            Buildings = [new("farm-test", SettlementBuildingKind.Farm, plains.Coord, 2, 5)]
        });
        return w;
    }
    private static void Reject(WorldState w)
    {
        try { WorldIntegrity.Validate(w); } catch (InvalidDataException) { return; }
        throw new Exception("Invalid settlement was accepted");
    }
    public static IEnumerable<(string Name, Action Body)> Cases => new (string, Action)[]
    {
        ("QT-F03 village sales tax moves actual proceeds to the village without changing old purchase-only snapshots", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("Village sales tax", 73419, role, config);
            var map = world.HexMap!;
            var townHex = map.Regional!.Regions[0].Town;
            var town = world.Settlements.Single(place => map.Sites.Any(site => site.Id == place.SiteId && site.Anchor == townHex));
            int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[actorIndex];
            world.Characters[actorIndex] = actor with { HexPosition = townHex, DemoLocationId = "town" };
            const int quantity = 20;
            world.Ledger.Add(new(world.NextSequence++, 0, "sale-tax-test-stock", "$genesis", actor.Id, "wood", quantity, "Genesis"));
            var offer = new ActionIntent("taxed-sale", actor.Id, town.Id, "wood", quantity, 0, DecisionSource.Player, ActionKind.SettlementSell);
            long gross = quantity * world.SettlementRules!.Prices.Single(item => item.Item == "wood").Buy;
            long expectedTax = gross / 10;
            Check(expectedTax > 0 && SettlementShopTaxes.TradeQuote(world, offer) == (gross, expectedTax),
                "A sale did not use the shop's buying price or published local rate");
            var legacy = WorldCodec.Clone(world);
            legacy.SettlementRules = legacy.SettlementRules! with { ShopTax = legacy.SettlementRules.ShopTax! with { TaxSales = false } };
            Check(SettlementShopTaxes.TradeQuote(WorldCodec.Clone(legacy), offer) is null,
                "A purchase-only snapshot began charging for sales");
            long sellerCash = Inventory.Balance(world, actor.Id, "spirit-stone");
            long villageCash = Inventory.Balance(world, town.OrganizationId, "spirit-stone");
            var engine = new SimulationEngine(world);
            var accepted = engine.ExecutePlayerActivity(offer);
            Check(accepted.Accepted, accepted.Reason);
            for (int step = 0; step < 8 && !engine.Snapshot().Ledger.Any(row => row.ActionId == offer.Id && row.Reason == SettlementShopTaxes.PaymentReason); step++)
                engine.Step();
            var saved = WorldCodec.Clone(engine.Snapshot());
            var savedTown = saved.Settlements.Single(item => item.Id == town.Id);
            var receipt = savedTown.ShopTaxReceipts!.Single(item => item.ActionId == offer.Id);
            Check(receipt.SellerId == actor.Id && receipt.BuyerId == town.OrganizationId && receipt.Tax == expectedTax &&
                Inventory.Balance(saved, actor.Id, "spirit-stone") == sellerCash + gross - expectedTax &&
                Inventory.Balance(saved, town.OrganizationId, "spirit-stone") == villageCash - gross + expectedTax &&
                saved.Ledger.Count(row => row.ActionId == offer.Id && row.From == actor.Id && row.To == town.OrganizationId &&
                    row.Reason == SettlementShopTaxes.PaymentReason && row.Quantity == expectedTax) == 1,
                "The sale changed total cash or remitted tax from the wrong account");
            Check(!new SimulationEngine(saved).ExecutePlayerActivity(offer).Accepted, "The saved sale settled twice");
            savedTown.ShopTaxReceipts!.Clear();
            Reject(saved);
        }),
        ("QT-F03 village purchase tax is paid by the actual buyer and preserves limited local influence relief", () =>
        {
            var config = GameConfiguration.Find();
            var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
            var world = PlayableDemoScenario.Create("村落交易稅", 73419, role, config);
            var map = world.HexMap!;
            var town = world.Settlements.First(place => map.Sites.Any(site => site.Id == place.SiteId && site.Anchor == map.Regional!.Regions[0].Town));
            int actorIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
            var actor = world.Characters[actorIndex];
            world.Characters[actorIndex] = actor with { HexPosition = map.Regional!.Regions[0].Town, DemoLocationId = "town" };
            void Stock(string owner, string item, long quantity) => world.Ledger.Add(new(world.NextSequence++, 0,
                "trade-tax-test-stock", "$genesis", owner, item, quantity, "Genesis"));
            Stock(actor.Id, "spirit-stone", 100);
            Stock(actor.OrganizationId!, "wood", 20);
            Stock(town.OrganizationId, "wood", 20);
            var purchase = new ActionIntent("taxed-purchase", actor.Id, town.Id, "wood", 20, 0, DecisionSource.Player, ActionKind.SettlementBuy);
            Check(SettlementShopTaxes.PurchaseQuote(world, purchase) == (60L, 6L), "The full village tax did not use the actual order subtotal");
            var old = WorldCodec.Clone(world);
            old.SettlementRules = old.SettlementRules! with { ShopTax = null };
            Check(SettlementShopTaxes.PurchaseQuote(old, purchase) is null, "An old save inherited a new purchase tax");
            var support = purchase with { Id = "local-trade-tax-influence", Kind = ActionKind.SupportSettlement, Quantity = 20,
                OrganizationId = actor.OrganizationId };
            town.AutonomousInfluence = 0;
            var engine = new SimulationEngine(world);
            var contribution = engine.ExecutePlayerActivity(support);
            Check(contribution.Accepted, contribution.Reason);
            var before = engine.Snapshot();
            Check(SettlementShopTaxes.PurchaseQuote(before, purchase) == (60L, 3L), "Full influence erased tax or earned no limited relief");
            long buyerCash = Inventory.Balance(before, actor.Id, "spirit-stone");
            long villageCash = Inventory.Balance(before, town.OrganizationId, "spirit-stone");
            var executed = engine.ExecutePlayerActivity(purchase);
            Check(executed.Accepted, executed.Reason);
            for (int step = 0; step < 8 && !engine.Snapshot().Ledger.Any(row => row.ActionId == purchase.Id && row.Reason == SettlementShopTaxes.PaymentReason); step++)
                engine.Step();
            var after = WorldCodec.Deserialize(WorldCodec.Serialize(engine.Snapshot()));
            var receipt = after.Settlements.Single(item => item.Id == town.Id).ShopTaxReceipts!.Single(item => item.ActionId == purchase.Id);
            Check(receipt.Tax == 3 && receipt.Influence == receipt.TotalInfluence &&
                Inventory.Balance(after, actor.Id, "spirit-stone") == buyerCash - 63 &&
                Inventory.Balance(after, town.OrganizationId, "spirit-stone") == villageCash + 63 &&
                after.Ledger.Count(row => row.ActionId == purchase.Id && row.From == actor.Id &&
                    row.To == town.OrganizationId && row.Reason == SettlementShopTaxes.PaymentReason && row.Quantity == 3) == 1,
                "The village tax was destroyed, duplicated or charged to the wrong account");
            var loaded = new SimulationEngine(after);
            Check(!loaded.ExecutePlayerActivity(purchase).Accepted && WorldCodec.Digest(loaded.Snapshot()) == WorldCodec.Digest(after),
                "Renewed a settled tax after loading the save");
            after.Settlements.Single(item => item.Id == town.Id).ShopTaxReceipts!.Clear();
            Reject(after);
        }),
        ("QT-E04 settlement influence uses exact local thresholds and persistent autonomy", () =>
        {
            var world = Create();
            var original = world.Settlements.Single();
            var old = WorldCodec.Deserialize(WorldCodec.Serialize(world)).Settlements.Single();
            var defaultShare = SettlementInfluenceShare.Read(old).Single();
            Check(defaultShare.Fraction == 1 && !defaultShare.MeetsPolicyThreshold && !defaultShare.MeetsControlThreshold,
                "Uninitialized village lost its autonomy");

            original.Influence["sect"] = 80;
            original.AutonomousInfluence = 20;
            var restored = WorldCodec.Deserialize(WorldCodec.Serialize(world));
            var village = restored.Settlements.Single();
            var shares = SettlementInfluenceShare.Read(village).ToArray();
            var sect = shares.Single(share => share.OrganizationId == "sect");
            Check(shares.Sum(share => share.Fraction) == 1 && sect.MeetsPolicyThreshold && !sect.MeetsControlThreshold,
                "Exact 80 percent or persisted autonomy was lost");
            village.AutonomousInfluence++;
            Check(!SettlementInfluenceShare.Read(village).Single(share => share.OrganizationId == "sect").MeetsPolicyThreshold,
                "Below 80 percent reached the policy threshold");
            village.AutonomousInfluence = long.MaxValue;
            village.Influence["sect"] = long.MaxValue;
            Check(SettlementInfluenceShare.Read(village).All(share => share.Fraction == 0.5m),
                "Settlement influence total overflowed");
            village.AutonomousInfluence = 0;
            Check(SettlementInfluenceShare.Read(village).Single(share => share.OrganizationId == "sect").MeetsControlThreshold,
                "Sole contributor missed the 100 percent threshold");
            village.AutonomousInfluence = -1;
            Reject(restored);
        }),
        ("Settlement rules load eight buildings and enforce resource terrain", () =>
        {
            var rules = SettlementIntegrity.ReadRules(GameConfiguration.Find());
            var farm = rules.Single(r => r.Kind == SettlementBuildingKind.Farm);
            var forest = rules.Single(r => r.Kind == SettlementBuildingKind.Forestry);
            var mine = rules.Single(r => r.Kind == SettlementBuildingKind.Mine);
            Check(SettlementPlacement.Allows(farm, new(new(0,0))), "Plains farm rejected");
            Check(!SettlementPlacement.Allows(farm, new(new(0,0), Forest: true)), "Farm allowed in forest");
            Check(SettlementPlacement.Allows(forest, new(new(0,0), Forest: true)), "Forestry rejected");
            Check(!SettlementPlacement.Allows(forest, new(new(0,0))), "Forestry allowed without forest");
            Check(SettlementPlacement.Allows(mine, new(new(0,0), Mountain: true)), "Mountain mine rejected");
            Check(!SettlementPlacement.Allows(mine, new(new(0,0))), "Mine allowed on plains");
            rules.Add(rules[0]);
            try { SettlementIntegrity.ValidateRules(rules); } catch (InvalidDataException) { return; }
            throw new Exception("Duplicate building definition accepted");
        }),
        ("Settlement workforce cannot exceed building caps or available residents", () =>
        {
            var w = Create(); WorldIntegrity.Validate(w);
            var s = w.Settlements[0]; var b = s.Buildings[0];
            s.Buildings[0] = b with { EmployeeCount = b.EmployeeLimit + 1 }; Reject(w);
            s.Buildings[0] = b; s.WorkingPopulation = 1; Reject(w);
            s.WorkingPopulation = 6; s.Population = s.PopulationCapacity + 1; Reject(w);
        }),
        ("Settlement snapshots preserve state and do not create duplicate asset storage", () =>
        {
            var w = Create(); var clone = WorldCodec.Clone(w); WorldIntegrity.Validate(clone);
            Check(WorldCodec.Digest(w) == WorldCodec.Digest(clone), "Settlement round trip changed data");
            Check(Inventory.Balance(w, "sect", "spirit-stone") == Inventory.Balance(clone, "sect", "spirit-stone"), "Ledger changed");
            clone.Settlements[0].Buildings.Clear();
            Check(w.Settlements[0].Buildings.Count == 1, "Settlement snapshot leaked mutation");
            var old = HexWorldScenario.Create(); var loaded = WorldCodec.Deserialize(WorldCodec.Serialize(old));
            Check(loaded.Settlements.Count == 0 && loaded.SettlementBuildingRules is null, "Old world silently enabled settlements");
        }),
        ("Settlement buildings reject forbidden terrain territory and duplicate accounts", () =>
        {
            var w = Create(); var s = w.Settlements[0]; var b = s.Buildings[0];
            s.Buildings[0] = b with { Kind = SettlementBuildingKind.Mine }; Reject(w);
            s.Buildings[0] = b with { Position = new(999,999) }; Reject(w);
            s.Buildings[0] = b; w.Settlements.Add(s); Reject(w);
        })
    };
}
