using Cultivation.Domain;

namespace Cultivation.Simulation;

internal sealed class VillageRecruitmentQuota
{
    private readonly Dictionary<string, int> reserves = new(StringComparer.Ordinal);
    private int common;

    internal VillageRecruitmentQuota(int slots, IReadOnlyList<RecruitmentInfluence> influence)
    {
        Int128 total = 0;
        foreach (var share in influence) total += share.Points;
        if (total == 0)
        {
            common = slots;
            return;
        }

        var ranked = influence.Select(share =>
        {
            Int128 scaled = (Int128)share.Points * slots;
            return (share.OrganizationId, Slots: (int)(scaled / total), Remainder: scaled % total);
        }).OrderByDescending(share => share.Remainder)
            .ThenBy(share => share.OrganizationId, StringComparer.Ordinal).ToArray();
        int remainder = slots - ranked.Sum(share => share.Slots);
        for (int i = 0; i < ranked.Length; i++)
        {
            var share = ranked[i];
            int reserved = share.Slots + (i < remainder ? 1 : 0);
            if (share.OrganizationId is { } organization) reserves.Add(organization, reserved);
            else common = reserved;
        }
    }

    internal int Available(string organizationId) => common + reserves.GetValueOrDefault(organizationId);

    internal bool TryUse(string organizationId)
    {
        int reserved = reserves.GetValueOrDefault(organizationId);
        if (reserved > 0) reserves[organizationId] = reserved - 1;
        else if (common > 0) common--;
        else return false;
        return true;
    }
}
