using System.Net;
using System.Net.Sockets;
using System.Text;
using RainWorldCompanion.Core.Backups;
using RainWorldCompanion.Core.Live;
using RainWorldCompanion.LiveProtocol;
using RWCompanion.Mod;

namespace RainWorldCompanion.Tests;

public sealed class SaveSyncBeforeLoadTests
{
    private static byte[] Save(int cycle) => SyntheticSave.SaveFile(SyntheticSave.SavePayload(slugcat: "White", cycle: cycle));

    private static void WriteOld(TempDirectory live, string name, byte[] bytes, int secondsAgo = 60)
    {
        string path = live.Resolve(name);
        File.WriteAllBytes(path, bytes);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(-secondsAgo));
    }

    [Fact]
    public void The_game_waiting_to_load_gets_the_new_save_without_the_two_check_wait()
    {
        using var world = new World();
        WriteOld(world.Live, "sav3", Save(10), 120);
        WriteOld(world.Live, "online_sav3", Save(10), 120);
        world.Sync.SetEnabled(3, true);
        world.Sync.Check();
        world.Sync.Check();

        // Left the lobby: the online file changed, and the game is about to load sav3.
        WriteOld(world.Live, "online_sav3", Save(14), 30);

        SlotAutoSyncStatus status = world.Sync.SyncNow(3, out bool wrote);

        Assert.True(wrote);
        Assert.Equal(SlotAutoSyncState.Synced, status.State);
        Assert.Equal(File.ReadAllBytes(world.Live.Resolve("online_sav3")), File.ReadAllBytes(world.Live.Resolve("sav3")));
        Assert.Single(world.Backups.ListBackups());
    }

    [Fact]
    public void A_file_written_a_moment_ago_is_not_copied_before_load()
    {
        using var world = new World();
        WriteOld(world.Live, "sav3", Save(10), 120);
        WriteOld(world.Live, "online_sav3", Save(10), 120);
        world.Sync.SetEnabled(3, true);
        world.Sync.Check();
        world.Sync.Check();

        File.WriteAllBytes(world.Live.Resolve("online_sav3"), Save(14));

        SlotAutoSyncStatus status = world.Sync.SyncNow(3, out bool wrote);

        Assert.False(wrote);
        Assert.Equal(SlotAutoSyncState.Waiting, status.State);
        Assert.Equal(Save(10), File.ReadAllBytes(world.Live.Resolve("sav3")));
    }

    [Fact]
    public void A_slot_that_is_off_is_not_synced_before_load()
    {
        using var world = new World();
        WriteOld(world.Live, "sav3", Save(10));
        WriteOld(world.Live, "online_sav3", Save(14), 30);

        SlotAutoSyncStatus status = world.Sync.SyncNow(3, out bool wrote);

        Assert.False(wrote);
        Assert.Equal(SlotAutoSyncState.Off, status.State);
        Assert.Empty(world.Backups.ListBackups());
    }

    [Fact]
    public void A_sync_cancelled_because_the_game_stopped_waiting_writes_nothing()
    {
        using var world = new World();
        WriteOld(world.Live, "sav3", Save(10), 120);
        WriteOld(world.Live, "online_sav3", Save(10), 120);
        world.Sync.SetEnabled(3, true);
        world.Sync.Check();
        world.Sync.Check();
        WriteOld(world.Live, "online_sav3", Save(14), 30);

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => world.Sync.SyncNow(3, out _, cancelled.Token));
        Assert.Equal(Save(10), File.ReadAllBytes(world.Live.Resolve("sav3")));
    }

    [Fact]
    public async Task The_game_hook_waits_for_companion_to_sync_the_slot_it_is_about_to_load()
    {
        using var world = new World();
        WriteOld(world.Live, "sav3", Save(10), 120);
        WriteOld(world.Live, "online_sav3", Save(10), 120);
        world.Sync.SetEnabled(3, true);
        world.Sync.Check();
        world.Sync.Check();
        WriteOld(world.Live, "online_sav3", Save(14), 30);

        using var link = new Link(world.Sync);
        await link.ConnectAsync();

        // The game thread is held in LoadProgression until this returns.
        string? message = await Task.Run(() => link.Transport.SyncSave(3, TimeSpan.FromSeconds(6)));

        Assert.NotNull(message);
        Assert.StartsWith("Copied online_sav3 onto sav3", message);
        Assert.Equal(File.ReadAllBytes(world.Live.Resolve("online_sav3")), File.ReadAllBytes(world.Live.Resolve("sav3")));
    }

    [Fact]
    public async Task The_game_hook_does_not_wait_for_a_slot_without_autosync()
    {
        using var world = new World();
        world.Sync.SetEnabled(3, true);
        using var link = new Link(world.Sync);
        await link.ConnectAsync();

        var timer = global::System.Diagnostics.Stopwatch.StartNew();
        string? message = link.Transport.SyncSave(2, TimeSpan.FromSeconds(6));

        Assert.Null(message);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void The_game_hook_does_not_wait_when_companion_is_not_connected()
    {
        var transport = new LiveTransport(Path.Combine(Path.GetTempPath(), "rw-live-none-" + Guid.NewGuid().ToString("N")));
        transport.Publish(new LiveSnapshot { SessionId = "session", CommandVersion = 1 });

        Assert.Null(transport.SyncSave(3, TimeSpan.FromSeconds(6)));
    }

    [Fact]
    public async Task Companion_that_takes_too_long_lets_the_game_load_and_writes_nothing()
    {
        string directory = Path.Combine(Path.GetTempPath(), "rw-live-" + Guid.NewGuid().ToString("N"));
        var cancelledInHandler = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0;
        using var server = new LiveConnectionServer(directory)
        {
            AutoSyncSlots = () => [3],
            SaveSyncHandler = (_, ct) =>
            {
                Interlocked.Exchange(ref started, 1);
                // Hold up cancellation callbacks so the handler can return before WaitAsync sees the timeout.
                ct.Register(() => Thread.Sleep(200));
                ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20));
                cancelledInHandler.TrySetResult(ct.IsCancellationRequested);
                return new LiveSaveSyncResult { Message = "late" };
            },
        };
        server.Start();
        var transport = new LiveTransport(directory);
        try
        {
            transport.Start();
            await PublishUntilConnected(transport, server);

            string? message = await Task.Run(() => transport.SyncSave(3, TimeSpan.FromSeconds(6)));

            // On a slow machine the game can stop waiting before Companion's own answer arrives.
            Assert.Contains(message, new[]
            {
                "Autosync took too long, so the game loaded the save as it was.",
                "Companion did not answer in time, so the save loaded as it was.",
            });

            // A busy machine can use up Companion's time before the handler is given a thread, and
            // then it never runs. When it did run, it was told to stop.
            if (Volatile.Read(ref started) == 1)
            {
                Assert.True(await cancelledInHandler.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            }
        }
        finally
        {
            transport.Stop();
            server.Dispose();
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task A_connection_lost_during_the_sync_lets_the_game_load_at_once()
    {
        string directory = Path.Combine(Path.GetTempPath(), "rw-live-" + Guid.NewGuid().ToString("N"));
        LiveConnectionServer? server = null;
        server = new LiveConnectionServer(directory)
        {
            AutoSyncSlots = () => [3],
            SaveSyncHandler = (_, _) =>
            {
                server!.Dispose();
                return new LiveSaveSyncResult { Message = "unreachable" };
            },
        };
        server.Start();
        var transport = new LiveTransport(directory);
        try
        {
            transport.Start();
            await PublishUntilConnected(transport, server);

            var timer = global::System.Diagnostics.Stopwatch.StartNew();
            string? message = await Task.Run(() => transport.SyncSave(3, TimeSpan.FromSeconds(30)));

            Assert.Equal("The connection to Companion stopped, so the save loaded as it was.", message);
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(10), timer.Elapsed.ToString());

            // Later loads do not wait, and each skipped sync says why.
            await Task.Delay(3500);
            timer.Restart();
            Assert.StartsWith("Companion has not answered for", transport.SyncSave(3, TimeSpan.FromSeconds(30)));
            Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1), timer.Elapsed.ToString());
        }
        finally
        {
            transport.Stop();
            server.Dispose();
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public async Task A_write_that_stalls_does_not_end_sync_before_load_for_good()
    {
        string directory = Path.Combine(Path.GetTempPath(), "rw-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var stalled = new TcpListener(IPAddress.Loopback, 0);
        stalled.Server.ReceiveBufferSize = 4096;
        stalled.Start();
        File.WriteAllText(Path.Combine(directory, "endpoint.json"),
            LiveJson.Serialize(new LiveDiscovery { Port = ((IPEndPoint)stalled.LocalEndpoint).Port, Token = "stalled" }));
        using var server = new LiveConnectionServer(directory)
        {
            AutoSyncSlots = () => [3],
            SaveSyncHandler = (_, _) => new LiveSaveSyncResult { Message = "synced" },
        };
        var transport = new LiveTransport(directory);
        try
        {
            transport.Start();
            using var client = await stalled.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(20));
            // Replies sent ahead and nothing read: the game side writes until its buffer is full and a write stalls.
            string reply = LiveJson.Serialize(new LiveCommandReply { Token = "stalled" }) + "\n";
            await client.GetStream().WriteAsync(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(reply, 300))));
            for (int i = 0; i < 100 && !stalled.Pending(); i++)
            {
                transport.Publish(new LiveSnapshot { SessionId = "session", CommandVersion = 1, GameInstallPath = new string('x', 200_000) });
                await Task.Delay(200);
            }

            server.Start();
            await PublishUntilConnected(transport, server);

            Assert.Equal("synced", await Task.Run(() => transport.SyncSave(3, TimeSpan.FromSeconds(6))));
        }
        finally
        {
            transport.Stop();
            stalled.Stop();
            Directory.Delete(directory, true);
        }
    }

    // Publishes as the game does, so the server's 3 second heartbeat never drops the connection
    // while a slow test machine runs other tests.
    private static async Task PublishUntilConnected(LiveTransport transport, LiveConnectionServer server)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (server.Status != LiveConnectionStatus.Connected && DateTime.UtcNow < deadline)
        {
            transport.Publish(new LiveSnapshot { SessionId = "session", CommandVersion = 1 });
            await Task.Delay(100);
        }

        Assert.Equal(LiveConnectionStatus.Connected, server.Status);

        // A few more exchanges, so a reply with the autosync slots has arrived.
        for (int i = 0; i < 5; i++)
        {
            transport.Publish(new LiveSnapshot { SessionId = "session", CommandVersion = 1 });
            await Task.Delay(100);
        }
    }

    private sealed class World : IDisposable
    {
        private readonly TempDirectory _backupRoot = new("backups");
        private readonly TempDirectory _state = new("autosync");

        public World()
        {
            Live = new TempDirectory("live");
            Backups = new BackupService(Live.Path, _backupRoot.Path, FakeGameDetector.Running(), "1.0.0-test");
            Sync = new SlotAutoSync(Backups.SlotCopies, Path.Combine(_state.Path, "state.json"));
        }

        public TempDirectory Live { get; }

        public BackupService Backups { get; }

        public SlotAutoSync Sync { get; }

        public void Dispose()
        {
            Live.Dispose();
            _backupRoot.Dispose();
            _state.Dispose();
        }
    }

    private sealed class Link : IDisposable
    {
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "rw-live-" + Guid.NewGuid().ToString("N"));
        private readonly LiveConnectionServer _server;

        public Link(SlotAutoSync sync)
        {
            _server = new LiveConnectionServer(_directory)
            {
                AutoSyncSlots = sync.EnabledSlots,
                SaveSyncHandler = (slot, ct) =>
                {
                    SlotAutoSyncStatus status = sync.SyncNow(slot, out bool wrote, ct);
                    return new LiveSaveSyncResult { Wrote = wrote, Message = status.Text };
                },
            };
            _server.Start();
            Transport = new LiveTransport(_directory);
        }

        public LiveTransport Transport { get; }

        public async Task ConnectAsync()
        {
            Transport.Start();
            await PublishUntilConnected(Transport, _server);
        }

        public void Dispose()
        {
            Transport.Stop();
            _server.Dispose();
            Directory.Delete(_directory, true);
        }
    }
}
