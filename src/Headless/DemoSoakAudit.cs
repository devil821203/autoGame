using System.Text.Json;

namespace Cultivation.Headless;

public static class DemoSoakAudit
{
    public static void Run(string output, ulong seed, int days)
    {
        if (days < 1) throw new ArgumentOutOfRangeException(nameof(days));
        string root = Path.Combine(output, $"seed-{seed}");
        long previousSeconds = 0, secondsPerDay = 0, previousDecisions = 0;
        int minimumPopulation = int.MaxValue, maximumPopulation = 0;
        int minimumResidents = int.MaxValue, maximumResidents = 0;
        int daysWithoutDecisions = 0, daysWithoutEcologyGroups = 0;
        int? firstOrderFillDay = null, firstMarketTradeDay = null;
        int? lastOrderFillDay = null;
        int daysWithOrderFills = 0, longestOrderFillGap = 0;
        var resources = new SortedDictionary<string, DemoResourceAudit.ResourceTotals>(StringComparer.Ordinal);
        for (int day = 1; day <= days; day++)
        {
            string path = Path.Combine(root, $"day-{day:D6}.json");
            using var report = JsonDocument.Parse(File.ReadAllBytes(path));
            var row = report.RootElement;
            long seconds = row.GetProperty("WorldSeconds").GetInt64();
            if (day == 1) secondsPerDay = seconds;
            if (secondsPerDay <= 0 || seconds - previousSeconds != secondsPerDay ||
                row.GetProperty("Day").GetInt32() != day || row.GetProperty("Seed").GetUInt64() != seed)
                throw new InvalidDataException($"Discontinuous Demo soak report: {path}");
            previousSeconds = seconds;
            long decisions = row.GetProperty("Decisions").GetInt64();
            if (decisions < previousDecisions) throw new InvalidDataException($"Decision count decreased: {path}");
            if (decisions == previousDecisions) daysWithoutDecisions++;
            previousDecisions = decisions;
            int residents = row.GetProperty("LivingResidents").GetInt32();
            int population = row.GetProperty("Settlements").EnumerateArray().Sum(s => s.GetProperty("Population").GetInt32());
            minimumPopulation = Math.Min(minimumPopulation, population);
            maximumPopulation = Math.Max(maximumPopulation, population);
            minimumResidents = Math.Min(minimumResidents, residents);
            maximumResidents = Math.Max(maximumResidents, residents);
            if (row.GetProperty("Ecology") is { ValueKind: JsonValueKind.Array } ecology &&
                !ecology.EnumerateArray().Any(group => group.GetProperty("Count").GetInt64() > 0))
                daysWithoutEcologyGroups++;
            if (row.GetProperty("LastTrades").GetArrayLength() > 0) firstMarketTradeDay ??= day;
            if (row.GetProperty("LastOrderBookFills") is { ValueKind: JsonValueKind.Array } fills)
            {
                bool tradedToday = false;
                foreach (var fill in fills.EnumerateArray())
                {
                    long at = fill.GetProperty("AtSeconds").GetInt64();
                    if (at < 0 || at > seconds) throw new InvalidDataException($"Invalid fill time: {path}");
                    tradedToday |= at > seconds - secondsPerDay || day == 1 && at == 0;
                }
                if (tradedToday)
                {
                    firstOrderFillDay ??= day;
                    lastOrderFillDay = day;
                    daysWithOrderFills++;
                }
            }
            longestOrderFillGap = Math.Max(longestOrderFillGap, day - lastOrderFillDay.GetValueOrDefault());
            if (day == days)
                foreach (var entry in row.GetProperty("Resources").Deserialize<DemoResourceAudit.ResourceTotals[]>()!)
                    resources.Add(entry.Item,entry);
        }
        Console.WriteLine(JsonSerializer.Serialize(new {
            Seed=seed, Days=days, WorldSeconds=previousSeconds, Decisions=previousDecisions, DaysWithoutDecisions=daysWithoutDecisions,
            LivingResidents=new { Minimum=minimumResidents, Maximum=maximumResidents },
            SettlementPopulation=new { Minimum=minimumPopulation, Maximum=maximumPopulation },
            DaysWithoutPositiveEcologyGroup=daysWithoutEcologyGroups, FirstMarketTradeDay=firstMarketTradeDay,
            FirstOrderFillDay=firstOrderFillDay, LastOrderFillDay=lastOrderFillDay,
            DaysWithOrderFills=daysWithOrderFills, LongestConsecutiveDaysWithoutOrderFills=longestOrderFillGap,
            ClosingDaysWithoutOrderFills=days-lastOrderFillDay.GetValueOrDefault(), ClosingResources=resources.Values
        }));
    }
}
