namespace WorkerKit.Abstractions.Security;

/// <summary>
/// Masks secret configuration values. The host builds one from configuration.
/// <see cref="Mask"/> formats a single secret field. <see cref="Redact"/> removes known secret values from free text.
/// </summary>
public interface IRedactor
{
    /// <summary>
    /// True when <paramref name="key"/> matches a secret name or was marked with <see cref="MarkKey"/>.
    /// </summary>
    /// <param name="key">Configuration key. The last <c>:</c> segment is what the name rules test.</param>
    /// <returns>True when the key should be masked.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty or whitespace.</exception>
    bool IsSecretKey(string key);

    /// <summary>Records <paramref name="key"/> as a secret even when its name does not match a pattern.</summary>
    /// <param name="key">Configuration key to mask.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is empty or whitespace.</exception>
    void MarkKey(string key);

    /// <summary>
    /// Records <paramref name="value"/> so <see cref="Redact"/> replaces it. The value must be at least 4 characters.
    /// </summary>
    /// <param name="value">Secret text to remove from later output.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is empty, whitespace, or shorter than 4 characters.</exception>
    void MarkValue(string value);

    /// <summary>
    /// Formats one secret field for display. Empty is <c>(empty)</c>. A value of 4 characters or fewer is <c>****</c>.
    /// A longer value keeps its first two and last two characters.
    /// </summary>
    /// <param name="value">Secret field value. Null and empty are masked as <c>(empty)</c>.</param>
    /// <returns>The masked field.</returns>
    string Mask(string? value);

    /// <summary>
    /// Replaces known secret values in <paramref name="text"/> with <c>****</c>.
    /// JSON escaping of those values is replaced as well. Null returns an empty string.
    /// </summary>
    /// <param name="text">Text that may contain a secret.</param>
    /// <returns>Text with known secrets removed.</returns>
    string Redact(string? text);
}
