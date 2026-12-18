using MomentumCommandCenterV2.API.MarketData.AutoScan;
using Xunit;

namespace MomentumCommandCenterV2.Tests;

/// <summary>
/// TYPE: ReadyWatchSoundMuteTests
/// PURPOSE: Proves the Dashboard mute for the READY watcher's spoken alerts: off by default, kept on disk across a new store
/// (an MCC restart), shown in the snapshot, and reversible.
/// WHEN CALLED: By xUnit.
/// </summary>
public sealed class ReadyWatchSoundMuteTests
{
    /// <summary>PURPOSE: A new store is not muted. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void NewStore_IsNotMuted()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-mute-").FullName;
        try
        {
            var store = new ReadyWatchStore(Path.Combine(folder, "ready.jsonl"));
            Assert.False(store.SoundMuted);
            Assert.False(store.Snapshot(DateTimeOffset.UtcNow).SoundMuted);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>PURPOSE: A mute survives a restart and can be undone. WHEN CALLED: By xUnit.</summary>
    [Fact]
    public void Mute_SurvivesNewStore_AndUnmuteClearsIt()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-mute-").FullName;
        try
        {
            var path = Path.Combine(folder, "ready.jsonl");
            new ReadyWatchStore(path).SetSoundMuted(true);

            var restarted = new ReadyWatchStore(path);
            Assert.True(restarted.SoundMuted);
            Assert.True(restarted.Snapshot(DateTimeOffset.UtcNow).SoundMuted);

            restarted.SetSoundMuted(false);
            Assert.False(restarted.SoundMuted);
            Assert.False(new ReadyWatchStore(path).SoundMuted);
        }
        finally { Directory.Delete(folder, true); }
    }
}
