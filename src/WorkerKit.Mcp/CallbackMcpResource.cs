using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace WorkerKit.Mcp;

internal sealed class CallbackMcpResource : McpServerResource
{
    private readonly ResourceTemplate _template;
    private readonly Func<CancellationToken, Task<string>> _read;

    public CallbackMcpResource(
        string uri,
        string name,
        string description,
        string mimeType,
        Func<CancellationToken, Task<string>> read)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(read);
        _template = new ResourceTemplate
        {
            UriTemplate = uri,
            Name = name,
            Description = description,
            MimeType = mimeType,
        };
        _read = read;
    }

    public override ResourceTemplate ProtocolResourceTemplate => _template;

    public override IReadOnlyList<object> Metadata { get; } = [];

    public override bool IsMatch(string uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        return string.Equals(uri, _template.UriTemplate, StringComparison.Ordinal);
    }

    public override async ValueTask<ReadResourceResult> ReadAsync(
        RequestContext<ReadResourceRequestParams> request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var text = await _read(cancellationToken).ConfigureAwait(false);
        return new ReadResourceResult
        {
            Contents =
            [
                new TextResourceContents
                {
                    Uri = _template.UriTemplate,
                    MimeType = _template.MimeType,
                    Text = text,
                },
            ],
        };
    }
}
