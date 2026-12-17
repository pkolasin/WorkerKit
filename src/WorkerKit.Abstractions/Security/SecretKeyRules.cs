namespace WorkerKit.Abstractions.Security;

/// <summary>
/// Name rules for a secret configuration key. The last <c>:</c> segment is tested.
/// A segment is secret when it contains ConnectionString, Password, Secret, Token, or Credential,
/// when it contains Authorization and does not name a URL, or when it is a key name.
/// A key name is <c>Key</c>, a known suffix such as <c>ApiKey</c>, or a longer name whose <c>Key</c> suffix
/// starts with an uppercase <c>K</c>, such as <c>AccountKey</c> or <c>LicenseKey</c>.
/// PrimaryKey, ForeignKey, PartitionKey, and other identifier names are not secret.
/// </summary>
public static class SecretKeyRules
{
    private static readonly string[] NonSecretKeys =
    [
        "PrimaryKey",
        "ForeignKey",
        "PartitionKey",
        "SortKey",
        "RowKey",
        "PublicKey",
        "KeyName",
        "KeyId",
        "Keyboard",
        "CacheKey",
        "IdempotencyKey",
        "RoutingKey",
    ];

    private static readonly string[] SecretKeySuffixes =
    [
        "ApiKey",
        "AccessKey",
        "PrivateKey",
        "SigningKey",
        "EncryptionKey",
        "ClientKey",
        "SubscriptionKey",
    ];

    /// <summary>
    /// True when the last segment of <paramref name="key"/> is a secret name.
    /// This method does not see keys marked on an <see cref="IRedactor"/>.
    /// </summary>
    /// <param name="key">Configuration key. The last <c>:</c> segment is tested.</param>
    /// <returns>True when the name matches a secret pattern.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty or whitespace.</exception>
    public static bool IsSecret(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var segment = key.Split(':')[^1];
        if (Contains(segment, "ConnectionString")
            || Contains(segment, "Password")
            || Contains(segment, "Secret")
            || Contains(segment, "Token")
            || Contains(segment, "Credential"))
        {
            return true;
        }

        if (Contains(segment, "Authorization")
            && !EndsWith(segment, "Url")
            && !EndsWith(segment, "Uri")
            && !EndsWith(segment, "Endpoint")
            && !EndsWith(segment, "Address"))
        {
            return true;
        }

        if (IsListed(segment, NonSecretKeys))
        {
            return false;
        }

        if (segment.Equals("Key", StringComparison.OrdinalIgnoreCase)
            || segment.Equals("ApiKey", StringComparison.OrdinalIgnoreCase)
            || EndsWithAny(segment, SecretKeySuffixes)
            || HasUppercaseKeySuffix(segment))
        {
            return true;
        }

        return false;
    }

    /// <summary>
    /// True for <c>AccountKey</c> and <c>LICENSEKEY</c>. <c>Monkey</c> ends with the letters "key"
    /// but that boundary letter is lowercase, so it is not a key name.
    /// </summary>
    private static bool HasUppercaseKeySuffix(string segment)
    {
        if (segment.Length <= 3 || !segment.EndsWith("Key", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return char.IsUpper(segment[^3]);
    }

    private static bool Contains(string segment, string value) =>
        segment.Contains(value, StringComparison.OrdinalIgnoreCase);

    private static bool EndsWith(string segment, string value) =>
        segment.EndsWith(value, StringComparison.OrdinalIgnoreCase);

    private static bool EndsWithAny(string segment, string[] suffixes)
    {
        foreach (var suffix in suffixes)
        {
            if (EndsWith(segment, suffix))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsListed(string segment, string[] names)
    {
        foreach (var name in names)
        {
            if (segment.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
