using System.Numerics;

namespace Cultivation.Domain;

public sealed record DemoExperienceCurve(string Name,int BaseExperience,int LevelNumerator,int LevelDenominator,
    int LayerNumerator,int LayerDenominator)
{
    public const string ConfigurationPath="cultivation/playable-demo-experience-candidates.json";
    public const string SelectionPath = "cultivation/playable-demo-experience-curve.json";

    public void Validate(int levelsPerLayer)
    {
        if (string.IsNullOrWhiteSpace(Name) || levelsPerLayer <= 0 || BaseExperience <= 0 ||
            LevelDenominator <= 0 || LevelNumerator <= LevelDenominator || LevelNumerator > 1000 ||
            LayerDenominator <= 0 || LayerNumerator <= LayerDenominator || LayerNumerator > 1000 ||
            (long)BaseExperience * (LevelNumerator - LevelDenominator) < LevelDenominator)
            throw new InvalidDataException($"{ConfigurationPath}: invalid name, base experience or level and layer ratios");
    }

    public long Threshold(long level, int levelsPerLayer)
    {
        if (level < 0) throw new ArgumentOutOfRangeException(nameof(level));
        if (level == 0) return BaseExperience;
        long layers = level / levelsPerLayer;
        // Reject out-of-range levels before exponentiating. Exact rational arithmetic
        // still decides the result near the long limit and at rounding boundaries.
        double magnitude = Math.Log(BaseExperience) + level * Math.Log((double)LevelNumerator / LevelDenominator) +
            layers * Math.Log((double)LayerNumerator / LayerDenominator);
        if (magnitude > Math.Log(long.MaxValue) + 1) throw new OverflowException("Experience threshold exceeds Int64");
        int exponent = checked((int)level);
        int layerExponent = checked((int)layers);
        BigInteger numerator = BaseExperience * BigInteger.Pow(LevelNumerator, exponent) * BigInteger.Pow(LayerNumerator, layerExponent);
        BigInteger denominator = BigInteger.Pow(LevelDenominator, exponent) * BigInteger.Pow(LayerDenominator, layerExponent);
        return (long)((numerator + denominator - 1) / denominator);
    }

    public IEnumerable<BigInteger> Thresholds(int levelsPerLayer)
    {
        Validate(levelsPerLayer);
        BigInteger numerator=BaseExperience, denominator=1, previous=0;
        int level=1;
        while(true)
        {
            BigInteger threshold=(numerator+denominator-1)/denominator;
            if(threshold<=previous) throw new InvalidDataException($"{ConfigurationPath}: rounded thresholds must strictly increase");
            yield return threshold;
            previous=threshold;
            numerator*=LevelNumerator;
            denominator*=LevelDenominator;
            if(level==levelsPerLayer)
            {
                numerator*=LayerNumerator;
                denominator*=LayerDenominator;
                level=0;
            }
            var gcd=BigInteger.GreatestCommonDivisor(numerator,denominator);
            numerator/=gcd;
            denominator/=gcd;
            level++;
        }
    }
}
