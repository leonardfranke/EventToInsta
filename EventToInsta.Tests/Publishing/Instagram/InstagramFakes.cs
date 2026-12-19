using System.Net;
using System.Text;
using EventToInsta.Publishing.Instagram;

namespace EventToInsta.Tests.Publishing.Instagram;

internal sealed class MemoryBlobStore : IBlobStore
{
    public Dictionary<string, byte[]> Objects { get; } = [];
    public int FailWrites { get; set; }

    public Task<byte[]?> ReadAsync(string name, CancellationToken ct = default) =>
        Task.FromResult(Objects.TryGetValue(name, out var b) ? b : null);

    public Task WriteAsync(string name, byte[] content, string contentType, CancellationToken ct = default)
    {
        if (FailWrites > 0)
        {
            FailWrites--;
            throw new IOException("Bucket nicht erreichbar");
        }
        Objects[name] = content;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string name, CancellationToken ct = default)
    {
        Objects.Remove(name);
        return Task.CompletedTask;
    }

    public string Text(string name) => Encoding.UTF8.GetString(Objects[name]);
}

internal sealed record Call(HttpMethod Method, string Path, string Query, Dictionary<string, string> Form);

/// <summary>Antwortet per Funktion auf jeden Aufruf; zeichnet Methode, Pfad, Query und Formularfelder auf.</summary>
internal sealed class GraphFake(Func<Call, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<Call> Calls { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var form = new Dictionary<string, string>();
        if (request.Content is not null)
        {
            var body = await request.Content.ReadAsStringAsync(ct);
            foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                form[Uri.UnescapeDataString(kv[0])] = Uri.UnescapeDataString(kv[1].Replace('+', ' '));
            }
        }
        var call = new Call(request.Method, request.RequestUri!.AbsolutePath, request.RequestUri.Query, form);
        Calls.Add(call);
        return respond(call);
    }

    public static HttpResponseMessage Json(string json, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>Normaler Ablauf: Container c1, c2 …, Status FINISHED, Publish liefert m1, m2 ….</summary>
    public static Func<Call, HttpResponseMessage> HappyPath()
    {
        var containers = 0;
        var media = 0;
        return call => call.Path switch
        {
            var p when p.EndsWith("/media") => Json($$"""{"id":"c{{++containers}}"}"""),
            var p when p.EndsWith("/media_publish") => Json($$"""{"id":"m{{++media}}"}"""),
            _ => Json("""{"status_code":"FINISHED","id":"x"}"""),
        };
    }
}
