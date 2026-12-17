using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class PlayableDemoScenario
{
    public const string RolesPath = "characters/playable-demo-roles.json";

    public static WorldState Create(string name, ulong? seed, DemoStartingRole role, GameConfiguration? configuration = null,
        string? appearanceId = null)
        => CreateWorld(name, seed, role, configuration ?? GameConfiguration.Find(), null, appearanceId);

    public static WorldState CreatePerformanceFixture(ulong seed, DemoStartingRole role, int residents)
    {
        if (residents is not (500 or 1000)) throw new ArgumentOutOfRangeException(nameof(residents));
        return CreateWorld("效能量測", seed, role, GameConfiguration.Find(), residents, null);
    }

    public static WorldState CreateSoakBaseline(ulong seed, DemoStartingRole role, GameConfiguration configuration) =>
        CreateWorld("長期觀察", seed, role, configuration, 500, null);

    public static void EnableEssence(WorldState world, GameConfiguration configuration, bool oldSave = false)
    {
        if (world is not { LifeSystem: { } life, Time: { DemoEssence: null } time }) return;
        var rules = configuration.Read<DemoEssenceRules>(DemoEssenceRules.ConfigurationPath);
        var cooking = configuration.Read<DemoCookingSetup>(DemoCookingSetup.ConfigurationPath);
        if (cooking.Recipe.Skill != LifeSkillKind.Cooking || cooking.Recipe.Output != cooking.Item.Id ||
            cooking.Price.Item != cooking.Item.Id || cooking.Price.Buy <= 0 || cooking.Price.Sell < cooking.Price.Buy)
            throw new InvalidDataException($"{DemoCookingSetup.ConfigurationPath}: 料理配方與交易品項不符。");
        var products = cooking.Products.Prepend(new(cooking.Item, cooking.Price));
        foreach (var product in products)
        {
            if (product.Item.Id != product.Price.Item || product.Price.Buy <= 0 || product.Price.Sell < product.Price.Buy)
                throw new InvalidDataException($"{DemoCookingSetup.ConfigurationPath}: 料理交易品項不符。");
            world.Items.Add(product.Item);
            world.SettlementRules?.Prices.Add(product.Price);
        }
        life.Recipes.Add(cooking.Recipe);
        if (cooking.ShopRecipe is { Skill: LifeSkillKind.Cooking, Slot: null } staple &&
            cooking.Products.Any(product => product.Item.Id == staple.Output))
            life.Recipes.Add(staple with { CookForShop = true });
        time.DemoEssence = oldSave ? rules with { Initial = 0 } : rules;
        time.DemoEssence.Validate(world);
        if (!oldSave && rules.InitialSettlementFood > 0)
            foreach (var settlement in world.Settlements)
                world.Ledger.Add(new(world.NextSequence++, 0, settlement.Id + ":opening-food", "$genesis",
                    settlement.OrganizationId, "food", rules.InitialSettlementFood, "Genesis"));
        if (!oldSave && rules.CooksPerTown > 0 && world.HexMap?.Regional is { } regional)
        {
            const string residentPrefix = "demo-resident:";
            int profiledResidents = checked(regional.Regions.Count *
                configuration.Read<PopulationSetup>("characters/playable-demo-population.json").TownHouseholds.Length);
            foreach (var town in regional.Regions.Select(region => region.Town))
                for (int hired = 0; hired < rules.CooksPerTown; hired++)
                {
                    int index = world.Characters.FindIndex(actor => actor.HexPosition == town &&
                        actor is { TestProfession: TestProfession.None, OrganizationId: null, Hostile: false, LifeSkills: not null } &&
                        actor.Id.StartsWith(residentPrefix, StringComparison.Ordinal) &&
                        int.TryParse(actor.Id.AsSpan(residentPrefix.Length), out int residentNumber) && residentNumber >= profiledResidents);
                    if (index < 0) break;
                    var cook = world.Characters[index] with { TestProfession = TestProfession.Cook };
                    world.Characters[index] = cook;
                    if (rules.CookWorkingCapital > 0)
                        world.Ledger.Add(new(world.NextSequence++, 0, $"cook-capital:{cook.Id}", "$genesis",
                            cook.Id, "spirit-stone", rules.CookWorkingCapital, "Genesis"));
                }
        }
    }

    private static WorldState CreateWorld(string name, ulong? seed, DemoStartingRole role, GameConfiguration config,
        int? performanceResidents, string? appearanceId)
    {
        if (role.PriorityFocus is { } focus) AutonomousPriority.ValidateFocus(focus);
        var rules = config.Read<RegionalGenerationRules>("world/playable-demo-regions.json");
        var world = RegionalWorldScenario.Create(name, seed, config, rules, enableTestProcurement:false);
        var settlementCenters = world.HexMap!.Sites
            .Where(site => site.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City).ToArray();
        for (int i = 0; i < settlementCenters.Length; i++)
            if (!SceneSites.AllowsIndependentCenter(settlementCenters[i].Anchor,
                settlementCenters.Take(i).Select(other => other.Anchor)))
                throw new InvalidDataException($"world/playable-demo-regions.json: HomeSiteOverrides places '{settlementCenters[i].Id}' too close to another settlement");
        world.SocialRules = world.SocialRules! with
        {
            MemberWelfareItems = config.Read<string[]>("organizations/playable-demo-member-welfare.json"),
            RelationshipDetails = config.Read<DemoRelationshipRules>(DemoRelationshipRules.ConfigurationPath),
            NonAggressionDays = config.Read<int>(NonAggressionPacts.ConfigurationPath),
            AutonomousNonAggression = true,
            MemberTreatment = config.Read<OrganizationMemberTreatmentRules>(OrganizationMemberTreatmentRules.ConfigurationPath)
        };
        world.DemoCreeds = config.Read<OrganizationCreedCatalog>(OrganizationCreedCatalog.ConfigurationPath);
        world.DemoCreeds.Validate();
        world.DemoAttributes = config.Read<DemoAttributeRules>(DemoAttributeRules.ConfigurationPath);
        world.MindsetRules = world.MindsetRules! with
        {
            DemoDynamics = config.Read<DemoMindsetDynamics>(DemoMindsetDynamics.ConfigurationPath)
        };
        var topology = world.HexMap!.Regional!;
        world.HexMap.DemoRegionalReputation = new()
        {
            Rules = config.Read<DemoRegionalReputationRules>(DemoRegionalReputationRules.ConfigurationPath)
        };
        string curveName = config.Read<string>(DemoExperienceCurve.SelectionPath);
        var curves = config.Read<DemoExperienceCurve[]>(DemoExperienceCurve.ConfigurationPath);
        var curve = curves.Where(candidate => candidate.Name == curveName).ToArray();
        if (curve.Length != 1)
            throw new InvalidDataException($"{DemoExperienceCurve.SelectionPath}: expected a unique configured curve name");
        world.MortalTrainingRules = world.MortalTrainingRules! with { ExperienceCurve = curve[0] };
        world.CombatRules = world.CombatRules! with
        {
            PhysicalDefenseScale = config.Read<int>("combat/playable-demo-physical-defense.json"),
            DemoChannels = config.Read<DemoCombatChannelRules>(DemoCombatChannelRules.ConfigurationPath)
        };
        world.HexMap.DemoWildlifeDanger = config.Read<DemoWildlifeDangerRules>(DemoWildlifeDangerRules.ConfigurationPath);
        world.HexMap.DemoWildHunting = new() { Rules = config.Read<DemoWildHuntingRules>(DemoWildHuntingRules.ConfigurationPath) };
        var demoMarket = world.Time!.MarketOrders!;
        demoMarket.Settings = demoMarket.Settings with { Rules = demoMarket.Settings.Rules with
        {
            DemoSurplusBidRatio = config.Read<decimal>("economy/playable-demo-surplus-bid-ratio.json"),
            DemoMarketSurveyBatches = config.Read<int>("economy/playable-demo-market-survey-batches.json"),
            DemoCrossRegionQuoteTicks = config.Read<int>("economy/playable-demo-cross-region-surplus.json"),
            DemoMedicineOfferReserve = config.Read<int>("economy/playable-demo-medicine-offer-reserve.json"),
            DemoMedicineOfferIntervalDays = config.Read<int>("economy/playable-demo-medicine-offer-interval.json"),
            DemoPatientPurchaseHealth = config.Read<int>("economy/playable-demo-patient-purchase-health.json"),
            DemoMedicineReprice = config.Read<bool>("economy/playable-demo-medicine-reprice.json"),
            DemoOrdinaryHerbHaul = config.Read<bool>("economy/playable-demo-ordinary-herb-haul.json"),
            DemoContinueTradeAfterSavings = config.Read<bool>("economy/playable-demo-continue-trade-after-savings.json"),
            DemoSectHerbSales = config.Read<bool>("economy/playable-demo-sect-herb-sales.json"),
            DemoSectHerbMarketVisits = config.Read<bool>("economy/playable-demo-sect-herb-market-visits.json"),
            DemoSectHerbReplenishmentBatch = config.Read<int>("economy/playable-demo-sect-herb-replenishment-batch.json"),
            DemoPharmacistSurplusListings = config.Read<bool>("economy/playable-demo-pharmacist-surplus-listings.json")
        }};
        topology.Frontier = new() { Rules = config.Read<FrontierRules>(RegionalFrontierGeneration.RulesPath) };
        RegionalFrontierGeneration.Validate(topology);
        var spiritual = config.Read<DemoSpiritFieldRules>(DemoSpiritFieldRules.ConfigurationPath);
        var ground = world.HexMap.Tiles.ToDictionary(tile => tile.Coord);
        world.HexMap.DemoSpiritField = new()
        {
            Rules = spiritual,
            Veins = topology.Regions.Select(region =>
            {
                var center = world.HexMap.Tiles.Where(tile => tile.Mountain && !HexNavigation.IsWater(tile) &&
                        tile.PlaceId is null && RegionGeometry.At(world.HexMap, tile.Coord)?.Id == region.Id &&
                        tile.Coord.Neighbors().Any(cell => ground.TryGetValue(cell, out var neighbor) &&
                            HexNavigation.Passable(neighbor) && neighbor.PlaceId is null && RegionGeometry.At(world.HexMap, cell)?.Id == region.Id))
                    .MinBy(tile => (tile.Coord.DistanceTo(region.Resource), tile.Coord.Q, tile.Coord.R));
                return new SpiritVein(center?.Coord ?? region.Resource, spiritual.VeinGrade);
            }).ToArray()
        };
        world.HexMap.DemoSpiritGenerator = new() { Rules = config.Read<DemoSpiritGeneratorRules>(DemoSpiritGeneratorRules.ConfigurationPath) };
        world.HexMap.BuildingDefinitions.Add(config.Read<BuildingDefinition>(DemoSpiritGeneratorRules.BuildingPath));
        HexRiverGeneration.EnableFresh(world.HexMap);
        PopulateWolfDen(world,config);
        PopulateRegions(world, config, performanceResidents, role);
        PopulateSettlements(world,config);
        DemoFrontierCommerceActions.EnableFresh(world, config);
        OrganizationLaborActions.EnableFresh(world, config, finitePopulation: true);
        DemoVillageRecruitment.EnableFresh(world, config);
        world.HexMap.TravelLoadRules = config.Read<DemoTravelLoadRules>(DemoTravelLoadRules.ConfigurationPath);
        DemoStoragePouchActions.EnableFresh(world, config);
        world.Time.TravelRations = new() { Rules = config.Read<DemoTravelRationRules>(DemoTravelRationRules.ConfigurationPath) };
        EnableEssence(world, config);
        var forage = config.Read<DemoForageRules>(DemoForageRules.ConfigurationPath);
        world.HexMap.DemoForage = new() { Rules = forage };
        world.Time.Costs[ActionKind.GatherWildFood] = forage.ActionPoints;
        world.LifeSystem!.Recipes.Add(config.Read<LifeRecipe>("life/playable-demo-refine-iron.json"));
        LifeActions.EnableExceptionalOintment(world, config);
        LifeActions.EnableGradedOintments(world, config);
        LifeActions.EnableHeavySword(world, config);
        LifeActions.EnableRestorativeMedicines(world, config);
        int medicineSlots = config.Read<int>(LifeSystemState.MedicineShortcutConfiguration);
        if (medicineSlots is < 1 or > LifeSystemState.MaximumMedicineShortcutSlots)
            throw new InvalidDataException($"{LifeSystemState.MedicineShortcutConfiguration}: invalid medicine shortcut capacity");
        world.LifeSystem.MedicineShortcutSlots = medicineSlots;
        world.LifeSystem.EnableEquipmentSwap = true;
        DemoInjuries.EnableFresh(world, config);
        demoMarket.Settings.BasePrices.TryAdd("mineral", world.SettlementRules!.Prices.Single(price => price.Item == "mineral").Sell);
        world.HexMap.BuildingDefinitions.Add(config.Read<BuildingDefinition>("buildings/playable-demo-quarry.json"));
        DemoAttachedVillages.EnableFresh(world, config);
        DemoCropActions.EnableFresh(world, config);
        DemoClinicActions.EnableFresh(world, config);
        int playerIndex = world.Characters.FindIndex(actor => actor.Id == world.ControlledCharacterId);
        var player = world.Characters[playerIndex];
        var organizationId = player.OrganizationId;
        if (role.Position != OrganizationPosition.Leader && organizationId is not null)
        {
            int organizationIndex = world.Organizations.FindIndex(org => org.Id == organizationId && org.LeaderId == player.Id);
            int successorIndex = world.Characters.FindIndex(actor => actor.Id != player.Id &&
                actor.OrganizationId == organizationId && !actor.Hostile);
            if (organizationIndex < 0 || successorIndex < 0)
                throw new InvalidDataException("Demo starting sect has no eligible leader.");
            var successor = world.Characters[successorIndex];
            world.Organizations[organizationIndex] = world.Organizations[organizationIndex] with { LeaderId = successor.Id };
            world.Characters[successorIndex] = successor with { Position = OrganizationPosition.Leader };
        }

        world.Characters[playerIndex] = player with
        {
            DemoRole = role,
            DemoAppearanceId = appearanceId,
            ConfiguredBoardTechniques = [],
            Aspiration = role.Aspiration,
            TestProfession = role.Profession,
            Position = role.Position,
            OrganizationId = role.Position == OrganizationPosition.None ? null : organizationId,
            DemoLocationId = role.Position == OrganizationPosition.None ? player.DemoLocationId : "sect",
            HexPosition = role.Position == OrganizationPosition.None ? player.HexPosition : HexNavigation.Resolve(world.HexMap!, "sect")
        };

        var crystal = config.Read<CurrencyDefinition>("items/playable-demo-spirit-stone.json");
        if (crystal is not { Kind: CurrencyKind.SpiritStone, Enabled: true } ||
            string.IsNullOrWhiteSpace(crystal.ResourceId) || string.IsNullOrWhiteSpace(crystal.Name) ||
            world.Items.Any(item => item.Id == crystal.ResourceId))
            throw new InvalidDataException("items/playable-demo-spirit-stone.json: invalid classification, name or resource ID");
        world.Currencies = world.Currencies!.Select(currency => currency.Kind == crystal.Kind ? crystal : currency).ToList();
        world.Items.Add(new(crystal.ResourceId,crystal.Name,"貨幣"));
        DemoSpiritDeposits.EnableFresh(world, config.Read<DemoSpiritDepositRules>(DemoSpiritDepositRules.ConfigurationPath));
        if (role.Stock is not null)
        {
            foreach (var (item, amount) in role.Stock)
            {
                if (amount <= 0 || !world.Items.Any(definition => definition.Id == item))
                    throw new InvalidDataException($"{RolesPath}: invalid starting stock {role.Id}/{item}");
                world.Ledger.Add(new(world.NextSequence++, 0, $"demo-role:{role.Id}:{item}",
                    "$genesis", player.Id, item, amount, "Genesis"));
            }
        }
        if (role.Id == "disciple")
            PublishStarterMission(world, organizationId!,config);
        if (role.Id == "physician")
        {
            const string path = "characters/playable-demo-patient.json";
            var setup = config.Read<StartingPatient>(path);
            int index = world.Characters.FindIndex(actor => actor.Id == setup.ActorId && actor.Id != player.Id &&
                !actor.Hostile && actor.MonsterKind == MonsterKind.None);
            if (index < 0 || setup.Health is <= 0 or >= 100)
                throw new InvalidDataException($"{path}: invalid ActorId or Health");
            world.Characters[index] = world.Characters[index] with
            {
                Health = setup.Health, RegionId = player.RegionId,
                DemoLocationId = player.DemoLocationId, HexPosition = player.HexPosition
            };
            EventDecisions.Request(world, setup.ActorId, DecisionTrigger.StateChanged);
        }
        DemoBreakthroughActions.EnableFresh(world, config);
        ConfigureCourtyard(world, config);
        world.DemoNpcAppearancePool = config.Read<string[]>(DemoNpcAppearance.ConfigurationPath);
        world.DemoAppearanceVariants = config.Read<DemoAppearanceVariant[]>(DemoNpcAppearance.VariantConfigurationPath);
        for (int index = 0; index < world.Characters.Count; index++)
        {
            var actor = world.Characters[index];
            if (actor.MonsterKind == MonsterKind.None)
                world.Characters[index] = DemoNpcAppearance.WithAppearance(world, actor,
                    actor.Id == world.ControlledCharacterId ? appearanceId : DemoNpcAppearance.Select(world, actor.Id));
        }
        WorldIntegrity.Validate(world);
        return world;
    }

    private sealed record CourtyardRules(int Radius);

    private static void ConfigureCourtyard(WorldState world, GameConfiguration config)
    {
        const string path="buildings/playable-demo-courtyard.json";
        int radius=config.Read<CourtyardRules>(path).Radius;
        if(radius is <1 or >32) throw new InvalidDataException($"{path}: Radius must be 1 through 32");
        world.HexMap!.DemoCourtyardRadius = radius;
        if (SceneSites.PlayerManagedSite(world) is { } site)
            SimulationEngine.PrepareCourtyard(world, site);
    }
    private sealed record StartingPatient(string ActorId, int Health);

    private sealed record StartingDen(string Location,int Health,int Attack,int Defense,long Herbs,string ManualSkill);

    private static void PopulateWolfDen(WorldState world,GameConfiguration config)
    {
        const string path = "combat/playable-demo-den.json";
        var rules = config.Read<StartingDen>(path);
        var map = world.HexMap!;
        if (rules.Location != "dungeon" || HexNavigation.Resolve(map,rules.Location) is not { } cell ||
            rules.Health is < 1 or > 100 || rules.Attack < 0 || rules.Defense < 0 || rules.Herbs < 0)
            throw new InvalidDataException($"{path}: invalid Location, Health, Attack, Defense or Herbs");
        var pack = new MonsterPopulation("demo:dungeon:wolves","wolf",cell,1,1);
        var wolf = new CharacterState("demo:dungeon:wolf","秘境灰狼")
        {
            Hostile = true, MonsterKind = MonsterKind.Wolf, Health = rules.Health,
            BaseAttack = rules.Attack, BaseDefense = rules.Defense,
            DemoLocationId = rules.Location, HexPosition = cell, RegionId = RegionGeometry.At(map,cell)!.Id,
            Mindset = world.MindsetRules?.Initial, Stamina = world.StaminaRules is { } stamina ? new(stamina.Maximum) : null
        };
        world.Characters.Add(wolf);
        map.Ecology = new HexEcology([pack],[]).Snapshot();
        map.EcologyCombatants = new(StringComparer.Ordinal) { [wolf.Id] = pack.Id };
        var nodes = new HexWorldNodes(map.NodeHistory ?? []);
        if (!nodes.EstablishDen(world,pack,"demo:dungeon:den","demo:dungeon:den-founded"))
            throw new InvalidDataException($"{path}: cannot establish den at Location");
        map.NodeHistory = nodes.Snapshot();
        const string account = "demo:dungeon:den";
        world.Organizations.Add(new(account,"秘境資源",RegionId:wolf.RegionId));
        var skill=world.Methods!.Catalog.Methods.SelectMany(m=>m.Skills).SingleOrDefault(s=>s.Id==rules.ManualSkill)
            ?? throw new InvalidDataException($"{path}: unknown ManualSkill");
        string manual=MethodTraining.ManualId(skill.Id);
        world.Items.Add(new(manual,skill.Name+"秘籍","功法典籍"));
        world.Ledger.Add(new(world.NextSequence++,0,"demo:den:manual","$genesis",account,manual,1,"Genesis"));
        if (rules.Herbs > 0)
            world.Ledger.Add(new(world.NextSequence++,0,"demo:den:herbs","$genesis",account,"herb",rules.Herbs,"Genesis"));
    }

    private sealed record TownHousehold(string RoleId, Dictionary<string,long> Stock);
    private sealed record PopulationSetup(int NpcCount, TownHousehold[] TownHouseholds);

    private static void PopulateSettlements(WorldState world,GameConfiguration config)
    {
        var map = world.HexMap!;
        var rules = config.Read<SettlementRuntimeRules>("settlements/runtime.json");
        SettlementEconomyIntegrity.ValidateRules(rules);
        world.SettlementRules = rules with { BarterEnabled = config.Read<bool>("settlements/playable-demo-barter.json"),
            ShopTax = config.Read<SettlementShopTaxRules>(SettlementShopTaxRules.ConfigurationPath),
            RankProgression = config.Read<DemoSettlementRankRules>(DemoSettlementRankRules.ConfigurationPath) };
        var daily = config.Read<SettlementDailyEconomyRules>("settlements/daily-economy.json");
        world.SettlementDailyEconomy = daily with
        {
            Ages = config.Read<SettlementAgeRules>(SettlementDemographics.RulesPath),
            Income = config.Read<PopulationIncomeRules>(SettlementPopulationIncome.RulesPath),
            FarmWater = config.Read<SettlementFarmWaterRules>(SettlementFarmWaterRules.ConfigurationPath),
            Mines = config.Read<SettlementMineRules>(SettlementMineRules.ConfigurationPath),
            Maintenance = config.Read<SettlementMaintenanceRules>(SettlementMaintenanceRules.ConfigurationPath),
            Happiness = config.Read<SettlementHappinessRules>(SettlementHappinessRules.ConfigurationPath),
            PopulationGrowth = daily.PopulationGrowth! with
            {
                Water = config.Read<SettlementPopulationWaterRules>(SettlementPopulationWaterRules.ConfigurationPath)
            }
        };
        world.SettlementBuildingRules = SettlementIntegrity.ReadRules(config);
        world.SettlementConstructionRules = config.Read<List<SettlementConstructionRule>>("settlements/construction.json");
        world.OrganizationSiteRules = config.Read<OrganizationSiteRules>("settlements/organization-sites.json");
        world.SettlementTaxRules = config.Read<SettlementTaxRules>("settlements/taxes.json");
        foreach (var item in config.Read<List<ItemDefinition>>("settlements/items.json"))
            if (!world.Items.Any(existing => existing.Id == item.Id)) world.Items.Add(item);
        world.SettlementMigrations = [];
        var claimed = map.Sites.Select(site => site.Anchor).ToHashSet();
        foreach (var site in map.Sites.Where(s => s.Kind is SiteKind.Village or SiteKind.Town or SiteKind.City))
        {
            var region = RegionGeometry.At(map,site.Anchor)!;
            string treasury = site.Id + ":treasury", residents = site.Id + ":residents";
            world.Organizations.Add(new(treasury,site.Name+"公庫",RegionId:region.Id));
            world.Organizations.Add(new(residents,site.Name+"居民",RegionId:region.Id));
            var settlement = new SettlementState
            {
                Id=site.Id,SiteId=site.Id,OrganizationId=treasury,ResidentsAccountId=residents,
                Level=rules.InitialLevel,Population=rules.InitialPopulation,WorkingPopulation=rules.InitialPopulation,
                Happiness=rules.InitialHappiness,PopulationCapacity=rules.HallCapacity,Territory=[site.Anchor],
                GrowthProgress=world.SettlementDailyEconomy.PopulationGrowth?.InitialValue??0,PopulationIncome=[],
                Buildings=[new("hall",SettlementBuildingKind.TownHall,site.Anchor,0,0)]
            };
            SettlementDemographics.Initialize(settlement,world.SettlementDailyEconomy.Ages!);
            int remaining = settlement.WorkingPopulation;
            foreach (var kind in new[]{SettlementBuildingKind.Farm,SettlementBuildingKind.Forestry})
            {
                var requirement = world.SettlementBuildingRules.Single(r => r.Kind == kind);
                var tile = map.Tiles.Where(t => !claimed.Contains(t.Coord) && t.PlaceId is null &&
                    t.LocalOrganizationId is null && RegionGeometry.At(map,t.Coord)?.Id == region.Id &&
                    SettlementPlacement.Allows(requirement,t)).MinBy(t => (site.Anchor.DistanceTo(t.Coord),t.Coord.Q,t.Coord.R));
                if (tile is null) continue;
                claimed.Add(tile.Coord);
                settlement.Territory.Add(tile.Coord);
                int workers = Math.Min(remaining,rules.EmployeeLimit);
                settlement.Buildings.Add(new(kind.ToString(),kind,tile.Coord,workers,rules.EmployeeLimit));
                remaining -= workers;
            }
            int shopWorkers = Math.Min(remaining, rules.EmployeeLimit);
            settlement.Buildings.Add(new("shop", SettlementBuildingKind.Shop, site.Anchor, shopWorkers, rules.EmployeeLimit));
            if (world.SettlementDailyEconomy.Mines is { } mines && region.Id == map.Regional!.Regions[0].Id && site.Anchor == region.Town)
            {
                var requirement = world.SettlementBuildingRules.Single(rule => rule.Kind == SettlementBuildingKind.Mine);
                var mountain = map.Tiles.Where(tile => !claimed.Contains(tile.Coord) && tile.PlaceId is null &&
                    tile.LocalOrganizationId is null && RegionGeometry.At(map, tile.Coord)?.Id == region.Id &&
                    SettlementPlacement.Allows(requirement, tile))
                    .MinBy(tile => (site.Anchor.DistanceTo(tile.Coord), tile.Coord.Q, tile.Coord.R));
                if (mountain is not null)
                {
                    claimed.Add(mountain.Coord);
                    settlement.Territory.Add(mountain.Coord);
                    settlement.Buildings.Add(new("mine", SettlementBuildingKind.Mine, mountain.Coord,
                        Math.Min(remaining - shopWorkers, mines.InitialWorkers), mines.InitialWorkers) { OreRemaining = mines.OrePerDeposit });
                }
            }
            world.Settlements.Add(settlement);
            if (rules.InitialStones > 0)
                world.Ledger.Add(new(world.NextSequence++,0,site.Id+":founding","$genesis",treasury,"spirit-stone",rules.InitialStones,"Genesis"));
        }
    }

    private static void PopulateRegions(WorldState world, GameConfiguration config, int? performanceResidents, DemoStartingRole playerRole)
    {
        const string path = "characters/playable-demo-population.json";
        var setup = config.Read<PopulationSetup>(path);
        int target = setup.NpcCount;
        int existing = world.Characters.Count(a => a.Id != world.ControlledCharacterId && a.MonsterKind == MonsterKind.None);
        if (target is < 300 or > 500 || existing > target)
            throw new InvalidDataException($"{path}: invalid NpcCount {target}");
        target = performanceResidents ?? target;
        var templates = config.Read<CharacterState[]>("characters/autonomous.json")
            .Where(a => a.Id != "player" && a.MonsterKind == MonsterKind.None && a.OrganizationId is null &&
                a.Identity != CharacterIdentity.Alchemist && world.Aspirations.Any(rule=>rule.Id==a.Aspiration)).ToArray();
        if (templates.Length == 0)
            throw new InvalidDataException("characters/autonomous.json: no independent residents");
        var regions = world.HexMap!.Regional!.Regions;
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        var roles = config.Read<DemoStartingRole[]>(RolesPath).ToDictionary(role => role.Id);
        if (setup.TownHouseholds is null || setup.TownHouseholds.Length > (target-existing)/regions.Count)
            throw new InvalidDataException($"{path}: invalid TownHouseholds count");
        foreach (var household in setup.TownHouseholds)
            if (household is null || string.IsNullOrWhiteSpace(household.RoleId) || !roles.ContainsKey(household.RoleId) || household.Stock is null ||
                household.Stock.Any(entry => entry.Value <= 0 || !world.Items.Any(item => item.Id == entry.Key)))
                throw new InvalidDataException($"{path}: invalid TownHouseholds role or Stock");
        var decisionMode = world.Time?.EventDecisions;
        for (int i = 0; i < target - existing; i++)
        {
            var region = regions[i % regions.Count];
            var template = templates[i % templates.Length];
            int family = i / regions.Count;
            var household = family < setup.TownHouseholds.Length ? setup.TownHouseholds[family] : null;
            // The physician opening already supplies the town's attending physician and first patient.
            if (playerRole.Id == "physician" && household?.RoleId == playerRole.Id && region.Id == player.RegionId)
                household = null;
            var role = household is null ? null : roles[household.RoleId];
            var actor = template with
            {
                Id = $"demo-resident:{i}", Name = $"{region.Name}・{role?.Name ?? template.Name}（{i + 1}）",
                TestProfession = role?.Profession ?? template.TestProfession,
                Aspiration = role?.Aspiration ?? template.Aspiration,
                RegionId = region.Id, DemoLocationId = "town", HexPosition = region.Town,
                CurrentAttributeModifiers = [], Mindset = world.MindsetRules?.Initial,
                Stamina = world.StaminaRules is { } stamina ? new(stamina.Maximum) : null,
                LifeSkills = world.LifeSkillRules is null ? null : new(),
                MortalCultivation = world.MortalActionRules is { } mortal ? new()
                {
                    BaseAttributes = Enum.GetValues<MortalAttribute>().ToDictionary(a => a, _ => mortal.InitialAttributeValue)
                } : null
            };
            world.Characters.Add(actor);
            if (household is not null)
                foreach (var (item,amount) in household.Stock)
                    world.Ledger.Add(new(world.NextSequence++,0,$"founding:{actor.Id}:{item}",
                        "$genesis",actor.Id,item,amount,"Genesis"));
            if (decisionMode is not null)
                EventDecisions.Request(world, decisionMode, actor, DecisionTrigger.Startup);
        }
        TimeActions.Refresh(world);
    }

    private static void PublishStarterMission(WorldState world, string organizationId,GameConfiguration config)
    {
        const string path = "organizations/playable-demo-starter-mission.json";
        var template = config.Read<MissionTemplate>(path);
        var organization = world.Organizations.Single(org => org.Id == organizationId);
        int leaderIndex = world.Characters.FindIndex(actor => actor.Id == organization.LeaderId);
        var leader = world.Characters[leaderIndex];
        world.Characters[leaderIndex] = leader with
        {
            DemoLocationId = "sect",
            HexPosition = HexNavigation.Resolve(world.HexMap!, "sect")
        };
        long deadline = checked(template.DeadlineDays * world.Time!.Rules.TicksPerDay);
        var intent = new ActionIntent("demo-publish-starter-herbs", leader.Id, organization.Id, "herb", 1, 0,
            DecisionSource.Npc, ActionKind.PublishMission,
            Offer: new("demo-starter-herbs", template.Quantity, template.UnitPrice, deadline, template.MaximumBudget));
        if (ActionValidator.Validate(world, intent) is { } error)
            throw new InvalidDataException($"{path}: {error}");
        ActionExecutor.Execute(world, intent);
        MissionExpiryEvents.Sync(world, new EventScheduler(world.Time.DiscreteEvents!));
    }
}
