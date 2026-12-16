using Godot;
using Cultivation.Domain;
using Cultivation.Simulation;

namespace Cultivation.Presentation;

public partial class Main
{
    private void AddPlayerPanels(Container parent,TabContainer tabs)
    {
        var split=new VSplitContainer {CustomMinimumSize=new Vector2(0,normalGame ? 420 : 560),SizeFlagsVertical=SizeFlags.ExpandFill};
        parent.AddChild(split);
        var details=new FoldableContainer {Title="角色近況"};
        split.AddChild(details);
        var scroll=new ScrollContainer {CustomMinimumSize=new Vector2(0,72),HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        details.AddChild(scroll);
        actorDetails.AutowrapMode=TextServer.AutowrapMode.WordSmart;
        actorDetails.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        scroll.AddChild(actorDetails);
        var tabViewport=new ScrollContainer {CustomMinimumSize=new Vector2(0,320),SizeFlagsVertical=SizeFlags.ExpandFill,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        split.AddChild(tabViewport);
        tabs.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        tabs.SizeFlagsVertical=SizeFlags.ExpandFill;
        tabViewport.AddChild(tabs);
        int expandedOffset=0;
        details.FoldingChanged+=folded=>
        {
            if(folded){expandedOffset=split.SplitOffsets[0];split.SplitOffsets=[0];}
            else split.SplitOffsets=[expandedOffset];
        };
        if(OS.GetCmdlineUserArgs().Contains("--player-panels-smoke"))
            Callable.From(()=>VerifyPlayerPanels(split,details,tabViewport)).CallDeferred();
    }

    private async void VerifyPlayerPanels(VSplitContainer split,FoldableContainer details,ScrollContainer tabs)
    {
        try
        {
            var role=GameConfiguration.Find().Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath)
                .Single(r=>r.Id=="wanderer") with {PlayerGoal="計畫尋找本地修行資源"};
            StartPlayableDemo("角色近況測試",73419,role);
            var world=engine.Snapshot();
            var traces=world.Time!.EventDecisions!.Traces;
            string other=world.Characters.First(a=>a.Id!=world.ControlledCharacterId).Id;
            var crystal=world.Currencies!.Single(c=>c.Kind==CurrencyKind.SpiritStone);
            world.Ledger.Add(new(world.NextSequence++,0,"preview:own-funds","$genesis",world.ControlledCharacterId,crystal.ResourceId!,7,"Genesis"));
            world.Ledger.Add(new(world.NextSequence++,0,"preview:other-funds","$genesis",other,crystal.ResourceId!,17,"Genesis"));
            world.Ledger.Add(new(world.NextSequence++,0,"preview:own-payment",world.ControlledCharacterId,other,crystal.ResourceId!,2,"FixtureTransfer"));
            traces[other]=new(other,0,[],true,"other-action",[],"他人未送達的原因");
            traces[world.ControlledCharacterId]=new(world.ControlledCharacterId,0,[],true,"own-action",[],"依本人已知藥價採買");
            engine=new SimulationEngine(world);
            Render();
            if (!actorDetails.Text.Contains($"{crystal.Name} {Inventory.Balance(world,world.ControlledCharacterId,crystal.ResourceId!)}｜") ||
                !actorDetails.Text.Contains($"錢財 {Inventory.Balance(world,world.ControlledCharacterId,"spirit-stone")}｜") ||
                !actorDetails.Text.Contains(role.ActiveGoal) || !actorDetails.Text.Contains("依本人已知藥價採買") ||
                actorDetails.Text.Contains("他人未送達的原因") || characterJournal.DisplayText.Contains("決策｜"))
                throw new InvalidOperationException("Player goal or personal decision attribution failed");
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(!actorDetails.Text.Contains("生命") || actorDetails.Text.Contains("煉丹熟練") || actorDetails.Text.Contains("財富需求") || status.Text.Contains("相容步進"))
                throw new InvalidOperationException("Player summary includes developer details or lacks health");
            float original=tabs.Size.Y;
            split.SplitOffsets=[(int)details.Size.Y+48];
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            float adjusted=tabs.Size.Y;
            if(original-adjusted<20) throw new InvalidOperationException($"No pane resizing {original}->{adjusted}");
            int offset=split.SplitOffsets[0];
            details.Fold();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(actorDetails.IsVisibleInTree() || tabs.Size.Y<=adjusted || !tabs.IsVisibleInTree())
                throw new InvalidOperationException("Folding the summary did not make space for the active panel");
            details.Expand();
            await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(!actorDetails.IsVisibleInTree() || split.SplitOffsets[0]!=offset)
                throw new InvalidOperationException("Expanding the summary lost its chosen size");
            const string studyId = "training-visibility-probe";
            var player = world.ControlledCharacterId;
            engine.Submit(new(studyId, player, player, "qi", 1, 0, DecisionSource.Player, ActionKind.MeditateQi));
            engine.AdvanceTo(engine.WorldTimeSeconds!.Value);
            var active = engine.Snapshot();
            if (!active.MortalTrainingWork.Any(work => work.Intent.Id == studyId))
                throw new InvalidOperationException("Meditation fixture did not start through the engine");
            var tabContainer = (TabContainer)mortalCultivation.GetParent();
            foreach (Control diagnostic in new Control[] { externalMarket, sectEconomy })
                if (!tabContainer.IsTabHidden(tabContainer.GetTabIdxFromControl(diagnostic)))
                    throw new InvalidOperationException($"Test scenario panel {diagnostic.Name} is accessible in player mode");
            if (tabContainer.IsTabHidden(tabContainer.GetTabIdxFromControl(gameplay)))
                throw new InvalidOperationException("The regular player trading panel is hidden");
            GD.Print("PLAYER_ECONOMY_SCOPE_PASS");
            VerifyPlayerSocialScope(engine.Snapshot());
            VerifyPlayerGovernanceScope(engine.Snapshot());
            VerifyPlayerFacilityScope(engine.Snapshot());
            tabContainer.CurrentTab = tabContainer.GetTabIdxFromControl(mortalCultivation);
            Render();
            characterAttributes.Refresh(active, engine);
            if (!characterAttributes.DisplayText.Contains($"{crystal.Name}帳務（近 2 筆，含預留與退款）｜入帳 7｜出帳 2｜變動 +5"))
                throw new InvalidOperationException("Personal finance did not use the player's own currency postings");
            var observer = active.Characters.Single(person => person.Id == player);
            var nearby = active.Characters.First(person => person.Id != player && person.RegionId == observer.RegionId &&
                HexNavigation.Position(active.HexMap!, person).DistanceTo(HexNavigation.Position(active.HexMap!, observer)) <= 1);
            characterAttributes.SelectActor(nearby.Id);
            if (characterAttributes.SelectedActorId != nearby.Id || characterAttributes.DisplayText.Contains("帳務"))
                throw new InvalidOperationException("A nearby NPC's private finance was displayed in player mode");
            characterAttributes.SelectActor(player);
            GD.Print("PLAYER_PERSONAL_FINANCE_PASS");
            foreach (string slot in new[] { "頭部", "上身", "下身", "鞋履", "主手", "副手", "飾品 1", "飾品 2" })
                if (!characterAttributes.DisplayText.Contains(slot + "：", StringComparison.Ordinal))
                    throw new InvalidOperationException($"Equipment slot is missing: {slot}");
            GD.Print("PLAYER_EQUIPMENT_SLOTS_PASS");
            if (!mortalCultivation.DetailsText.Contains("修練中") || !characterAttributes.DisplayText.Contains("修練中") ||
                mortalCultivation.DetailsText.Contains(studyId) || characterAttributes.DisplayText.Contains(studyId) ||
                !MortalCultivationPanel.Describe(active, active.Characters.Single(actor => actor.Id == player)).Contains(studyId))
                throw new InvalidOperationException("Training diagnostic visibility differs from player permissions");
            GD.Print("TRAINING_VISIBILITY_PASS progress=public diagnostics=developer");
            VerifyAutonomousPrioritiesControls();
            VerifyMedicineShortcutControls();
            VerifyHistoricalCombatScope();
            VerifyNonAggressionControls(tabContainer);
            GD.Print($"PLAYER_PANELS_PASS original={original} adjusted={adjusted} restored_offset={offset}");
            GetTree().Quit();
        }
        catch(Exception error){GD.PushError(error.ToString());GetTree().Quit(1);}
    }

    private void VerifyMedicineShortcutControls()
    {
        var original = engine;
        var world = original.Snapshot();
        string actorId = world.ControlledCharacterId;
        const string itemId = "ointment";
        if (Inventory.Balance(world, actorId, itemId) < 1)
            world.Ledger.Add(new(world.NextSequence++, world.Clock.Tick, "medicine-shortcut-smoke-stock",
                "$genesis", actorId, itemId, 1, "Genesis"));
        engine = new SimulationEngine(world);
        try
        {
            lifeSkills.Refresh(engine.Snapshot());
            var pick = (OptionButton)lifeSkills.FindChild("MedicineShortcutPick1", true, false);
            var medicine = world.Items.Single(item => item.Id == itemId);
            int option = Enumerable.Range(1, pick.ItemCount - 1).Single(index =>
                pick.GetItemText(index).StartsWith(medicine.Name + "（", StringComparison.Ordinal));
            pick.Select(option);
            pick.EmitSignal(OptionButton.SignalName.ItemSelected, option);
            var actor = engine.Snapshot().Characters.Single(person => person.Id == actorId);
            if (actor.MedicineShortcuts?.GetValueOrDefault(1) != itemId)
                throw new InvalidOperationException("The medicine shortcut control did not save its item reference.");
            GD.Print("PLAYER_MEDICINE_SHORTCUT_PASS");
        }
        finally
        {
            engine = original;
            Render();
        }
    }

    private void VerifyNonAggressionControls(TabContainer tabs)
    {
        var config = GameConfiguration.Find();
        var role = config.Read<DemoStartingRole[]>(PlayableDemoScenario.RolesPath).Single(item => item.Id == "sect-leader");
        var world = PlayableDemoScenario.Create("互不侵犯介面驗收", 73419, role, config);
        var player = world.Characters.Single(actor => actor.Id == world.ControlledCharacterId);
        int index = world.Characters.FindIndex(actor => actor.Id != player.Id && !actor.Hostile &&
            actor.OrganizationId is null && actor.MonsterKind == MonsterKind.None);
        const string nextOrganization = "neighboring-pact-ui";
        var neighbor = world.Characters[index] with
        {
            OrganizationId = nextOrganization, Position = OrganizationPosition.Leader, RegionId = player.RegionId,
            DemoLocationId = player.DemoLocationId, HexPosition = player.HexPosition
        };
        world.Characters[index] = neighbor;
        world.Organizations.Add(new(nextOrganization, "湖畔同盟", neighbor.Id, player.RegionId));
        engine = new(world);
        tabs.CurrentTab = tabs.GetTabIdxFromControl(socialPanel);
        Render();
        socialPanel.SelectTarget(neighbor.Id);
        socialPanel.Refresh(world);
        var propose = (Button)socialPanel.FindChild("ProposeNonAggression", true, false);
        if (!propose.IsVisibleInTree() || propose.Disabled || !propose.TooltipText.Contains("雙方同意"))
            throw new InvalidOperationException("Authorized proposal control was not available.");
        propose.EmitSignal(BaseButton.SignalName.Pressed);
        long step = DiscreteTime.SecondsPerStep(world);
        var pending = engine.Snapshot().SocialOffers.Single(offer => offer.Kind == SocialOfferKind.NonAggression);
        if (pending.Status != SocialOfferStatus.Pending || pending.NonAggression?.EndsAt is not null)
            throw new InvalidOperationException("The proposal bypassed recipient consent.");

        // Use a second world so the first recipient's independent movements cannot replace the consent fixture.
        engine = new(world);
        engine.Submit(new("pact-ui-incoming", neighbor.Id, player.Id, "social", 1, 0,
            DecisionSource.Npc, ActionKind.InviteNonAggression));
        engine.AdvanceTo(step);
        Render();
        var accept = (Button)socialPanel.FindChild("AcceptSocialOffer", true, false);
        if (!accept.IsVisibleInTree()) throw new InvalidOperationException("The recipient reply control is not visible.");
        accept.EmitSignal(BaseButton.SignalName.Pressed);
        var signed = engine.Snapshot();
        if (!NonAggressionPacts.Active(signed, player.OrganizationId, neighbor.OrganizationId))
            throw new InvalidOperationException($"The player reply did not settle: {notice.Text}");
        Render();
        if (!socialPanel.DetailsText.Contains("互不侵犯｜湖畔同盟｜剩餘", StringComparison.Ordinal))
            throw new InvalidOperationException("The real agreement was missing from the player's social panel.");
        GD.Print("PLAYER_NON_AGGRESSION_PASS");
    }

    private void VerifyPlayerSocialScope(WorldState sample)
    {
        var actor = sample.Characters.Single(person => person.Id == sample.ControlledCharacterId);
        var other = sample.Characters.First(person => person.Id != actor.Id);
        var remote = sample.Characters.First(person => person.Id != actor.Id && person.Id != other.Id);
        sample.SocialRules ??= new();
        sample.Characters[sample.Characters.IndexOf(remote)] = remote with
        {
            Name = "未觀察角色",
            MentorId = other.Id,
            RegionId = actor.RegionId,
            HexPosition = new(0, 0)
        };
        sample.SocialOffers.Add(new("private-fixture", remote.Id, other.Id, SocialOfferKind.Apprenticeship, 903));
        sample.SocialOffers.Add(new("own-fixture", other.Id, actor.Id, SocialOfferKind.Cooperation, 904));
        sample.Relationships.Add(new(remote.Id, other.Id, Trust: 64)
        {
            LastInteraction = new("unseen-interaction", sample.Clock.Tick, RelationshipInteractionKind.Expulsion)
        });
        sample.Relationships.Add(new(other.Id, actor.Id, Trust: 42)
        {
            LastInteraction = new("known-interaction", sample.Clock.Tick, RelationshipInteractionKind.Trade)
        });
        socialPanel.Refresh(sample);
        string value = socialPanel.DetailsText;
        if (!value.Contains("信任 42") || !value.Contains("Cooperation / Pending") || !value.Contains("最近互動 成交") ||
            value.Contains("信任 64") || value.Contains("Apprenticeship / Pending") || value.Contains("未觀察角色") || value.Contains("最近互動 驅逐"))
            throw new InvalidOperationException("Player social history exposed third-party records or hid an addressed offer");
        var choices = socialPanel.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>();
        if (choices.Any(choice => Enumerable.Range(0, choice.ItemCount).Any(index => choice.GetItemText(index) == "未觀察角色")))
            throw new InvalidOperationException("The social selector exposed a remote character");

        bool submitted = false;
        void RecordSubmission(ActionIntent _) => submitted = true;
        socialPanel.Requested += RecordSubmission;
        try { socialPanel.Command(ActionKind.AcceptSocialOffer); }
        finally { socialPanel.Requested -= RecordSubmission; }
        if (submitted) throw new InvalidOperationException("A stale offer was submitted");
        socialPanel.Refresh(engine.Snapshot());
        GD.Print("PLAYER_SOCIAL_SCOPE_PASS");
    }

    private void VerifyPlayerGovernanceScope(WorldState sample)
    {
        var actor = sample.Characters.Single(person => person.Id == sample.ControlledCharacterId);
        var member = sample.Characters.First(person => person.Id != actor.Id && person.RegionId == actor.RegionId);
        const string localId = "governance-scope-local";
        const string foreignId = "governance-scope-foreign";
        sample.Organizations.Add(new(localId, "本區測試宗門", member.Id, actor.RegionId));
        sample.Organizations.Add(new(foreignId, "外區測試宗門", RegionId: "governance-scope-unknown"));
        sample.OrganizationPolicies.Add(new(localId, true, 24, 0, false));
        sample.OrganizationPolicies.Add(new(foreignId, true, 73, 0, false));
        sample.Characters[sample.Characters.IndexOf(member)] = member with { OrganizationId = localId, Name = "未獲授權的成員" };
        sample.Ledger.Add(new(sample.NextSequence++, 0, "scope-budget", "$genesis", localId, "spirit-stone", 4242, "Genesis"));
        governancePanel.Refresh(sample);
        var orgs = governancePanel.FindChildren("*", "OptionButton", true, false).OfType<OptionButton>().First();
        int index = Enumerable.Range(0, orgs.ItemCount).Single(i => orgs.GetItemText(i) == "本區測試宗門");
        orgs.Select(index);
        governancePanel.Refresh(sample);
        string outsider = governancePanel.DisplayText;
        if (!outsider.Contains(localId) || outsider.Contains(foreignId) || outsider.Contains("4242") || outsider.Contains("未獲授權的成員"))
            throw new InvalidOperationException("Governance showed foreign policy or private organization assets");

        int orgIndex = sample.Organizations.FindIndex(o => o.Id == localId);
        sample.Organizations[orgIndex] = sample.Organizations[orgIndex] with { LeaderId = actor.Id };
        governancePanel.Refresh(sample);
        string leader = governancePanel.DisplayText;
        if (!leader.Contains("4242") || !leader.Contains("未獲授權的成員") || leader.Contains(foreignId))
            throw new InvalidOperationException("Leader lost access to own governance data");
        governancePanel.Refresh(engine.Snapshot());
        GD.Print("PLAYER_GOVERNANCE_SCOPE_PASS");
    }

    private void VerifyPlayerFacilityScope(WorldState sample)
    {
        var actor = sample.Characters.Single(person => person.Id == sample.ControlledCharacterId);
        const string ownerId = "facility-scope-local";
        sample.Organizations.Add(new(ownerId, "本區測試兌換處", RegionId: actor.RegionId));
        sample.SectFacilities = new(OrganizationId: ownerId, ReservedPills: 16, ReservedHerbs: 24);
        sample.Ledger.Add(new(sample.NextSequence++, 0, "scope-stock", "$genesis", ownerId, "herb", 6789, "Genesis"));
        sample.Events.Add(new(sample.NextSequence++, 0, "scope-personal", "SectWorkCompleted", actor.Id + ":本人工作回條"));
        sample.Events.Add(new(sample.NextSequence++, 0, "scope-foreign", "ContributionExchange", "other:他人工作回條"));
        sectFacilities.Refresh(sample);
        string outsider = sectFacilities.DisplayText;
        var reserveButton = sectFacilities.FindChildren("*", "Button", true, false).OfType<Button>()
            .Single(button => button.Text == "套用保留量");
        if (!outsider.Contains("本人工作回條") || outsider.Contains("他人工作回條") || outsider.Contains("6789") ||
            outsider.Contains("／藥草 24") || ((Control)reserveButton.GetParent()).Visible || !reserveButton.Disabled)
            throw new InvalidOperationException("Sect facilities exposed private stock, reserve controls, or another actor's work");

        int ownerIndex = sample.Organizations.FindIndex(org => org.Id == ownerId);
        sample.Organizations[ownerIndex] = sample.Organizations[ownerIndex] with { LeaderId = actor.Id };
        sample.Characters[sample.Characters.IndexOf(actor)] = actor with { OrganizationId = ownerId, Position = OrganizationPosition.Leader };
        sectFacilities.Refresh(sample);
        string leader = sectFacilities.DisplayText;
        if (!leader.Contains("6789") || !leader.Contains("／藥草 24") || leader.Contains("他人工作回條") ||
            !((Control)reserveButton.GetParent()).Visible)
            throw new InvalidOperationException("The leader could not see their own facility stock or the reserve controls");
        sectFacilities.Refresh(engine.Snapshot());
        GD.Print("PLAYER_FACILITY_SCOPE_PASS");
    }

    private void VerifyHistoricalCombatScope()
    {
        var previousWorld = engine;
        var historical = CombatScenario.Create();
        var actor = historical.Characters.Single(person => person.Id == historical.ControlledCharacterId);
        for (int index = 0; index < historical.Characters.Count; index++)
        {
            var person = historical.Characters[index];
            historical.Characters[index] = person.Id switch
            {
                "npc:00" => person with { DemoLocationId = "grove", BaseAttack = 100 },
                "bandit:strong" => person with { DemoLocationId = "grove" },
                _ => person
            };
        }
        var source = new SimulationEngine(historical);
        source.Submit(new("scope-own-combat", actor.Id, "bandit:weak", "combat", 1, 0, DecisionSource.Player, ActionKind.Engage));
        source.Submit(new("scope-other-combat", "npc:00", "bandit:strong", "combat", 1, 0, DecisionSource.Npc, ActionKind.Engage));
        if (source.Step().Count(result => result.Accepted) != 2)
            throw new InvalidOperationException("Historical combat fixtures did not start");
        for (long step = 0; step < historical.CombatRules!.RoundTicks; step++)
            source.Step();
        var saved = source.Snapshot();
        if (!saved.Events.Any(e => e.ActionId == "scope-own-combat" && e.Kind == "CombatRound") ||
            !saved.Events.Any(e => e.ActionId == "scope-other-combat" && e.Kind == "CombatRound"))
            throw new InvalidOperationException("The historical fixture had no resolved battle rounds to inspect");

        string path = ProjectSettings.GlobalizePath("user://saves/combat-scope-" + Guid.NewGuid().ToString("N") + ".json");
        new Cultivation.Persistence.JsonWorldStore().Save(path, saved);
        savePicker.EmitSignal(FileDialog.SignalName.FileSelected, path);
        string display = combatPanel.DetailsText;
        if (ReferenceEquals(previousWorld, engine) || WorldCodec.Digest(engine.Snapshot()) != WorldCodec.Digest(saved) ||
            !display.Contains("bandit:weak") || !display.Contains("CombatRound") || display.Contains("bandit:strong") ||
            display.Contains("山賊頭目") || display.Contains("撤退成功率"))
            throw new InvalidOperationException("The historical player save exposed another encounter or lost the personal encounter");
        GD.Print("PLAYER_HISTORICAL_COMBAT_SCOPE_PASS");
    }
}
