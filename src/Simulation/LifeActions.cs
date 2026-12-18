using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class LifeActions
{
    private const string ExceptionalOintmentPath = "life/playable-demo-exceptional-ointment.json";

    internal static void EnableExceptionalOintment(WorldState world, GameConfiguration configuration)
    {
        var setup = configuration.Read<SpecialMedicineSetup>(ExceptionalOintmentPath);
        if (setup.Item is null || setup.Recipe is null || setup.Recipe.Output != setup.Item.Id ||
            world.Items.Any(item => item.Id == setup.Item.Id))
            throw new InvalidDataException($"{ExceptionalOintmentPath}: invalid or repeated medicine item");
        world.Items.Add(setup.Item);
        var life = world.LifeSystem!;
        life.Recipes.Add(setup.Recipe);
        life.ExceptionalOintment = new(setup.Item.Id, MedicineQuality.Exceptional, setup.HealthRestored, setup.MinimumPharmacyLevel);
    }

    internal static void EnableRestorativeMedicines(WorldState world, GameConfiguration configuration)
    {
        var life = world.LifeSystem!;
        life.TrueQiTonic = Load(ResourceMedicineSetup.TrueQiPath);
        life.SpiritTonic = Load(ResourceMedicineSetup.SpiritEnergyPath);

        ResourceMedicine Load(string path)
        {
            var setup = configuration.Read<ResourceMedicineSetup>(path);
            if (setup is not { Item: { } item, Recipe: { Slot: null, Skill: LifeSkillKind.Pharmacy } recipe, Amount: > 0 and <= 100 } ||
                item.Id != recipe.Output || world.Items.Any(existing => existing.Id == item.Id))
                throw new InvalidDataException($"{path}: invalid restorative medicine or recipe.");
            life.Recipes.Add(recipe);
            world.Items.Add(item);
            return new(item.Id, setup.Amount, setup.MinimumPharmacyLevel);
        }
    }

    internal static void EnableGradedOintments(WorldState world, GameConfiguration configuration)
    {
        var setups = configuration.Read<GradedMedicineSetup[]>(GradedMedicineSetup.ConfigurationPath);
        var life = world.LifeSystem!;
        var definitions = new List<SpecialMedicine>();
        foreach (var setup in setups)
        {
            if (setup is not { Item: { } item, Recipe: { } recipe, HealingMultiplier: > 0 and <= 2 } ||
                item.Id != recipe.Output || world.Items.Any(existing => existing.Id == item.Id))
                throw new InvalidDataException($"{GradedMedicineSetup.ConfigurationPath}: invalid graded ointment item or healing multiplier");
            int healing = checked((int)decimal.Floor(setup.HealingMultiplier * world.LifeSkillRules!.OintmentHealing));
            definitions.Add(new(item.Id, setup.Quality, healing, setup.MinimumPharmacyLevel));
            world.Items.Add(item);
            life.Recipes.Add(recipe);
        }
        life.GradedOintments = definitions.OrderBy(item => item.Quality).ToArray();
    }

    internal static void EnableHeavySword(WorldState world, GameConfiguration configuration)
    {
        var setup = configuration.Read<DemoEquipmentSetup>(DemoEquipmentSetup.HeavySwordPath);
        if (setup is not { Item: { } item, Recipe: { Slot: "two-handed-weapon", EquipmentRequirements: not null } recipe } ||
            item.Id != recipe.Output || world.Items.Any(existing => existing.Id == item.Id))
            throw new InvalidDataException($"{DemoEquipmentSetup.HeavySwordPath}: invalid heavy sword item or recipe.");
        world.Items.Add(item);
        world.LifeSystem!.Recipes.Add(recipe);
    }

    private static int? ImmediateMedicineHealing(WorldState world, string item) =>
        item == "ointment" ? world.LifeSkillRules!.OintmentHealing :
        world.LifeSystem!.AlternateOintment(item)?.HealthRestored;

    internal static bool MeetsRecipeSkill(WorldState world, CharacterState actor, LifeRecipe recipe) =>
        RecipePharmacyLevel(world, recipe) is not { } minimum ||
        actor.LifeSkills is { } skills &&
            LifeSkillCalculator.Level(skills, LifeSkillKind.Pharmacy, world.LifeSkillRules!) >= minimum;

    private static int? RecipePharmacyLevel(WorldState world, LifeRecipe recipe) =>
        world.LifeSystem?.Restorative(recipe.Output)?.Medicine.MinimumPharmacyLevel ??
            world.LifeSystem?.AlternateOintment(recipe.Output)?.MinimumPharmacyLevel;

    internal static decimal ResourceCapacity(WorldState world, CharacterState actor, DemoAttribute resource) =>
        world.DemoAttributes?.Attributes.SingleOrDefault(rule => rule.Id == resource) is { } capacity
            ? decimal.Clamp(DemoAttributeCalculator.Value(world, actor, capacity).EffectiveValue, 0,
                resource == DemoAttribute.TrueQi ? long.MaxValue : 1_000_000) : 0;

    internal static decimal? ResourceBalance(WorldState world, CharacterState actor, DemoAttribute resource)
    {
        if (actor.MortalCultivation is not { DemoLife: { } life } cultivation) return null;
        if (resource == DemoAttribute.TrueQi)
            return cultivation.Stage > CultivationStage.Mortal ? life.TrueQi : null;
        if (world.DemoAttributes?.SpiritRestMultiplier is null) return null;
        return life.SpiritEnergy ?? ResourceCapacity(world, actor, resource);
    }

    internal static bool Handles(ActionKind k) => k is ActionKind.MedicalTreatment or ActionKind.TreatSevereInjury or ActionKind.CraftLifeItem or ActionKind.UseMedicine or ActionKind.UseCombatMedicine or ActionKind.EquipCraftedItem or ActionKind.UnequipCraftedItem;
    internal static bool IsWork(ActionKind k) => k is ActionKind.MedicalTreatment or ActionKind.TreatSevereInjury or ActionKind.CraftLifeItem;
    internal static string RecipeOutput(WorldState world, CharacterState actor, LifeRecipe recipe)
    {
        if (recipe.CookingGrades is not { } grades) return recipe.Output;
        long level = LifeSkillCalculator.Level(actor.LifeSkills ?? new(), LifeSkillKind.Cooking, world.LifeSkillRules!);
        return grades.Where(grade => grade.MinimumLevel <= level).MaxBy(grade => grade.MinimumLevel)?.ItemId ?? recipe.Output;
    }
    internal static int Cost(WorldState w, ActionIntent i) => i.Kind switch {
        ActionKind.MedicalTreatment => w.LifeSystem!.Options.TreatmentTicks,
        ActionKind.TreatSevereInjury => DemoInjuries.Grade(w, TreatmentFor(w, i))?.TreatmentTicks ?? w.LifeSystem!.Options.SevereTreatmentTicks,
        ActionKind.CraftLifeItem => w.LifeSystem!.Recipes.Single(r=>r.Id==i.ResourceId).Ticks,
        ActionKind.UseCombatMedicine => 0, _=>1 };
    internal static DemoInjury? TreatmentFor(WorldState w, ActionIntent i) => i.Kind == ActionKind.TreatSevereInjury
        ? DemoInjuries.NextTreatment(w.Characters.FirstOrDefault(actor => actor.Id == i.TargetId)) : null;
    internal static Dictionary<string,long> Inputs(WorldState w,ActionIntent i) => Inputs(w, i, TreatmentFor(w, i));
    internal static Dictionary<string,long> Inputs(WorldState w, ActionIntent i, DemoInjury? treatment) => i.Kind switch {
        ActionKind.MedicalTreatment => new() {{"herb",w.LifeSkillRules!.TreatmentHerbs}},
        ActionKind.TreatSevereInjury => new() {{"herb",DemoInjuries.Grade(w, treatment)?.Herbs ?? w.LifeSystem!.Options.SevereHerbs},{"ointment",w.LifeSystem!.Options.SevereOintment}},
        _ => new(w.LifeSystem!.Recipes.Single(r=>r.Id==i.ResourceId).Inputs) };
    internal static string? Validate(WorldState w,ActionIntent i)
    {
        if(w.LifeSystem is not {} life || w.LifeSkillRules is null) return "Life skills not enabled";
        if(i.Quantity!=1||i.DurationTicks!=0||i.MissionId is not null||i.BoardTurn is not null)return "Invalid life action";
        var a=w.Characters.Single(c=>c.Id==i.ActorId);
        if(a.LifeSkills is null)return "Life skill unavailable";
        if (i.TargetId != a.Id && a.TestProfession == TestProfession.Physician && w.PaidServiceRules is not null && IsWork(i.Kind)) return "Use paid service commission for specialist treatment";
        bool battle=BoardBattleActions.Participant(w,a.Id);
        if(i.Kind==ActionKind.UseCombatMedicine)
        {
            var b=w.BoardBattle;
            return !battle||i.TargetId!=a.Id||i.ResourceId!="bleeding-powder"||a.Health>=100||
                Inventory.Balance(w,a.Id,i.ResourceId)<1||life.Effects.Any(e=>e.ActorId==a.Id)||
                life.CombatUses.Any(u=>u.BattleId==b!.Id&&u.ActorId==a.Id&&u.Round==b.Round+1)||b!.Orders.Any(o=>o.ActorId==a.Id)
                ? "Combat medicine unavailable, turn ordered or effect already active" : null;
        }
        if(battle || CombatActions.Active(w,a.Id) is not null)return "Life work unavailable in battle";
        if(IsWork(i.Kind))
        {
            if(w.Scheduled.Any(t=>t.Intent.ActorId==a.Id)||life.Work.Any(t=>t.Intent.ActorId==a.Id))return "Life worker busy";
            if(i.Kind==ActionKind.CraftLifeItem)
            {
                if(i.TargetId!=a.Id||!life.Recipes.Any(r=>r.Id==i.ResourceId))return "Unknown life recipe";
                var r=life.Recipes.Single(r=>r.Id==i.ResourceId);
                if (!MeetsRecipeSkill(w, a, r))
                    return $"此藥物配方需要製藥 Lv.{RecipePharmacyLevel(w, r)}";
                if (r.RequiredLocation is { } location && (w.HexMap is not { } map ||
                    a.DemoLocationId != location || RegionGeometry.Resolve(map, a, location) != HexNavigation.Position(map, a)))
                    return "製作需抵達配方指定的工作地點";
                if(r.Slot is null&&!InventoryCapacity.CanReceive(w,a.Id,r.Output,1))return "Output capacity exceeded";
            }
            else
            {
                var patient=w.Characters.SingleOrDefault(c=>c.Id==i.TargetId);
                if(patient is null||patient.RegionId!=a.RegionId||patient.DemoLocationId!=a.DemoLocationId||patient.HexPosition!=a.HexPosition||BoardBattleActions.Participant(w,patient.Id)||CombatActions.Active(w,patient.Id) is not null)return "Patient must be present and out of battle";
                var treatment = DemoInjuries.NextTreatment(patient);
                if(i.Kind==ActionKind.MedicalTreatment ? i.ResourceId!="herb"||patient.Health is <=0 or >=100 : i.ResourceId!="severe-injury"||!patient.SeverelyInjured && treatment is null)return "No applicable injury";
                if (i.Kind == ActionKind.TreatSevereInjury && !DemoInjuries.Qualified(w, a, treatment)) return "醫術等級未達此傷勢的治療要求";
            }
            var inputs = Inputs(w, i);
            if (inputs.Keys.Any(item => EquipmentProtection.IsProtected(a, item))) return "製作材料含有已鎖定裝備";
            return inputs.Any(p=>Inventory.Balance(w,a.Id,p.Key)<p.Value)?"Missing life materials":null;
        }
        if(i.TargetId!=a.Id)return "Life item target must be self";
        if (i.Kind == ActionKind.UseMedicine && life.Restorative(i.ResourceId) is { } restorative)
        {
            if (ResourceBalance(w, a, restorative.Resource) is not { } current)
                return restorative.Resource == DemoAttribute.TrueQi ? "首次突破並開啟真元後才可服用。" : "此人物尚無可回復的神元。";
            return a.Health <= 0 || current >= ResourceCapacity(w, a, restorative.Resource) || Inventory.Balance(w, a.Id, i.ResourceId) == 0
                ? "目前資源已滿或未持有此藥物。" : null;
        }
        if(i.Kind==ActionKind.UseMedicine)
            return ImmediateMedicineHealing(w, i.ResourceId) is null && i.ResourceId != "bleeding-powder" ||
                a.Health is <=0 or >=100 || Inventory.Balance(w,a.Id,i.ResourceId)<1 ||
                i.ResourceId == "bleeding-powder" && life.Effects.Any(e=>e.ActorId==a.Id)
                ? "Medicine unavailable or no healing needed" : null;
        var gear=life.Equipment.SingleOrDefault(g=>g.Id==i.ResourceId);
        if(gear is null||Inventory.Balance(w,a.Id,gear.Id)!=1)return "Equipment not owned";
        if (i.Kind == ActionKind.EquipCraftedItem)
        {
            if (EquipmentSlots.Contains(a, gear.Id) || i.EquipmentSwap is null && FindEquipSlot(a, gear, life) is null)
                return "This equipment is already in use or its slot is occupied";
            if (i.EquipmentSwap is { } swap && !ValidEquipmentSwap(a, gear, life, swap))
                return "指定格位、雙手占用或原裝備已變更，請重新確認。";
            var definition = life.Recipes.Single(recipe => recipe.Id == gear.DefinitionId);
            return CanUseEquipment(w, a, definition.EquipmentRequirements);
        }
        return EquipmentSlots.Contains(a, gear.Id) ? null : "Equipment not equipped";
    }

    private static string? CanUseEquipment(WorldState world, CharacterState actor, EquipmentUseRequirements? requirements)
    {
        if (requirements is null) return null;
        if (actor.MortalCultivation is not { } development || development.Stage < requirements.MinimumStage)
            return $"境界未達裝備需求（{requirements.MinimumStage}）。";
        if (requirements.MinimumPhysique > 0 && (world.DemoAttributes?.Attributes.SingleOrDefault(item => item.Id == DemoAttribute.Physique) is not { } physique ||
            DemoAttributeCalculator.Value(world, actor, physique).EffectiveValue < requirements.MinimumPhysique))
            return $"筋骨未達裝備需求（{requirements.MinimumPhysique}）。";
        if (requirements.LearnedSkillId is { } skill && world.Methods?.Learners.GetValueOrDefault(actor.Id)?.ContainsKey(skill) != true)
            return "尚未習得此裝備所需招式。";
        if (requirements.RequiresWithinCarryLimit && DemoTravelLoad.For(world, actor) is not { Overloaded: false })
            return "目前負重超出可裝備上限。";
        return null;
    }
    internal static void Execute(WorldState w,ActionIntent i)
    {
        var life=w.LifeSystem!; int index=w.Characters.FindIndex(c=>c.Id==i.ActorId);var a=w.Characters[index];
        if(IsWork(i.Kind))
        {
            var treatment = TreatmentFor(w, i);
            var inputs=Inputs(w,i,treatment);foreach(var p in inputs)ReserveInput(w,i,p.Key,p.Value);
            long? seconds=w.Time?.IndependentLifeEvents==true?checked(w.Time.DiscreteEvents!.WorldTime+Cost(w,i)*DiscreteTime.SecondsPerStep(w)):null;
            long due=seconds is {} exact?checked((exact+DiscreteTime.SecondsPerStep(w)-1)/DiscreteTime.SecondsPerStep(w)):checked(w.Clock.Tick+Cost(w,i));
            life.Work.Add(new(i,due,inputs,DueAtSeconds:seconds) { InjuryTreatment = treatment });ActionExecutor.Emit(w,i.Id,"LifeWorkStarted",$"{a.Id}:{i.Kind}:{i.ResourceId}");return;
        }
        if(i.Kind is ActionKind.UseMedicine or ActionKind.UseCombatMedicine)
        {
            ActionExecutor.Transfer(w,i,a.Id,"consumed","MedicineConsumed");
            if (ImmediateMedicineHealing(w, i.ResourceId) is int healing)
                w.Characters[index] = a with { Health = Math.Min(100, a.Health + healing) };
            else if (life.Restorative(i.ResourceId) is { } restorative)
            {
                var cultivation = a.MortalCultivation!;
                var state = cultivation.DemoLife!;
                decimal current = ResourceBalance(w, a, restorative.Resource)!.Value;
                decimal next = Math.Min(ResourceCapacity(w, a, restorative.Resource), current + restorative.Medicine.Amount);
                bool isQi = restorative.Resource == DemoAttribute.TrueQi;
                var recovered = isQi ? state with { TrueQi = next } : state with { SpiritEnergy = next };
                w.Characters[index] = a with { MortalCultivation = cultivation with { DemoLife = recovered } };
                ActionExecutor.Emit(w, i.Id, isQi ? "MedicineRestoredTrueQi" : "MedicineRestoredSpiritEnergy",
                    FormattableString.Invariant($"{a.Id}:{current}->{next}"));
            }
            else
            {
                int count=w.LifeSkillRules!.BleedingPowderRounds;
                int bonus = i.Kind == ActionKind.UseCombatMedicine ? DemoCombatMedicine.BleedingPowderBonus(w, a) : 0;
                life.Effects.Add(new(i.Id,a.Id,count,w.LifeSkillRules.BleedingPowderHealing/count,
                    i.Kind==ActionKind.UseCombatMedicine?w.BoardBattle!.Id:null,w.BoardBattle?.Round+1??0,w.Clock.Tick+1,
                    BonusHealing: bonus));
                if(i.Kind==ActionKind.UseCombatMedicine)life.CombatUses.Add(new(w.BoardBattle!.Id,a.Id,w.BoardBattle.Round+1));
                if (bonus > 0) ActionExecutor.Emit(w, i.Id, "BoardMedicineAmplified", $"{a.Id}|{bonus}");
            }
            ActionExecutor.Emit(w,i.Id,"MedicineUsed",$"{a.Id}:{i.ResourceId}");return;
        }
        var g=life.Equipment.Single(g=>g.Id==i.ResourceId);bool equip=i.Kind==ActionKind.EquipCraftedItem;
        var slot = equip ? i.EquipmentSwap?.Destination ?? FindEquipSlot(a, g, life)!.Value :
            EquipmentSlots.Destinations(g.Slot).Single(candidate => EquipmentSlots.Equipped(a, candidate) == g.Id);
        if (i.EquipmentSwap is not null && EquipmentSlots.ConflictingHand(a, g, life) is { } hand)
            a = SetEquipment(a, hand, null);
        w.Characters[index] = SetEquipment(a, slot, equip ? g.Id : null);
        RecomputeEquipment(w,a.Id);ActionExecutor.Emit(w,i.Id,"LifeEquipmentChanged",$"{a.Id}:{i.Kind}:{g.Id}");
    }

    private static CharacterState SetEquipment(CharacterState actor, EquipmentSlot slot, string? id) =>
        slot switch
        {
            EquipmentSlot.MainHand => actor with { CraftedWeaponId = id, EquippedWeaponId = null },
            EquipmentSlot.UpperBody => actor with { EquippedArmorId = id },
            _ => actor with { AdditionalEquipment = UpdateAdditionalEquipment(actor, slot, id) }
        };

    private static bool ValidEquipmentSwap(CharacterState actor, CraftedEquipment gear, LifeSystemState life, EquipmentSwap swap)
    {
        if (!life.EnableEquipmentSwap || !EquipmentSlots.Destinations(gear.Slot).Contains(swap.Destination))
            return false;
        string? other = EquipmentSlots.ConflictingHand(actor, gear, life) is { } hand ? EquipmentSlots.Equipped(actor, hand) : null;
        return (swap.ExpectedItem is not null || swap.ExpectedOtherHand is not null) &&
            swap.ExpectedItem == EquipmentSlots.Equipped(actor, swap.Destination) && swap.ExpectedOtherHand == other;
    }
    private static EquipmentSlot? FindEquipSlot(CharacterState actor, CraftedEquipment gear, LifeSystemState life)
    {
        if (gear.Slot == "two-handed-weapon" && EquipmentSlots.Equipped(actor, EquipmentSlot.OffHand) is not null ||
            gear.Slot == "off-hand" && EquipmentSlots.OffHandLocked(actor, life))
            return null;
        foreach (var slot in EquipmentSlots.Destinations(gear.Slot))
            if (EquipmentSlots.Equipped(actor, slot) is null) return slot;
        return null;
    }

    private static SortedDictionary<EquipmentSlot, string>? UpdateAdditionalEquipment(
        CharacterState actor, EquipmentSlot slot, string? id)
    {
        SortedDictionary<EquipmentSlot, string> items = actor.AdditionalEquipment is { } existing ? new(existing) : [];
        if (id is null) items.Remove(slot);
        else items[slot] = id;
        return items.Count == 0 ? null : items;
    }
    internal static void RecomputeEquipment(WorldState w,string id)
    {
        int n=w.Characters.FindIndex(c=>c.Id==id);var a=w.Characters[n];var gear=w.LifeSystem!.Equipment.Where(g=>EquipmentSlots.Contains(a,g.Id)&&EquipmentCondition.Intact(w,g.Id)).ToArray();
        w.Characters[n]=a with {EquipmentAttackBonus=gear.Sum(g=>g.Attack),EquipmentDefenseBonus=gear.Sum(g=>g.Defense)};
    }
    private static void Gain(WorldState w,string id,LifeSkillKind kind)
    {
        int n=w.Characters.FindIndex(c=>c.Id==id);var a=w.Characters[n];var s=a.LifeSkills??new();
        long value=CharacterDevelopment.GainExperience(LifeSkillCalculator.Experience(s,kind),CharacterGrowthCalculator.Growth(w,a,w.LifeSystem!.Options.ExperiencePerCompletion));
        w.Characters[n]=a with {LifeSkills=kind switch {LifeSkillKind.Medicine=>s with {MedicineExperience=value},LifeSkillKind.Pharmacy=>s with {PharmacyExperience=value},LifeSkillKind.Cooking=>s with {CookingExperience=value},_=>s with {SmithingExperience=value}}};
    }
    internal static List<(ActionIntent Intent, bool Succeeded)> Complete(WorldState w,string? eventActionId=null)
    {
        var done = new List<(ActionIntent, bool)>();
        if (w.LifeSystem is not { } life) return done;
        foreach(var task in life.Work.Where(t=>eventActionId is not null?t.Intent.Id==eventActionId&&t.DueAtSeconds<=w.Time!.DiscreteEvents!.WorldTime:t.DueAtSeconds is null&&t.DueTick<=w.Clock.Tick).ToArray())
        {
            ActionLifecycle.RequireRunning(w,task.Intent.Id);
            var i=task.Intent;var a=w.Characters.Single(c=>c.Id==i.ActorId);var patient=w.Characters.SingleOrDefault(c=>c.Id==i.TargetId);
            bool medicine=i.Kind!=ActionKind.CraftLifeItem;
            bool workerAvailable = (a.Health > 0 || a.SeverelyInjured && i.Kind == ActionKind.TreatSevereInjury) &&
                !BoardBattleActions.Participant(w, a.Id) && CombatActions.Active(w, a.Id) is null;
            bool valid=workerAvailable&&patient is not null&&(!medicine||patient.RegionId==a.RegionId&&patient.DemoLocationId==a.DemoLocationId&&patient.HexPosition==a.HexPosition&&!BoardBattleActions.Participant(w,patient.Id)&&
                (i.Kind==ActionKind.TreatSevereInjury
                    ? task.InjuryTreatment is { } treatment
                        ? patient.DemoInjuries?.Contains(treatment) == true && DemoInjuries.Qualified(w, a, treatment)
                        : patient.SeverelyInjured
                    : patient.Health is >0 and <100));
            var recipe=medicine?null:life.Recipes.Single(r=>r.Id==i.ResourceId);
            valid &= recipe?.Slot is not null||recipe is null||InventoryCapacity.CanReceive(w,a.Id,recipe.Output,1);
            valid &= PaidLifeServices.ValidCompletion(w, task);
            bool productionFailed = false;
            if (valid && recipe?.Outcome is { } outcome)
            {
                long level = Math.Min(100, LifeSkillCalculator.Level(a.LifeSkills ?? new(), recipe.Skill, w.LifeSkillRules!));
                long chance = Math.Min(100, outcome.SuccessPercent + level * outcome.SuccessPercentPerSkillLevel);
                int roll = RecipeRoll(w, i);
                productionFailed = roll >= chance;
                ActionExecutor.Emit(w, i.Id, "LifeCraftRoll",
                    FormattableString.Invariant($"{recipe.Id}|{roll}|{chance}"));
                valid = !productionFailed;
            }
            int lossPercent = valid ? 100 : productionFailed && task.Service is null ? recipe!.Outcome!.FailureMaterialLossPercent : 0;
            foreach (var input in task.Inputs)
            {
                long spent = (input.Value * lossPercent + 99) / 100;
                if (spent > 0) SettleInput(w, i, input.Key, spent, true);
                long returned = input.Value - spent;
                if (returned > 0) SettleInput(w, i, input.Key, returned, false);
            }
            if(valid)
            {
                if(medicine)
                {
                    int n=w.Characters.FindIndex(c=>c.Id==patient!.Id);int heal=i.Kind==ActionKind.TreatSevereInjury?life.Options.SevereHealing:LifeSkillCalculator.TreatmentHealing(a,patient!,w.LifeSkillRules!);
                    w.Characters[n]=DemoInjuries.Treat(w, patient!, task.InjuryTreatment, i.Id) with {Health=Math.Min(100,patient!.Health+heal),SeverelyInjured=i.Kind==ActionKind.TreatSevereInjury?false:patient.SeverelyInjured};
                    Gain(w,a.Id,LifeSkillKind.Medicine);ActionExecutor.Emit(w,i.Id,"MedicalTreatmentCompleted",$"{a.Id}->{patient.Id}:{heal}:severe:{w.Characters[n].SeverelyInjured}");
                }
                else
                {
                    var completedRecipe = recipe!;
                    string output=RecipeOutput(w,a,completedRecipe);
                    if(completedRecipe.Slot is not null)
                    {
                        long level=LifeSkillCalculator.Level(a.LifeSkills??new(),LifeSkillKind.Smithing,w.LifeSkillRules!);
                        var rng=new SeededRandom(w.RandomState);double roll=rng.NextUInt32()/((double)uint.MaxValue+1);w.RandomState=rng.State;
                        double superior=Math.Min(1,life.Options.SuperiorChance+level*life.Options.QualityChancePerLevel);
                        double fine=Math.Min(1-superior,life.Options.FineChance);
                        var quality=roll<superior?EquipmentQuality.Superior:roll<superior+fine?EquipmentQuality.Fine:EquipmentQuality.Ordinary;
                        double mult=quality==EquipmentQuality.Superior?life.Options.SuperiorMultiplier:quality==EquipmentQuality.Fine?life.Options.FineMultiplier:1;
                        output="gear:"+i.Id;life.Equipment.Add(new(output,completedRecipe.Id,quality,completedRecipe.Slot,(int)Math.Floor(completedRecipe.Attack*mult),(int)Math.Floor(completedRecipe.Defense*mult),i.Id));
                        w.Items.Add(new(output,$"{quality switch {EquipmentQuality.Superior=>"優秀",EquipmentQuality.Fine=>"精良",_=>"普通"}}{w.Items.Single(it=>it.Id==completedRecipe.Output).Name}",
                            EquipmentSlots.Destinations(completedRecipe.Slot).Contains(EquipmentSlot.MainHand) ? "武器" : "防具"));
                    }
                    life.Receipts.Add(new(i.Id,a.Id,w.Clock.Tick,completedRecipe.Id,output));
                    ActionExecutor.Transfer(w,i with {ResourceId=output},"$life-production",a.Id,"LifeProduced");Gain(w,a.Id,completedRecipe.Skill);
                    ActionExecutor.Emit(w,i.Id,"LifeCrafted",$"{a.Id}:{output}");
                }
                DemoMindsetActions.CompleteWork(w, w.Characters.FindIndex(actor => actor.Id == a.Id), i.Id);
            }
            else if (productionFailed) ActionExecutor.Emit(w, i.Id, "LifeCraftFailed",
                task.Service is null ? $"製作失敗，原料依配方損耗 {lossPercent}%。" : "受託製作失敗，退還材料及服務費。");
            else ActionExecutor.Emit(w,i.Id,"LifeWorkCancelled","Work eligibility or output capacity changed; materials refunded, AP retained");
            PaidLifeServices.Settle(w, task, valid);
            life.Work.Remove(task);
            if(valid)ActionLifecycle.Checkpoint(w,i.Id);
            ActionLifecycle.Finish(w,i.Id,valid?ActionPhase.Completed:ActionPhase.Failed,valid?"生活工作完成":
                productionFailed ? (task.Service is null ? "製作失敗，依配方結算損耗" : "製作失敗，退還材料及服務費") :
                "資格改變，依既有政策全退材料／服務費");
            // The commission settles the client's plan; the provider only performed its work.
            if (task.Service is not null) StaminaActions.Complete(w, i);
            else done.Add((i, valid));
        }
        return done;
    }

    private static int RecipeRoll(WorldState world, ActionIntent intent)
    {
        ulong seed = world.HexMap?.Regional?.Seed ?? world.RandomState;
        byte[] key = System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"{seed}:life-recipe:{intent.ActorId}:{intent.Id}"));
        byte[] digest = System.Security.Cryptography.SHA256.HashData(key);
        return (int)((ulong)System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(digest) * 100 >> 32);
    }
    internal static void CancelWork(WorldState w, LifeWork task)
    {
        ActionLifecycle.RequireRunning(w,task.Intent.Id);
        foreach (var p in task.Inputs) SettleInput(w,task.Intent,p.Key,p.Value,false);
        PaidLifeServices.Settle(w, task, false);
        w.LifeSystem!.Work.Remove(task);
        ActionLifecycle.Finish(w,task.Intent.Id,ActionPhase.Interrupted,"受襲中斷，材料及服務費全退，已付AP保留");
        ActionExecutor.Emit(w, task.Intent.Id, "LifeWorkCancelled", "Service interrupted; materials and fee refunded");
    }
    private static string MaterialId(ActionIntent i,string item)=>"material:"+i.Id.Length+":"+i.Id+":"+item;
    private static void ReserveInput(WorldState w,ActionIntent i,string item,long amount)
    {
        var transfer=i with {ResourceId=item,Quantity=amount};
        if(w.Time?.ActionRuntime is not null)ReservationService.Reserve(w,transfer,MaterialId(i,item),i.ActorId,ActionExecutor.Escrow(i.Id),"LifeReserved");
        else ActionExecutor.Transfer(w,transfer,i.ActorId,ActionExecutor.Escrow(i.Id),"LifeReserved");
    }
    private static void SettleInput(WorldState w,ActionIntent i,string item,long amount,bool consume)
    {
        if(w.Time?.ActionRuntime is not null)ReservationService.Settle(w,MaterialId(i,item),amount,consume,consume?"consumed":i.ActorId,consume?"LifeConsumed":"LifeRefund");
        else ActionExecutor.Transfer(w,i with {ResourceId=item,Quantity=amount},ActionExecutor.Escrow(i.Id),consume?"consumed":i.ActorId,consume?"LifeConsumed":"LifeRefund");
    }
    internal static void Effects(WorldState w,string? battleId=null,int round=0,string? effectId=null)
    {
        if(w.LifeSystem is not {} life)return;
        foreach(var e in life.Effects.Where(e=>effectId is null||e.Id==effectId).ToArray())
        {
            bool due=battleId is null?e.BattleId is null&&(w.Time?.IndependentRecoveryEvents==true?effectId is not null&&e.NextAtSeconds<=w.Time.DiscreteEvents!.WorldTime:e.NextTick<=w.Clock.Tick):e.BattleId==battleId&&e.NextRound<=round;
            if(!due)continue;int n=w.Characters.FindIndex(c=>c.Id==e.ActorId);var a=w.Characters[n];
            int amount = e.NextHealing(w.LifeSkillRules!);
            int heal=a.Health>0?Math.Min(amount,100-a.Health):0;w.Characters[n]=a with {Health=a.Health+heal};
            long? next=w.Time?.IndependentRecoveryEvents==true&&battleId is null?checked(w.Time.DiscreteEvents!.WorldTime+DiscreteTime.SecondsPerStep(w)):null;
            life.Effects.Remove(e);if(e.Remaining>1&&a.Health>0)life.Effects.Add(e with {Remaining=e.Remaining-1,NextTick=w.Clock.Tick+1,NextRound=round+1,NextAtSeconds=next});
            ActionExecutor.Emit(w,e.Id,"MedicineEffectTick",$"{a.Id}:+{heal};remaining:{e.Remaining-1}");
            if(heal>0)EventDecisions.Request(w,a.Id,DecisionTrigger.StateChanged);
        }
    }
    internal static void EndBattle(WorldState w,BoardBattle b)
    {
        if(w.LifeSystem is not {} life || life.FinishedBattles.Contains(b.Id))return;
        life.FinishedBattles.Add(b.Id);
        for(int n=0;n<life.Effects.Count;n++)if(life.Effects[n].BattleId==b.Id)life.Effects[n]=life.Effects[n] with {BattleId=null,NextTick=w.Clock.Tick+1,NextAtSeconds=w.Time?.IndependentRecoveryEvents==true?checked(w.Time.DiscreteEvents!.WorldTime+DiscreteTime.SecondsPerStep(w)):null};
        foreach(var f in b.Fighters)
        {
            int n=w.Characters.FindIndex(c=>c.Id==f.ActorId);if(w.Characters[n].Health==0)w.Characters[n]=w.Characters[n] with {SeverelyInjured=true};
        }
        DemoInjuries.FinishBattle(w, b);
        DemoRegionalReputation.RecordBoardVictory(w, b);
    }
    internal static void QueueCombatMedicine(WorldState w)
    {
        if(w.LifeSystem is null||w.BoardBattle is not {Phase:BoardBattlePhase.Active} b)return;
        foreach(var f in b.Fighters)
        {
            if(f.ActorId==w.ControlledCharacterId&&!b.PlayerAutoCombat)continue;
            var i=new ActionIntent($"auto-medicine:{b.Id}:{f.ActorId}:{b.Round+1}",f.ActorId,f.ActorId,"bleeding-powder",1,0,f.ActorId==w.ControlledCharacterId?DecisionSource.Player:DecisionSource.Npc,ActionKind.UseCombatMedicine);
            if(w.Characters.Single(c=>c.Id==f.ActorId).Health is >0 and <=60&&!w.Pending.Any(p=>p.Intent.ActorId==f.ActorId)&&ActionValidator.Validate(w,i) is null)
                w.Pending.Add(new(w.NextSequence++,i));
        }
    }
}
