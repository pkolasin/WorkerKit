namespace WorkerKit.Abstractions.Security;

/// <summary>Display mask for one secret field. The same rules are used by <see cref="IRedactor.Mask"/>.</summary>
public static class SecretMask
{
    /// <summary>
    /// Masks <paramref name="value"/> for display. Empty is <c>(empty)</c>. A value of 4 characters or fewer is <c>****</c>.
    /// A longer value keeps its first two and last two characters.
    /// </summary>
    /// <param name="value">Field value. Null is masked as <c>(empty)</c>.</param>
    /// <returns>The masked field.</returns>
    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return "(empty)";
        }

        if (value.Length <= 4)
        {
            return "****";
        }

        return string.Concat(value.AsSpan(0, 2), "****", value.AsSpan(value.Length - 2, 2));
    }
}
