using System.Net;
using EventToInsta.Publishing.Instagram;

namespace EventToInsta.Tests.Publishing.Instagram;

public class InstagramTokenStoreTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private static (InstagramTokenStore, GraphFake, List<string>) Create(MemoryBlobStore store, Func<DateTimeOffset> now,
        Func<Call, HttpResponseMessage>? respond = null)
    {
        var refreshes = 0;
        var graph = new GraphFake(respond ?? (_ => GraphFake.Json($$"""{"access_token":"fresh{{++refreshes}}","expires_in":5184000}""")));
        var log = new List<string>();
        return (new InstagramTokenStore(store, new HttpClient(graph), now, log.Add), graph, log);
    }

    [Fact]
    public async Task NotRefreshable_ReturnsSeedWithoutCalls()
    {
        var store = new MemoryBlobStore();
        var (tokens, graph, _) = Create(store, () => T0);

        Assert.Equal("seed", await tokens.GetAsync("seed", refreshable: false));
        Assert.Empty(graph.Calls);
        Assert.Empty(store.Objects);
    }

    [Fact]
    public async Task FirstRun_RefreshesSeedAndStoresWithoutSeed()
    {
        var store = new MemoryBlobStore();
        var (tokens, graph, _) = Create(store, () => T0);

        Assert.Equal("fresh1", await tokens.GetAsync("seed-token", refreshable: true));

        var call = Assert.Single(graph.Calls);
        Assert.Equal("/refresh_access_token", call.Path);
        Assert.Contains("grant_type=ig_refresh_token", call.Query);
        Assert.Contains("fresh1", store.Text(InstagramTokenStore.ObjectName));
        Assert.DoesNotContain("seed-token", store.Text(InstagramTokenStore.ObjectName));
    }

    [Fact]
    public async Task RecentlyRefreshed_UsesStoredTokenWithoutCall()
    {
        var store = new MemoryBlobStore();
        var now = T0;
        await Create(store, () => now).Item1.GetAsync("seed", true);

        now = T0 + TimeSpan.FromDays(3);
        var (tokens, graph, _) = Create(store, () => now);
        Assert.Equal("fresh1", await tokens.GetAsync("seed", true));
        Assert.Empty(graph.Calls);
    }

    [Fact]
    public async Task OlderThanRefreshAfter_RefreshesStoredToken()
    {
        var store = new MemoryBlobStore();
        var now = T0;
        await Create(store, () => now).Item1.GetAsync("seed", true);

        now = T0 + InstagramTokenStore.RefreshAfter + TimeSpan.FromHours(1);
        var (tokens, graph, _) = Create(store, () => now, _ => GraphFake.Json("""{"access_token":"fresh2"}"""));
        Assert.Equal("fresh2", await tokens.GetAsync("seed", true));
        Assert.Contains("access_token=fresh1", Assert.Single(graph.Calls).Query);
    }

    [Fact]
    public async Task NewSeed_IgnoresStoredToken()
    {
        var store = new MemoryBlobStore();
        await Create(store, () => T0).Item1.GetAsync("old-seed", true);

        var (tokens, graph, _) = Create(store, () => T0 + TimeSpan.FromDays(1), _ => GraphFake.Json("""{"access_token":"from-new"}"""));
        Assert.Equal("from-new", await tokens.GetAsync("new-seed", true));
        Assert.Contains("access_token=new-seed", Assert.Single(graph.Calls).Query);
    }

    [Fact]
    public async Task SaveFails_WarnsAndUsesRefreshedTokenWithoutSecondRefresh()
    {
        var store = new MemoryBlobStore { FailWrites = 1 };
        var (tokens, graph, log) = Create(store, () => T0);

        await tokens.KeepFreshAsync("seed", true);

        Assert.Equal("fresh1", await tokens.GetAsync("seed", true));
        Assert.Single(graph.Calls);
        Assert.Contains(log, l => l.StartsWith("Warnung") && l.Contains(InstagramTokenStore.ObjectName));
    }

    [Fact]
    public async Task KeepFresh_WithoutPosting_RefreshesOldToken()
    {
        var store = new MemoryBlobStore();
        var now = T0;
        await Create(store, () => now).Item1.KeepFreshAsync("seed", true);

        now = T0 + InstagramTokenStore.RefreshAfter + TimeSpan.FromHours(1);
        var (tokens, graph, _) = Create(store, () => now, _ => GraphFake.Json("""{"access_token":"fresh2"}"""));
        await tokens.KeepFreshAsync("seed", true);

        Assert.Single(graph.Calls);
        Assert.Contains("fresh2", store.Text(InstagramTokenStore.ObjectName));
    }

    [Fact]
    public async Task KeepFresh_StoreNotReadable_OnlyWarns()
    {
        var log = new List<string>();
        var tokens = new InstagramTokenStore(new UnreadableStore(), new HttpClient(new GraphFake(_ => GraphFake.Json("{}"))), () => T0, log.Add);

        await tokens.KeepFreshAsync("seed", true);

        Assert.Contains(log, l => l.Contains("nicht geprüft"));
    }

    private sealed class UnreadableStore : IBlobStore
    {
        public Task<byte[]?> ReadAsync(string name, CancellationToken ct = default) => throw new IOException("Bucket nicht erreichbar");
        public Task WriteAsync(string name, byte[] content, string contentType, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteAsync(string name, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public async Task RefreshFails_WarnsAndKeepsCurrentToken()
    {
        var store = new MemoryBlobStore();
        var (tokens, _, log) = Create(store, () => T0,
            _ => GraphFake.Json("""{"error":{"message":"Token too new","code":190}}""", HttpStatusCode.BadRequest));

        Assert.Equal("seed", await tokens.GetAsync("seed", true));
        Assert.Contains(log, l => l.Contains("nicht verlängert") && l.Contains("Token too new"));
        Assert.DoesNotContain(log, l => l.Contains("seed"));
        Assert.Empty(store.Objects);
    }
}
