using System.Text;
using EventToInsta.Publishing.Instagram;

namespace EventToInsta.Tests.Publishing.Instagram;

public class PublishLedgerTests
{
    [Fact]
    public async Task Add_PrunesEntriesOlderThanRetention()
    {
        var store = new MemoryBlobStore();
        var now = new DateTimeOffset(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);
        await new PublishLedger(store, () => now).AddAsync("old");

        now = now + PublishLedger.Retention + TimeSpan.FromHours(1);
        await new PublishLedger(store, () => now).AddAsync("new");

        var ledger = new PublishLedger(store, () => now);
        Assert.True(await ledger.ContainsAsync("new"));
        Assert.False(await ledger.ContainsAsync("old"));
    }

    [Fact]
    public async Task Load_InvalidJson_Throws()
    {
        var store = new MemoryBlobStore();
        store.Objects[PublishLedger.ObjectName] = Encoding.UTF8.GetBytes("{kaputt");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new PublishLedger(store, () => DateTimeOffset.UtcNow).ContainsAsync("k"));
    }
}
