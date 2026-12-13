namespace Cultivation.Domain;

public sealed record DemoSpiritDepositRules(int MinimumLevel, int FirstGradeReserve, int GradeMultiplier)
{
    public const string ConfigurationPath = "world/playable-demo-spirit-deposits.json";

    public void Validate()
    {
        if (MinimumLevel is < 1 or > 30 || FirstGradeReserve is < 1 or > 100_000 || GradeMultiplier is < 1 or > 10)
            throw new InvalidDataException($"{ConfigurationPath}: invalid geological level or reserve");
    }

    public long Reserve(int grade)
    {
        long amount = FirstGradeReserve;
        for (int rank = 1; rank < grade; rank++)
        {
            if (amount > long.MaxValue / GradeMultiplier)
                throw new InvalidDataException($"{ConfigurationPath}: grade reserve is too large");
            amount *= GradeMultiplier;
        }
        return amount;
    }
}

public sealed record SpiritDeposit(string Id, HexCoord Cell, HexCoord Geology, int Grade, long InitialStock);

public sealed class DemoSpiritDepositsState
{
    public required DemoSpiritDepositRules Rules { get; init; }
    public List<SpiritDeposit> Deposits { get; init; } = [];
}
