using Cultivation.Domain;

namespace Cultivation.Simulation;

internal static class LifeSystemIntegrity
{
    internal static void Validate(WorldState w)
    {
        if(w.LifeSystem is not {} s)
        {
            if(w.Characters.Any(a=>a.SeverelyInjured||a.CraftedWeaponId is not null||a.EquippedArmorId is not null||a.AdditionalEquipment?.Count>0||a.MedicineShortcuts?.Count>0||a.EquipmentAttackBonus!=0||a.EquipmentDefenseBonus!=0))throw new InvalidDataException("Life equipment/injury requires life rules");
            return;
        }
        if (s.MedicineShortcutSlots is < 0 or > LifeSystemState.MaximumMedicineShortcutSlots ||
            w.Characters.Any(actor => actor.MedicineShortcuts is { Count: > 0 } shortcuts &&
                (actor.LifeSkills is null || shortcuts.Any(entry => entry.Key < 1 || entry.Key > s.MedicineShortcutSlots ||
                    !s.SupportsMedicine(entry.Value) || !w.Items.Any(item => item.Id == entry.Value)))))
            throw new InvalidDataException("Invalid medicine shortcuts.");
        var o=s.Options;
        if(w.Time?.IndependentLifeEvents==true){
            long now=w.Time.DiscreteEvents!.WorldTime,step=DiscreteTime.SecondsPerStep(w);
            foreach(var work in s.Work){
                if(work.DueAtSeconds is not {} due||due<now||work.DueTick!=(due+step-1)/step||
                    w.Time.DiscreteEvents.Pending.Count(e=>e.Kind==SimulationEventKind.LifeWork&&e.CorrelationId==work.Intent.Id&&e.DueAt==due&&e.Version==w.Time.DiscreteEvents.Versions[e.CorrelationId])!=1||
                    w.Time.ActionRuntime is {} runtime&&(!runtime.Actions.TryGetValue(work.Intent.Id,out var action)||action.DueAt!=due))throw new InvalidDataException("Independent life work deadline/event mismatch");
            }
        }else if(s.Work.Any(t=>t.DueAtSeconds is not null))throw new InvalidDataException("Seconds life work requires explicit mode");
        if(w.LifeSkillRules is null||o.TreatmentTicks is <1 or >30||o.SevereTreatmentTicks is <1 or >30||o.SevereHerbs<1||o.SevereOintment<1||o.SevereHealing is <1 or >100||o.ExperiencePerCompletion<1||
            new[]{o.FineChance,o.SuperiorChance,o.QualityChancePerLevel}.Any(v=>!double.IsFinite(v)||v<0||v>1)||o.FineChance+o.SuperiorChance>1||
            !double.IsFinite(o.FineMultiplier)||!double.IsFinite(o.SuperiorMultiplier)||o.FineMultiplier<1||o.SuperiorMultiplier<o.FineMultiplier||o.SuperiorMultiplier>10)
            throw new InvalidDataException("Invalid life runtime rules");
        if(s.Recipes.Select(r=>r.Id).Distinct().Count()!=s.Recipes.Count||s.Recipes.Any(r=>string.IsNullOrWhiteSpace(r.Id)||!Enum.IsDefined(r.Skill)||r.Skill==LifeSkillKind.Medicine||r.Ticks is <1 or >30||r.Inputs.Count==0||
            r.Inputs.Any(p=>p.Value<1||p.Value>1000000||!w.Items.Any(i=>i.Id==p.Key))||!w.Items.Any(i=>i.Id==r.Output)||r.Slot is { } slot && EquipmentSlots.Destinations(slot).Count == 0||r.Attack is <0 or >1000000||r.Defense is <0 or >1000000 ||
            r.DesiredStock is <1 or >1000000 || r.DesiredStock is not null && r.Slot is not null ||
            r.RequiredLocation is not (null or "town")))throw new InvalidDataException("Invalid life recipes");
        if (s.Recipes.Any(recipe => recipe.EquipmentRequirements is { } requirements &&
            (recipe.Slot is null || w.DemoAttributes is null || requirements.MinimumPhysique is < 0 or > 1000000 ||
             !Enum.IsDefined(requirements.MinimumStage) || requirements.RequiresWithinCarryLimit && w.HexMap?.TravelLoadRules is null ||
             requirements.LearnedSkillId is { } skill && WorldSkillMissing(skill))))
            throw new InvalidDataException("Invalid crafted equipment use requirements.");
        if (s.Recipes.Any(recipe => recipe.Outcome is { } outcome && (outcome.SuccessPercent is < 0 or > 100 ||
            outcome.SuccessPercentPerSkillLevel is < 0 or > 100 || outcome.FailureMaterialLossPercent is < 0 or > 100)))
            throw new InvalidDataException("Invalid life recipe success or failure rules.");
        if (s.Recipes.Count(recipe => recipe.CookForShop) > 1 || s.Recipes.Any(recipe => recipe.CookForShop &&
            (recipe.Skill != LifeSkillKind.Cooking || recipe.Slot is not null || recipe.RequiredLocation != "town")))
            throw new InvalidDataException("Invalid shop cooking recipe.");
        if (s.Recipes.Any(recipe => recipe.CookingGrades is { } grades &&
            (recipe.Skill != LifeSkillKind.Cooking || recipe.Slot is not null ||
             grades.Select(grade => grade.MinimumLevel).Distinct().Count() != grades.Length ||
             grades.Select(grade => grade.ItemId).Distinct(StringComparer.Ordinal).Count() != grades.Length ||
             grades.Any(grade => grade.MinimumLevel < 1 || grade.ItemId == recipe.Output ||
                 w.Time?.DemoEssence?.Food.ContainsKey(grade.ItemId) != true))))
            throw new InvalidDataException("Invalid cooking quality definitions.");

        bool WorldSkillMissing(string skill) => w.Methods?.Catalog.Methods.SelectMany(method => method.Skills)
            .Any(item => item.Id == skill) != true;
        if (s.ExceptionalOintment is { } medicine &&
            (medicine.Quality != MedicineQuality.Exceptional || medicine.HealthRestored is < 1 or > 100 ||
                medicine.MinimumPharmacyLevel is < 1 or > 1000 ||
                medicine.ItemId is "ointment" or "bleeding-powder" ||
                s.Recipes.Count(recipe => recipe.Output == medicine.ItemId && recipe.Skill == LifeSkillKind.Pharmacy && recipe.Slot is null) != 1))
            throw new InvalidDataException("life/playable-demo-exceptional-ointment.json: invalid exceptional medicine definition");
        if (s.GradedOintments is { } grades &&
            (grades is not [{ Quality: MedicineQuality.Crude }, { Quality: MedicineQuality.Fine }, { Quality: MedicineQuality.Superior }] ||
             grades.Select(item => item.ItemId).Distinct(StringComparer.Ordinal).Count() != grades.Length ||
             grades.Any(item => item.HealthRestored is < 1 or > 100 || item.MinimumPharmacyLevel is < 0 or > 1000 ||
                item.ItemId is "ointment" or "bleeding-powder" || item.ItemId == s.ExceptionalOintment?.ItemId ||
                s.Recipes.Count(recipe => recipe.Output == item.ItemId && recipe.Skill == LifeSkillKind.Pharmacy && recipe.Slot is null) != 1) ||
             grades[0].HealthRestored >= w.LifeSkillRules!.OintmentHealing || grades[1].HealthRestored <= w.LifeSkillRules.OintmentHealing ||
             grades[2].HealthRestored <= grades[1].HealthRestored))
            throw new InvalidDataException($"{GradedMedicineSetup.ConfigurationPath}: invalid graded medicine definitions");
        ValidateRestorative(s.TrueQiTonic, DemoAttribute.TrueQi, ResourceMedicineSetup.TrueQiPath);
        ValidateRestorative(s.SpiritTonic, DemoAttribute.SpiritEnergy, ResourceMedicineSetup.SpiritEnergyPath);
        if (s.TrueQiTonic is { } qi && s.SpiritTonic?.ItemId == qi.ItemId)
            throw new InvalidDataException("Resource medicines have duplicate items.");

        void ValidateRestorative(ResourceMedicine? tonic, DemoAttribute resource, string path)
        {
            if (tonic is null) return;
            if (w.DemoAttributes?.Attributes.Any(rule => rule.Id == resource) != true ||
                resource == DemoAttribute.SpiritEnergy && w.DemoAttributes.SpiritRestMultiplier is null ||
                tonic.Amount is <= 0 or > 100 || tonic.MinimumPharmacyLevel is < 0 or > 1000 ||
                s.AlternateOintment(tonic.ItemId) is not null || tonic.ItemId is "ointment" or "bleeding-powder" ||
                s.Recipes.Count(recipe => recipe.Output == tonic.ItemId && recipe.Skill == LifeSkillKind.Pharmacy && recipe.Slot is null) != 1)
                throw new InvalidDataException($"{path}: invalid restorative medicine.");
        }
        var processed = s.Work.Select(work => work.Intent.Id).Concat(s.Receipts.Select(receipt => receipt.ActionId))
            .ToHashSet(StringComparer.Ordinal);
        processed.IntersectWith(w.ProcessedIntentIds);
        if(s.Work.Select(t=>t.Intent.Id).Distinct().Count()!=s.Work.Count||s.Work.Select(t=>t.Intent.ActorId).Distinct().Count()!=s.Work.Count||s.Work.Any(t=>(t.DueAtSeconds is {} deadline?deadline<w.Time!.DiscreteEvents!.WorldTime:t.DueTick<=w.Clock.Tick)||!processed.Contains(t.Intent.Id)||!w.Characters.Any(a=>a.Id==t.Intent.ActorId)||!LifeActions.IsWork(t.Intent.Kind)||
            !DemoInjuries.ValidTreatment(w, t.Intent.Kind == ActionKind.TreatSevereInjury, t.InjuryTreatment) ||
            !t.Inputs.OrderBy(p=>p.Key).SequenceEqual(LifeActions.Inputs(w,t.Intent,t.InjuryTreatment).OrderBy(p=>p.Key))||t.Inputs.Any(p=>Inventory.Balance(w,ActionExecutor.Escrow(t.Intent.Id),p.Key)!=p.Value)))throw new InvalidDataException("Invalid life work reservation");
        if (s.Receipts.Count > 0)
        {
            var production = w.Ledger.Where(entry => entry.From == "$life-production")
                .ToLookup(entry => entry.ActionId, StringComparer.Ordinal);
            if (s.Receipts.Select(r => r.ActionId).Distinct().Count() != s.Receipts.Count ||
                s.Receipts.Any(r => r.Tick < 0 || r.Tick > w.Clock.Tick || !processed.Contains(r.ActionId) ||
                    !s.Recipes.Any(d => d.Id == r.RecipeId && (r.Output == (d.Slot is null ? d.Output : "gear:" + r.ActionId) ||
                        d.CookingGrades?.Any(grade => grade.ItemId == r.Output) == true)) ||
                    !w.Characters.Any(a => a.Id == r.ActorId) ||
                    production[r.ActionId].Count(entry => entry.To == r.ActorId && entry.ResourceId == r.Output &&
                        entry.Quantity == 1 && entry.Tick == r.Tick) != 1))
                throw new InvalidDataException("Invalid life production receipt");
        }
        if(s.Equipment.Select(g=>g.Id).Distinct().Count()!=s.Equipment.Count||s.Equipment.Any(g=>!Enum.IsDefined(g.Quality)||EquipmentSlots.Destinations(g.Slot).Count==0||g.Id!="gear:"+g.ActionId||
            (!s.Receipts.Any(r=>r.ActionId==g.ActionId&&r.Output==g.Id&&r.RecipeId==g.DefinitionId)&&!(g.Quality==EquipmentQuality.Ordinary&&w.ExternalMarket?.Receipts.Any(r=>r.Kind==ActionKind.ExternalMarketBuy&&r.Id==g.ActionId&&r.DeliveredItemId==g.Id&&r.ItemId==g.DefinitionId&&r.Quantity==1)==true))||!w.Items.Any(i=>i.Id==g.Id)))throw new InvalidDataException("Invalid crafted equipment provenance");
        foreach(var g in s.Equipment)
        {
            var r=s.Recipes.Single(r=>r.Id==g.DefinitionId);double m=g.Quality==EquipmentQuality.Superior?o.SuperiorMultiplier:g.Quality==EquipmentQuality.Fine?o.FineMultiplier:1;
            if(g.Slot!=r.Slot||g.Attack!=(int)Math.Floor(r.Attack*m)||g.Defense!=(int)Math.Floor(r.Defense*m)||
                EquipmentCustody.Total(w,g.Id)!=1)throw new InvalidDataException("Invalid equipment stats or ownership");
        }
        foreach(var a in w.Characters)
        {
            var gear = s.Equipment.Where(g => EquipmentSlots.Contains(a,g.Id)).ToArray();
            bool ValidSlot(EquipmentSlot slot, string id) => gear.Any(g => g.Id == id && EquipmentSlots.Destinations(g.Slot).Contains(slot));
            if (a.CraftedWeaponId is { } weapon && (!ValidSlot(EquipmentSlot.MainHand, weapon) || a.EquippedWeaponId is not null) ||
                a.EquippedArmorId is { } armor && !ValidSlot(EquipmentSlot.UpperBody, armor) ||
                a.AdditionalEquipment is { } additional &&
                (additional.Values.Distinct(StringComparer.Ordinal).Count() != additional.Count ||
                 additional.Any(entry => entry.Key is EquipmentSlot.MainHand or EquipmentSlot.UpperBody || !ValidSlot(entry.Key, entry.Value))) ||
                EquipmentSlots.OffHandLocked(a,s) && EquipmentSlots.Equipped(a,EquipmentSlot.OffHand) is not null ||
                gear.Any(g => Inventory.Balance(w,a.Id,g.Id) != 1) ||
                a.EquipmentAttackBonus != gear.Where(g => EquipmentCondition.Intact(w,g.Id)).Sum(g => g.Attack) ||
                a.EquipmentDefenseBonus != gear.Where(g => EquipmentCondition.Intact(w,g.Id)).Sum(g => g.Defense))
                throw new InvalidDataException("Invalid equipped life item");
        }
        if(s.Effects.Select(e=>e.Id).Distinct().Count()!=s.Effects.Count||s.Effects.Select(e=>e.ActorId).Distinct().Count()!=s.Effects.Count||s.Effects.Any(e=>e.Remaining<1||e.Remaining>w.LifeSkillRules.BleedingPowderRounds||e.Healing!=w.LifeSkillRules.BleedingPowderHealing/w.LifeSkillRules.BleedingPowderRounds||!w.Characters.Any(a=>a.Id==e.ActorId)||
            e.BattleId is null&&(w.Time?.IndependentRecoveryEvents==true?e.NextAtSeconds is null||e.NextAtSeconds<w.Time.DiscreteEvents!.WorldTime:e.NextTick<=w.Clock.Tick)||e.BattleId is not null&&(w.BoardBattle?.Id!=e.BattleId||w.BoardBattle.Phase!=BoardBattlePhase.Active||e.NextRound<=w.BoardBattle.Round)))throw new InvalidDataException("Invalid medicine effect timing");
        if (s.Effects.Any(effect => !DemoCombatMedicine.ValidBonus(w, effect)))
            throw new InvalidDataException("Invalid combat medicine amplification");
        if(s.CombatUses.Select(u=>(u.BattleId,u.ActorId,u.Round)).Distinct().Count()!=s.CombatUses.Count||s.CombatUses.Any(u=>u.Round<1||!w.Characters.Any(a=>a.Id==u.ActorId)))throw new InvalidDataException("Invalid combat medicine use");
    }
}
