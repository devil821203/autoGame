using System.Numerics;

namespace Cultivation.Domain;

public sealed record DemoExperienceCurve(string Name,int BaseExperience,int LevelNumerator,int LevelDenominator,
    int LayerNumerator,int LayerDenominator)
{
    public const string ConfigurationPath="cultivation/playable-demo-experience-candidates.json";

    public IEnumerable<BigInteger> Thresholds(int levelsPerLayer)
    {
        if(levelsPerLayer<=0 || BaseExperience<=0 || LevelDenominator<=0 || LevelNumerator<=LevelDenominator ||
            LayerDenominator<=0 || LayerNumerator<=LayerDenominator)
            throw new InvalidDataException($"{ConfigurationPath}: invalid levels per layer, BaseExperience or level/layer ratio");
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
