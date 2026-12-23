using System.Text.Json;
using Microsoft.Extensions.Primitives;
using WorkerKit.Hosting.Configuration;

namespace WorkerKit.Hosting.Security;

/// <summary>
/// <see cref="IRedactor"/> built from configuration. Secret keys contribute their values.
/// <see cref="IRedactor.MarkKey"/> and <see cref="IRedactor.MarkValue"/> add more.
/// Values are captured when this object is created, when a key or value is marked, and when
/// configuration reloads, so <see cref="IRedactor.Redact"/> does not read configuration itself.
/// Values captured earlier stay known after a reload, so a rotated secret is still redacted
/// while older log lines or files that contain the previous value are processed.
/// </summary>
public sealed class ConfigurationRedactor : IRedactor, IDisposable
{
    private readonly IConfiguration _configuration;
    private readonly OptionsSectionCatalog _catalog;
    private readonly HashSet<string> _markedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _values = [];
    private readonly object _gate = new();

    /// <summary>Captures secret values from <paramref name="configuration"/> and marks on <paramref name="catalog"/>.</summary>
    /// <param name="configuration">Configuration whose secret leaves are captured.</param>
    /// <param name="catalog">Catalog whose <see cref="OptionsSectionCatalog.MarkSecret"/> keys are secret.</param>
    /// <exception cref="ArgumentNullException"><paramref name="configuration"/> or <paramref name="catalog"/> is null.</exception>
    public ConfigurationRedactor(IConfiguration configuration, OptionsSectionCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(catalog);
        _configuration = configuration;
        _catalog = catalog;
        Capture();
        _reloadRegistration = ChangeToken.OnChange(() => _configuration.GetReloadToken(), OnReload);
    }

    private readonly IDisposable? _reloadRegistration;
    private bool _disposed;

    /// <inheritdoc />
    public bool IsSecretKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        if (_catalog.IsSecretKey(key))
        {
            return true;
        }

        lock (_gate)
        {
            return _markedKeys.Contains(key);
        }
    }

    /// <inheritdoc />
    public void MarkKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        lock (_gate)
        {
            _markedKeys.Add(key);
        }

        _catalog.MarkSecret(key);
        TryAddConfiguredValue(key);
    }

    /// <inheritdoc />
    public void MarkValue(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        if (value.Length < 4)
        {
            throw new ArgumentException("A secret value must be at least 4 characters.", nameof(value));
        }

        AddValue(value);
    }

    /// <inheritdoc />
    public string Mask(string? value) => SecretMask.Mask(value);

    /// <inheritdoc />
    public string Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? "";
        }

        string[] secrets;
        lock (_gate)
        {
            if (_values.Count == 0)
            {
                return text;
            }

            secrets = _values.ToArray();
        }

        Array.Sort(secrets, static (left, right) => right.Length.CompareTo(left.Length));
        foreach (var secret in secrets)
        {
            text = text.Replace(secret, "****", StringComparison.Ordinal);
            var escaped = JsonEncodedText.Encode(secret).ToString();
            if (!string.Equals(escaped, secret, StringComparison.Ordinal))
            {
                text = text.Replace(escaped, "****", StringComparison.Ordinal);
            }
        }

        return text;
    }

    /// <summary>Stops listening for configuration reloads.</summary>
    /// <remarks>
    /// The host disposes this object with the service provider. Values captured so far stay available,
    /// so <see cref="Redact"/> keeps working after disposal.
    /// </remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        _reloadRegistration?.Dispose();
    }

    private void OnReload()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
        }

        Capture();
        string[] marked;
        lock (_gate)
        {
            marked = [.. _markedKeys];
        }

        foreach (var key in marked)
        {
            TryAddConfiguredValue(key);
        }
    }

    private void Capture()
    {
        try
        {
            Collect(_configuration);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A provider can be disposed or fail while it reloads, for example a database source that is briefly unreachable.
            // A reload callback must not throw, so keep the values captured earlier.
        }
    }

    private void Collect(IConfiguration node)
    {
        foreach (var child in node.GetChildren())
        {
            if (child.Value is { Length: > 0 } value && IsSecretKey(child.Path) && IncludeAutomatic(value))
            {
                AddValue(value);
            }

            Collect(child);
        }
    }

    private void TryAddConfiguredValue(string key)
    {
        try
        {
            var value = _configuration[key];
            if (value is { Length: >= 4 })
            {
                AddValue(value);
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void AddValue(string value)
    {
        lock (_gate)
        {
            if (!_values.Contains(value, StringComparer.Ordinal))
            {
                _values.Add(value);
            }
        }
    }

    private static bool IncludeAutomatic(string value)
    {
        if (value.Length < 4 || string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return value.ToLowerInvariant() switch
        {
            "true" or "false" or "none" or "null" or "default" or "****" => false,
            _ => true,
        };
    }
}
