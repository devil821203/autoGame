namespace Cultivation.Domain;

public static class PrivateHomeStorage
{
    public const string Prefix = "$home-storage:";
    public static bool IsAccount(string account) => account.StartsWith(Prefix, StringComparison.Ordinal);
    public static string Account(string owner, string buildingId) =>
        FormattableString.Invariant($"{Prefix}{owner.Length}:{owner}:{buildingId}");
}
