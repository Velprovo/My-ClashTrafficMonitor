using System.IO.Pipes;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using ClashTrafficMonitor.Models;

namespace ClashTrafficMonitor.Services;

public sealed class MihomoApiClient : IDisposable
{
    private readonly ClashEndpointInfo _endpoint;
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNameCaseInsensitive = true
    };

    public ClashEndpointInfo Endpoint => _endpoint;

    public MihomoApiClient(ClashEndpointInfo endpoint)
    {
        _endpoint = endpoint;
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.FromSeconds(30),
            ConnectTimeout = TimeSpan.FromSeconds(2)
        };

        if (endpoint.Kind == EndpointKind.NamedPipe)
        {
            var pipeName = endpoint.PipeName;
            handler.ConnectCallback = async (_, ct) =>
            {
                var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    await pipe.ConnectAsync(2500, ct).ConfigureAwait(false);
                    return pipe;
                }
                catch
                {
                    await pipe.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            };
        }

        _http = new HttpClient(handler)
        {
            BaseAddress = endpoint.Kind == EndpointKind.NamedPipe
                ? new Uri("http://localhost")
                : new Uri(endpoint.BaseUrl),
            Timeout = TimeSpan.FromSeconds(3)
        };

        if (!string.IsNullOrWhiteSpace(endpoint.Secret))
        {
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", endpoint.Secret);
        }
    }

    public async Task<MihomoConnectionsResponse?> GetConnectionsAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync("/connections", HttpCompletionOption.ResponseContentRead, ct)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<MihomoConnectionsResponse>(stream, JsonOpts, ct)
            .ConfigureAwait(false);
    }

    public async Task<bool> CloseConnectionAsync(string connectionId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(connectionId)) return false;
        try
        {
            using var response = await _http.DeleteAsync($"/connections/{Uri.EscapeDataString(connectionId)}", ct)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
