namespace Scrap;

public sealed record LastFmAccount(string Username, string SessionKey)
{
    public const int MaxAccounts = 5;
    public string Id => Username.ToLowerInvariant();

    /// The accounts with `account` added, or its session key updated if it's already saved. Null when the list is full.
    public static List<LastFmAccount>? Adding(LastFmAccount account, IReadOnlyList<LastFmAccount> accounts, int limit = MaxAccounts)
    {
        var result = accounts.ToList();
        var index = result.FindIndex(a => a.Id == account.Id);
        if (index >= 0) { result[index] = account; return result; }
        if (result.Count >= limit) return null;
        result.Add(account);
        return result;
    }
}
