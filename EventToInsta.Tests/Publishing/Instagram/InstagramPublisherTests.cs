using System.Net;
using EventToInsta.Publishing;
using EventToInsta.Publishing.Instagram;
using EventToInsta.Rendering;

namespace EventToInsta.Tests.Publishing.Instagram;

public class InstagramPublisherTests
{
    private static readonly byte[] JpegA = [0xFF, 0xD8, 0x01, 0xFF, 0xD9];
    private static readonly byte[] JpegB = [0xFF, 0xD8, 0x02, 0xFF, 0xD9];

    private static StoryPost Post(string key = "jugend-result-2026-12-12") =>
        new(key, [new RenderedStory("a.jpg", JpegA), new RenderedStory("b.jpg", JpegB)]);

    private sealed class Setup
    {
        public required GraphFake Graph { get; init; }
        public required MemoryBlobStore Media { get; init; }
        public required MemoryBlobStore State { get; init; }
        public required InstagramPublisher Publisher { get; init; }
        public required List<string> Log { get; init; }
        public required List<TimeSpan> Delays { get; init; }
    }

    private static Setup Create(Func<Call, HttpResponseMessage>? respond = null, MemoryBlobStore? state = null)
    {
        var graph = new GraphFake(respond ?? GraphFake.HappyPath());
        var media = new MemoryBlobStore();
        state ??= new MemoryBlobStore();
        var log = new List<string>();
        var delays = new List<TimeSpan>();
        var publisher = new InstagramPublisher(
            new HttpClient(graph),
            new InstagramApiOptions("1784", InstagramApiOptions.InstagramLoginHost, "v25.0"),
            _ => Task.FromResult("tok en"),
            new BucketMediaHost(media, "media-bucket"),
            new PublishLedger(state, () => new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero)),
            log.Add,
            (d, _) => { delays.Add(d); return Task.CompletedTask; });
        return new Setup { Graph = graph, Media = media, State = state, Publisher = publisher, Log = log, Delays = delays };
    }

    [Fact]
    public async Task Publish_TwoImages_ContainerStatusPublishEach()
    {
        var s = Create();

        await s.Publisher.PublishAsync(Post());

        Assert.Equal(
            new[]
            {
                "POST /v25.0/1784/media", "GET /v25.0/c1", "POST /v25.0/1784/media_publish",
                "POST /v25.0/1784/media", "GET /v25.0/c2", "POST /v25.0/1784/media_publish",
            },
            s.Graph.Calls.Select(c => $"{c.Method} {c.Path}"));

        var create = s.Graph.Calls[0];
        Assert.Equal("STORIES", create.Form["media_type"]);
        Assert.StartsWith("https://storage.googleapis.com/media-bucket/stories/", create.Form["image_url"]);
        Assert.EndsWith("-a.jpg", create.Form["image_url"]);
        Assert.Equal("tok en", create.Form["access_token"]);
        Assert.Equal("c1", s.Graph.Calls[2].Form["creation_id"]);
        Assert.Contains("fields=status_code", s.Graph.Calls[1].Query);
    }

    [Fact]
    public async Task Publish_DeletesHostedImagesAndRecordsLedger()
    {
        var s = Create();

        await s.Publisher.PublishAsync(Post());

        Assert.Empty(s.Media.Objects);
        var ledger = s.State.Text(PublishLedger.ObjectName);
        Assert.Contains("jugend-result-2026-12-12-a", ledger);
        Assert.Contains("jugend-result-2026-12-12-b", ledger);
    }

    [Fact]
    public async Task Publish_SecondImageFails_RetryPostsOnlyMissingImage()
    {
        var state = new MemoryBlobStore();
        var happy = GraphFake.HappyPath();
        var creates = 0;
        var first = Create(call =>
            call.Path.EndsWith("/media") && ++creates == 2
                ? GraphFake.Json("""{"error":{"message":"Rate limit","code":4}}""", HttpStatusCode.BadRequest)
                : happy(call), state);

        var e = await Assert.ThrowsAsync<UploadFailedException>(() => first.Publisher.PublishAsync(Post()));
        Assert.Contains("b.jpg", e.Message);
        Assert.Contains("Rate limit (Code 4)", e.Message);
        Assert.Empty(first.Media.Objects);

        var retry = Create(state: state);
        await retry.Publisher.PublishAsync(Post());

        var urls = retry.Graph.Calls.Where(c => c.Path.EndsWith("/media")).Select(c => c.Form["image_url"]).ToList();
        Assert.Single(urls);
        Assert.EndsWith("-b.jpg", urls[0]);
    }

    [Fact]
    public async Task Publish_ContainerInProgress_PollsUntilFinished()
    {
        var happy = GraphFake.HappyPath();
        var checks = 0;
        var s = Create(call => call.Method == HttpMethod.Get && ++checks < 3
            ? GraphFake.Json("""{"status_code":"IN_PROGRESS"}""")
            : happy(call));

        await s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)]));

        Assert.Equal(3, s.Graph.Calls.Count(c => c.Method == HttpMethod.Get));
        Assert.Equal(new[] { InstagramPublisher.StatusInterval, InstagramPublisher.StatusInterval }, s.Delays);
    }

    [Fact]
    public async Task Publish_ContainerError_FailsWithoutPublish()
    {
        var happy = GraphFake.HappyPath();
        var s = Create(call => call.Method == HttpMethod.Get ? GraphFake.Json("""{"status_code":"ERROR"}""") : happy(call));

        var e = await Assert.ThrowsAsync<UploadFailedException>(
            () => s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)])));

        Assert.Contains("ERROR", e.Message);
        Assert.DoesNotContain(s.Graph.Calls, c => c.Path.EndsWith("/media_publish"));
        Assert.Empty(s.Media.Objects);
        Assert.False(s.State.Objects.ContainsKey(PublishLedger.ObjectName));
    }

    [Fact]
    public async Task Publish_ContainerNeverFinishes_GivesUp()
    {
        var happy = GraphFake.HappyPath();
        var s = Create(call => call.Method == HttpMethod.Get ? GraphFake.Json("""{"status_code":"IN_PROGRESS"}""") : happy(call));

        await Assert.ThrowsAsync<UploadFailedException>(
            () => s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)])));

        Assert.Equal(InstagramPublisher.MaxStatusChecks, s.Graph.Calls.Count(c => c.Method == HttpMethod.Get));
    }

    [Fact]
    public async Task Publish_ErrorMessage_NeverContainsToken()
    {
        var s = Create(_ => GraphFake.Json("<html>Bad Gateway</html>", HttpStatusCode.BadGateway));

        var e = await Assert.ThrowsAsync<UploadFailedException>(
            () => s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)])));

        Assert.Contains("HTTP 502", e.Message);
        Assert.DoesNotContain("tok", e.Message);
    }

    [Fact]
    public async Task Publish_LedgerNotSaved_WarnsAndCountsAsPublished()
    {
        var state = new MemoryBlobStore { FailWrites = 3 };
        var s = Create(state: state);

        await s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)]));

        Assert.Contains(s.Log, l => l.StartsWith("Warnung") && l.Contains("k-a"));
        Assert.Single(s.Graph.Calls, c => c.Path.EndsWith("/media_publish"));
    }

    [Fact]
    public async Task Publish_LedgerNotSavedForFirstImage_SecondSaveContainsBoth()
    {
        var state = new MemoryBlobStore { FailWrites = 3 };
        var s = Create(state: state);

        await s.Publisher.PublishAsync(Post("k"));

        Assert.Contains("k-a", state.Text(PublishLedger.ObjectName));
        Assert.Contains("k-b", state.Text(PublishLedger.ObjectName));
    }

    /// <summary>media_publish scheitert mit <paramref name="fail"/>; danach meldet der Container <paramref name="statusAfter"/>.</summary>
    private static Func<Call, HttpResponseMessage> PublishFails(Func<HttpResponseMessage> fail, string statusAfter)
    {
        var happy = GraphFake.HappyPath();
        var tried = false;
        return call =>
        {
            if (call.Path.EndsWith("/media_publish"))
            {
                tried = true;
                return fail();
            }
            return tried && call.Method == HttpMethod.Get ? GraphFake.Json($$"""{"status_code":"{{statusAfter}}"}""") : happy(call);
        };
    }

    public static TheoryData<string> UnclearFailures => ["http502", "timeout", "connection"];

    private static HttpResponseMessage Fail(string kind) => kind switch
    {
        "timeout" => throw new TaskCanceledException("timeout"),
        "connection" => throw new HttpRequestException("weg"),
        _ => GraphFake.Json("<html>Bad Gateway</html>", HttpStatusCode.BadGateway),
    };

    [Theory]
    [MemberData(nameof(UnclearFailures))]
    public async Task Publish_UnclearErrorButPublished_CountsAsPublished(string kind)
    {
        var s = Create(PublishFails(() => Fail(kind), "PUBLISHED"));

        await s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)]));

        Assert.Single(s.Graph.Calls, c => c.Path.EndsWith("/media_publish"));
        Assert.Contains("k-a", s.State.Text(PublishLedger.ObjectName));
    }

    [Theory]
    [MemberData(nameof(UnclearFailures))]
    public async Task Publish_ErrorAndNotPublished_Fails(string kind)
    {
        var s = Create(PublishFails(() => Fail(kind), "FINISHED"));

        await Assert.ThrowsAsync<UploadFailedException>(
            () => s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)])));

        Assert.Equal(1 + InstagramPublisher.PublishedChecks, s.Graph.Calls.Count(c => c.Method == HttpMethod.Get));
        Assert.False(s.State.Objects.ContainsKey(PublishLedger.ObjectName));
        Assert.Empty(s.Media.Objects);
    }

    [Fact]
    public async Task Publish_CancelledDuringMediaPublish_StillRecordsImage()
    {
        using var cts = new CancellationTokenSource();
        var happy = GraphFake.HappyPath();
        var s = Create(call =>
        {
            if (call.Path.EndsWith("/media_publish")) cts.Cancel();
            return happy(call);
        });

        await s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("a.jpg", JpegA)]), cts.Token);

        Assert.Contains("k-a", s.State.Text(PublishLedger.ObjectName));
    }

    [Fact]
    public async Task Publish_KeyFollowsImageIdentity_NotPosition()
    {
        // Wiederholungslauf mit geänderter Liste: ein neues Bild vorne darf nicht als das alte gelten.
        var state = new MemoryBlobStore();
        await Create(state: state).Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("b.jpg", JpegB)]));

        var s = Create(state: state);
        await s.Publisher.PublishAsync(new StoryPost("k", [new RenderedStory("new.jpg", JpegA), new RenderedStory("b.jpg", JpegB)]));

        var create = Assert.Single(s.Graph.Calls, c => c.Path.EndsWith("/media"));
        Assert.EndsWith("-new.jpg", create.Form["image_url"]);
    }

    [Fact]
    public async Task Publish_DuplicateFileNames_ThrowsBeforeAnyCall()
    {
        var s = Create();

        await Assert.ThrowsAsync<ArgumentException>(() => s.Publisher.PublishAsync(
            new StoryPost("k", [new RenderedStory("a.jpg", JpegA), new RenderedStory("a.jpg", JpegB)])));

        Assert.Empty(s.Graph.Calls);
    }
}
