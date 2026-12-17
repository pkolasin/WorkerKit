using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using WorkerKit.Abstractions.Security;
using WorkerKit.Hosting.Configuration;

namespace WorkerKit.Mcp;

/// <summary>Writes the effective configuration with secret values masked.</summary>
internal static class McpConfigurationDocument
{
    public static string Write(IConfiguration configuration, OptionsSectionCatalog catalog, IRedactor redactor)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(redactor);
        var keys = new List<string>();
        if (catalog.Sections.Count == 0)
        {
            Collect(configuration, keys);
        }
        else
        {
            keys.AddRange(catalog.LeafKeys(configuration));
            var secrets = new List<string>();
            Collect(configuration, secrets);
            foreach (var key in secrets)
            {
                if (redactor.IsSecretKey(key) && !keys.Contains(key, StringComparer.Ordinal))
                {
                    keys.Add(key);
                }
            }
        }

        keys.Sort(StringComparer.Ordinal);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var key in keys)
            {
                var value = configuration[key];
                writer.WriteString(key, redactor.IsSecretKey(key) ? redactor.Mask(value) : redactor.Redact(value));
            }

            writer.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return Encoding.UTF8.GetString(stream.ToArray()).ReplaceLineEndings("\n");
    }

    private static void Collect(IConfiguration section, List<string> keys)
    {
        foreach (var child in section.GetChildren())
        {
            if (child.Value is not null && !string.IsNullOrEmpty(child.Path))
            {
                keys.Add(child.Path);
            }

            Collect(child, keys);
        }
    }
}
