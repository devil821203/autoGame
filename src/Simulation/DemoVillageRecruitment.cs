using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Cultivation.Domain;

namespace Cultivation.Simulation;

public static class DemoVillageRecruitment
{
    public static (int MinimumAge, int MaximumAge)? LocalCandidateAge(WorldState world, string actorId, string settlementId)
    {
        if (world.DemoVillageRecruitment?.Rules.Assessment is not { } assessment ||
            world.SettlementDailyEconomy?.Ages is not { } ages ||
            world.Organizations.SingleOrDefault(organization => organization.LeaderId == actorId) is not { } owner ||
            world.Settlements.SingleOrDefault(town => town.Id == settlementId) is not { } settlement ||
            LocalSlots(world, actorId, settlement) is not { } slots || slots.Used >= slots.Total ||
            !SettlementDemographics.HasIdleWorker(settlement) || !HasAvailableQuota(world, settlement, owner.Id))
            return null;

        var actor = world.Characters.Single(person => person.Id == actorId);
        var senses = world.DemoAttributes?.Attributes.Single(attribute => attribute.Id == DemoAttribute.Senses);
        bool perceptive = senses is not null &&
            DemoAttributeCalculator.Value(world, actor, senses).EffectiveValue >= assessment.ExactPerception;
        bool medicallyTrained = world.LifeSkillRules is { } lifeRules && actor.LifeSkills is { } skills &&
            LifeSkillCalculator.Level(skills, LifeSkillKind.Medicine, lifeRules) >= assessment.ExactMedicineLevel;
        long window = Window(world, world.Clock.Tick);
        var resident = owner.ClanIdentity is null ? null : DemoClanLineage.FindResidentCandidate(world, owner, settlement, ages, window);
        if (owner.ClanIdentity is not null && resident is null) return null;
        int age = resident is null ? Candidate(world, settlement, ages, window, slots.Used).Age :
            DemoClanLineage.ResidentAge(world, resident, settlement.Id, world.Clock.Tick)!.Value;
        if (perceptive || medicallyTrained) return (age, age);
        int lower = ages.WorkingAge + (age - ages.WorkingAge) / assessment.AgeBandYears * assessment.AgeBandYears;
        return (lower, Math.Min(ages.RetirementAge - 1, lower + assessment.AgeBandYears - 1));
    }

    internal static void EnableFresh(WorldState world, GameConfiguration config)
    {
        var rules = config.Read<DemoVillageRecruitmentRules>(DemoVillageRecruitmentRules.ConfigurationPath);
        rules.Validate();
        OrganizationLaborActions.EnableMembers(world, config);
        var members = world.MemberRecruitmentRules!;
        world.MemberRecruitmentRules = members with { Options = members.Options with { MemberCost = rules.MemberCost } };
        world.DemoVillageRecruitment = new() { Rules = rules };
    }

    public static (int Used, int Total)? LocalSlots(WorldState world, string actorId, SettlementState settlement)
    {
        if (world.DemoVillageRecruitment is not { } state || world.Time is null ||
            !IsPresent(world, actorId, settlement))
            return null;
        var latest = state.Attempts.LastOrDefault(attempt => attempt.SettlementId == settlement.Id &&
            attempt.Window == Window(world, world.Clock.Tick));
        return latest is null
            ? (0, Slots(state.Rules, Idle(settlement), settlement.Level))
            : (latest.Slot + 1, Math.Min(latest.SlotsAtOpening, Capacity(state.Rules, settlement.Level)));
    }

    public static int? LocalAvailableSlots(WorldState world, string actorId, SettlementState settlement)
    {
        if (world.DemoVillageRecruitment?.Rules.AllocateByInfluence != true ||
            !IsPresent(world, actorId, settlement) ||
            world.Organizations.SingleOrDefault(organization => organization.LeaderId == actorId) is not { } owner)
            return null;
        var slots = LocalSlots(world, actorId, settlement)!.Value;
        return Math.Max(0, Math.Min(slots.Total - slots.Used, EffectiveQuota(world, settlement).Available(owner.Id)));
    }

    internal static bool KnowsExhaustedSlots(WorldState world, CharacterState actor, SettlementState settlement)
    {
        long window = Window(world, world.Clock.Tick);
        return world.DemoVillageRecruitment!.Attempts.LastOrDefault(attempt => attempt.RecruiterId == actor.Id &&
            attempt.SettlementId == settlement.Id && attempt.Window == window) is { } previous &&
            previous.Slot + 1 >= previous.SlotsAtOpening;
    }

    internal static string? ValidateOrder(WorldState world, ActionIntent intent)
    {
        if (intent.Quantity != 1 || intent.DurationTicks != 0 || intent.MissionId is not null || intent.ResourceId != "recruit" ||
            intent.OrganizationId is not { } owner || world.Organizations.SingleOrDefault(org =>
                org.Id == owner && org.LeaderId == intent.ActorId) is not { } organization)
            return "需由現任組織首領提出一次招募。";
        var settlement = world.Settlements.SingleOrDefault(town => town.Id == intent.TargetId);
        if (settlement is null || LocalSlots(world, intent.ActorId, settlement) is not { } slots)
            return "須親自抵達聚落。";
        if (slots.Used >= slots.Total || !SettlementDemographics.HasIdleWorker(settlement))
            return "此聚落目前沒有可用的共同招募名額。";
        if (!HasAvailableQuota(world, settlement, owner)) return "本組織目前沒有可用的村落招募配額。";
        if (organization.ClanIdentity is not null && (world.SettlementDailyEconomy?.Ages is not { } ages ||
            DemoClanLineage.FindResidentCandidate(world, organization, settlement, ages, Window(world, world.Clock.Tick)) is null))
            return "此聚落目前沒有符合家姓、親代及人口資格的世家候選人。";
        int members = world.Characters.Count(actor => actor.OrganizationId == owner);
        if (members >= OrganizationCapacity.MemberLimit(world, owner) ||
            world.OrganizationPolicies.Any(policy => policy.OrganizationId == owner && members >= policy.MaximumMembers))
            return "已達組織成員上限。";
        if (world.MemberRecruitmentRules is not { } member || Inventory.Balance(world, owner, "spirit-stone") < member.Options.MemberCost)
            return "組織資金不足以支付成員招募。";
        return null;
    }

    internal static DemoVillageRecruitmentAttempt Attempt(WorldState world, SettlementState settlement, ActionIntent intent,
        CharacterState recruiter)
    {
        var rules = world.DemoVillageRecruitment!.Rules;
        var ages = world.SettlementDailyEconomy!.Ages!;
        long window = Window(world, world.Clock.Tick);
        var latest = world.DemoVillageRecruitment.Attempts.LastOrDefault(attempt =>
            attempt.SettlementId == settlement.Id && attempt.Window == window);
        int slot = latest is null ? 0 : latest.Slot + 1;
        int opening = latest?.IdleWorkersAtOpening ?? Idle(settlement);
        int reputation = (int)Math.Clamp(recruiter.Reputation, -20, 20);
        var organization = world.Organizations.Single(org => org.Id == intent.OrganizationId);
        var resident = organization.ClanIdentity is null ? null :
            DemoClanLineage.FindResidentCandidate(world, organization, settlement, ages, window) ??
                throw new InvalidDataException("Validated clan recruitment lost its resident candidate.");
        var (age, roll) = resident is null ? Candidate(world, settlement, ages, window, slot) :
            (DemoClanLineage.ResidentAge(world, resident, settlement.Id, world.Clock.Tick)!.Value,
                ConsentRoll(world, settlement.Id, window, slot));
        var attempt = new DemoVillageRecruitmentAttempt(intent.Id, settlement.Id, intent.OrganizationId!, recruiter.Id,
            world.Clock.Tick, world.NextSequence, window, slot, latest?.SlotsAtOpening ?? Slots(rules, opening, settlement.Level), opening, age,
            reputation, Consent(rules, reputation), roll, settlement.Population,
            world.SettlementPopulationGrowth.Any(row => row.SettlementId == settlement.Id && row.Tick == world.Clock.Tick))
        {
            OpeningInfluence = rules.AllocateByInfluence && slot == 0 ? ReadInfluence(settlement) : null,
            OpeningSettlementLevel = rules.ExtraSlotsPerSettlementLevel > 0 && slot == 0 ? settlement.Level : null,
            ClanPersonId = resident?.Id
        };
        world.DemoVillageRecruitment.Attempts.Add(attempt);
        if (attempt.Accepted)
            SettlementDemographics.RemoveIdleWorker(settlement, ages, age);
        ActionExecutor.Emit(world, intent.Id, attempt.Accepted ? "VillageRecruitmentAccepted" : "VillageRecruitmentDeclined", settlement.Id);
        if (attempt.Accepted) EventDecisions.SettlementPlanningChanged(world, settlement);
        return attempt;
    }

    internal static void ValidateHistory(WorldState world)
    {
        if (world.DemoVillageRecruitment is not { } state) return;
        if (world.HexMap?.Regional is null || world.Time is null || world.MemberRecruitmentRules is null ||
            world.SettlementDailyEconomy?.Ages is not { } ages || state.Attempts is null || state.Rules is null)
            throw new InvalidDataException("Incomplete Demo village recruitment state");
        state.Rules.Validate();
        if (state.Attempts.Any(attempt => attempt is null) ||
            world.MemberRecruitments.Select(member => member.Id).Distinct(StringComparer.Ordinal).Count() != world.MemberRecruitments.Count)
            throw new InvalidDataException("Invalid village offer or duplicate member");
        if (world.MemberRecruitmentRules.Options.MemberCost != state.Rules.MemberCost)
            throw new InvalidDataException("Inconsistent village member fee");
        if (state.Attempts.Count == 0)
        {
            if (world.MemberRecruitments.Count != 0) throw new InvalidDataException("A recruit has no village offer");
            return;
        }

        var towns = world.Settlements.ToDictionary(settlement => settlement.Id, StringComparer.Ordinal);
        var organizations = world.Organizations.ToDictionary(organization => organization.Id, StringComparer.Ordinal);
        var expectedActions = state.Attempts.Select(attempt => attempt.Id).ToHashSet(StringComparer.Ordinal);
        var processed = world.ProcessedIntentIds.Where(expectedActions.Contains).ToHashSet(StringComparer.Ordinal);
        var joined = world.MemberRecruitments.ToDictionary(receipt => receipt.Id, StringComparer.Ordinal);
        var events = world.Events.Where(item => item.Kind is "VillageRecruitmentAccepted" or "VillageRecruitmentDeclined")
            .ToLookup(item => item.ActionId, StringComparer.Ordinal);
        var attempts = new HashSet<string>(StringComparer.Ordinal);
        foreach (var window in state.Attempts.GroupBy(row => (row.SettlementId, row.Window)))
        {
            int slot = 0;
            var offeredClanResidents = new HashSet<string>(StringComparer.Ordinal);
            var first = window.First();
            int opening = first.IdleWorkersAtOpening;
            if (!towns.TryGetValue(first.SettlementId, out var town) ||
                (state.Rules.ExtraSlotsPerSettlementLevel == 0 ? first.OpeningSettlementLevel is not null
                    : first.OpeningSettlementLevel is not { } level || !RankPlausible(world, town, level, first.Tick)))
                throw new InvalidDataException("Invalid settlement level opening the village recruitment window.");
            int openingSlots = Slots(state.Rules, opening, first.OpeningSettlementLevel ?? 1);
            VillageRecruitmentQuota? quota = null;
            if (state.Rules.AllocateByInfluence)
            {
                var shares = first.OpeningInfluence;
                if (shares is null || shares.Any(share => share is null) || shares.Count(share => share.OrganizationId is null) != 1 ||
                    shares.Select(share => share.OrganizationId).Distinct(StringComparer.Ordinal).Count() != shares.Length ||
                    shares.Any(share => share.Points < 0 || share.OrganizationId is { } ownerId &&
                        !world.Organizations.Any(org => org.Id == ownerId)))
                    throw new InvalidDataException("Invalid opening recruitment influence.");
                quota = new(openingSlots, shares);
            }
            foreach (var row in window)
            {
                if (opening <= 0 || row.IdleWorkersAtOpening != opening || row.SlotsAtOpening != openingSlots ||
                    row.Slot != 0 && row.OpeningSettlementLevel is not null ||
                    (row.Slot != 0 || quota is null) && row.OpeningInfluence is not null || quota?.TryUse(row.OrganizationId) == false ||
                    !attempts.Add(row.Id) || !processed.Contains(row.Id) ||
                    !world.Characters.Any(actor => actor.Id == row.RecruiterId) ||
                    !organizations.TryGetValue(row.OrganizationId, out var organization) ||
                    row.ClanPersonId is { } personId && !offeredClanResidents.Add(personId) ||
                    !DemoClanLineage.MatchesResidentOffer(world, organization, row, joined.GetValueOrDefault(row.Id)) ||
                    row.Tick < 0 || row.Tick > world.Clock.Tick || row.Window != Window(world, row.Tick) ||
                    row.Slot != slot++ || row.Slot >= row.SlotsAtOpening || !SettlementDemographics.IsWorkingAge(ages, row.Age) ||
                    row.PopulationBefore <= 0 || row.Reputation is < -20 or > 20 || row.ConsentPercent != Consent(state.Rules, row.Reputation) ||
                    row.Roll != ConsentRoll(world, row.SettlementId, row.Window, row.Slot) ||
                    events[row.Id].Count() != 1 || !events[row.Id].Any(item => item.Tick == row.Tick && item.Sequence == row.Sequence &&
                        item.Detail == row.SettlementId && item.Kind == (row.Accepted ? "VillageRecruitmentAccepted" : "VillageRecruitmentDeclined")) ||
                    (row.Accepted ? !joined.Remove(row.Id, out var receipt) || receipt.SettlementId != row.SettlementId ||
                        receipt.OrganizationId != row.OrganizationId || receipt.Tick != row.Tick : joined.ContainsKey(row.Id)))
                    throw new InvalidDataException("Invalid village recruitment, shared quota or consent");
            }
        }
        if (joined.Count != 0 || events.Any(group => !attempts.Contains(group.Key)))
            throw new InvalidDataException("Unbacked village recruitment");
    }

    private static RecruitmentInfluence[] ReadInfluence(SettlementState settlement) =>
        SettlementInfluenceShare.Read(settlement).Select(share => new RecruitmentInfluence(share.OrganizationId, share.Points)).ToArray();

    private static bool HasAvailableQuota(WorldState world, SettlementState settlement, string owner) =>
        world.DemoVillageRecruitment?.Rules.AllocateByInfluence != true || EffectiveQuota(world, settlement).Available(owner) > 0;

    private static VillageRecruitmentQuota EffectiveQuota(WorldState world, SettlementState settlement)
    {
        var state = world.DemoVillageRecruitment!;
        long window = Window(world, world.Clock.Tick);
        var attempts = state.Attempts.Where(row => row.SettlementId == settlement.Id && row.Window == window).ToArray();
        var opening = attempts.FirstOrDefault();
        var quota = new VillageRecruitmentQuota(opening?.SlotsAtOpening ?? Slots(state.Rules, Idle(settlement), settlement.Level),
            opening?.OpeningInfluence ?? ReadInfluence(settlement));
        foreach (var row in attempts)
            if (!quota.TryUse(row.OrganizationId)) throw new InvalidDataException("Recruitment exceeded the opening influence quota.");
        return quota;
    }

    private static bool IsPresent(WorldState world, string actorId, SettlementState settlement) =>
        world.HexMap is { } map && map.Sites.SingleOrDefault(site => site.Id == settlement.SiteId) is { } place &&
        world.Characters.SingleOrDefault(actor => actor.Id == actorId) is { Health: > 0 } person &&
        SceneSites.IsAt(map, person, place.Anchor);

    private static int Idle(SettlementState settlement) =>
        Math.Max(0, settlement.WorkingPopulation - settlement.Buildings.Sum(building => building.EmployeeCount));

    private static int Slots(DemoVillageRecruitmentRules rules, int idle, int level) =>
        (int)Math.Clamp(((long)idle + rules.IdleWorkersPerSlot - 1) / rules.IdleWorkersPerSlot, 0, Capacity(rules, level));

    private static int Capacity(DemoVillageRecruitmentRules rules, int level) =>
        (int)Math.Min(100, rules.MaximumSlots + (long)rules.ExtraSlotsPerSettlementLevel * Math.Max(0, level - 1));

    private static bool RankPlausible(WorldState world, SettlementState town, int level, long tick)
    {
        if (world.SettlementRules is not { } settlementRules ||
            level != settlementRules.InitialLevel && !settlementRules.Levels.Any(rule => rule.Level == level))
            return false;
        if (settlementRules.RankProgression is null) return level <= town.Level;
        var upgrades = town.RankUpgrades ?? [];
        var declines = town.RankDeclines ?? [];
        int before = settlementRules.InitialLevel + upgrades.Count(change => change.Tick < tick) - declines.Count(change => change.Tick < tick);
        return level >= before - declines.Count(change => change.Tick == tick) && level <= before + upgrades.Count(change => change.Tick == tick);
    }

    private static int Consent(DemoVillageRecruitmentRules rules, int reputation) =>
        Math.Clamp(rules.BaseConsentPercent + reputation, 5, 95);
    private static int ConsentRoll(WorldState world, string town, long window, int slot) =>
        (int)((ulong)CandidateRandom(world, town, window, slot).NextUInt32() * 100 >> 32);

    private static long Window(WorldState world, long tick) => tick /
        ((long)world.Time!.Rules.TicksPerDay * world.DemoVillageRecruitment!.Rules.DaysPerWindow);

    private static (int Age, int ConsentRoll) Candidate(WorldState world, SettlementState settlement, SettlementAgeRules ages,
        long window, int slot)
    {
        var random = CandidateRandom(world, settlement.Id, window, slot);
        int roll = (int)((ulong)random.NextUInt32() * 100 >> 32);
        int candidate = (int)((ulong)random.NextUInt32() * (uint)settlement.WorkingPopulation >> 32);
        foreach (var cohort in settlement.ResidentsByAge!.Where(group => SettlementDemographics.IsWorkingAge(ages, group.Key)))
        {
            candidate -= cohort.Value;
            if (candidate < 0) return (cohort.Key, roll);
        }
        throw new InvalidDataException($"Working-age recruitment cohort is missing for {settlement.Id}.");
    }

    private static SeededRandom CandidateRandom(WorldState world, string town, long window, int slot)
    {
        var key = FormattableString.Invariant($"village-recruitment:{world.HexMap!.Regional!.Seed}:{town}:{window}:{slot}");
        ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return new SeededRandom(hash == 0 ? 1 : hash);
    }
}
