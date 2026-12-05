using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    private static async Task MeisterNativeVehicleSkipSequence()
    {
        var h = await CreateHarnessAsync(1, 140, 2, mountM1: true, mountM2: false);
        await using var session = h.Session;
        await h.SendAsync(2062, []);
        Check.Equal(0, h.Outbound.Count);
        await h.SendAsync(1986, []);
        Check.True(h.Session.Snapshot.Get<LocalDungeonState>()?.Definition is null);
        h.Outbound.Clear();

        await h.SendAsync(2062, []);
        AssertNativeFinishThenNextPhase();

        // A lost notification can be retried even though the server already advanced.
        h.Outbound.Clear();
        await h.SendAsync(2062, []);
        AssertNativeFinishThenNextPhase();

        var room = new LocalDungeonRoom(0, 0, 400004387u, []);
        var definition = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 1, 0, 0, 0, room);
        var run = new LocalDungeonState(session.Id, 1, 1001, LocalDungeonPhase.Ready, 323, [definition.Id])
        { Definition = definition, Room = room };
        await session.SubmitAsync(new SeedStateCommand(run));
        h.Outbound.Clear();
        await h.SendAsync(2062, []);
        Check.Equal(0, h.Outbound.Count);
        Check.True(ReferenceEquals(run, session.Snapshot.Get<LocalDungeonState>()));

        await AssertMeisterSkipPeerDeliveryGuardsAsync();

        void AssertNativeFinishThenNextPhase()
        {
            Check.Equal(2, h.Outbound.Count);
            Check.True(h.Outbound.All(p => p.Class == 0 && p.Opcode == 2181 && p.Body.Length == 162));
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[0].Body));
            Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[0].Body.AsSpan(4)));
            Check.Equal((byte)1, h.Outbound[0].Body[24]);
            Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[1].Body));
            Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(h.Outbound[1].Body.AsSpan(4)));
            Check.Equal((byte)2, h.Outbound[1].Body[24]);
        }
    }

    private static async Task AssertMeisterSkipPeerDeliveryGuardsAsync()
    {
        await using var parties = new LocalPartyWorld();
        await using var leader = new GameSession(64, new SeedExecutor());
        await using var teammate = new GameSession(64, new SeedExecutor());
        var pending = new List<(byte[][] Frames, Func<bool> Guard)>();
        RouteContext[] peers = [];

        // Deliberately keep both rounds in the same Unix second.
        var clock = new DateTimeOffset(2026, 11, 24, 15, 0, 0, TimeSpan.Zero);
        var routes = Client110AdvancedDungeonModule.Routes([], () => clock, parties: parties)
            .ToDictionary(pair => pair.Key, pair => pair.Value);

        async Task<Harness> CreateMember(GameSession session, ushort characterId, bool deferPartyFrames)
        {
            var character = MakeTestCharacter(110, 140, 2, characterId);
            var account = new LocalAccountSnapshot($"cloud:{characterId}", session.Id, 1,
                LocalEntryPhase.TownReady, [character], character);
            var channel = new LocalChannelState(LocalChannelKind.Town, Ready: true,
                Position: new LocalTownPoint(140, 2, 565, 234, 0)) { SelectionGeneration = 1 };
            await session.SubmitAsync(new SeedStateCommand(account, channel));
            var outbound = new List<WirePacket>();
            var context = new RouteContext(session, (raw, _) =>
            {
                outbound.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            }, (_, _) => ValueTask.CompletedTask)
            {
                ChannelId = 1,
                Client110Bridge = true,
                OnlinePeers = () => peers,
                FindOnlinePeer = id => peers.FirstOrDefault(peer => peer.Session.Id == id),
                TrySendBatch = (frames, guard) =>
                {
                    if (deferPartyFrames)
                        pending.Add((frames.ToArray(), guard));
                    return true;
                }
            };
            peers = [.. peers, context];
            return new Harness(session, context, routes, outbound);
        }

        var lead = await CreateMember(leader, 1001, deferPartyFrames: false);
        await CreateMember(teammate, 1002, deferPartyFrames: true);
        var leadIdentity = LocalPartyModule.CaptureScope(leader, 1, ready: true)!;
        var mateIdentity = LocalPartyModule.CaptureScope(teammate, 1, ready: true)!;
        Check.True((await parties.SetAsync(leadIdentity, LocalPartyPreferences.Default)).Accepted);
        Check.True((await parties.InviteAsync(leadIdentity, mateIdentity, 2u)).Accepted);
        Check.True((await parties.AnswerAsync(mateIdentity, 1001, accepted: true)).Accepted);

        await lead.SendAsync(1986, []);
        pending.Clear();
        await lead.SendAsync(2062, []);
        var firstRound = pending.Single();
        Check.Equal(2, firstRound.Frames.Length);
        var firstNotice = PacketCodec.Decode(firstRound.Frames[0], TransportKind.Game, PacketDirection.ServerToClient);
        Check.Equal((ushort)2181, firstNotice.Opcode);
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(firstNotice.Body.AsSpan(4)));
        Check.True(firstRound.Guard(), "The initial phase-1 finish is publishable before the teammate enters P2.");

        var room = new LocalDungeonRoom(0, 0, 400004387u, []);
        var definition = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 1, 0, 0, 0, room);
        await teammate.SubmitAsync(new SeedStateCommand(new LocalDungeonState(teammate.Id, 1, 1002,
            LocalDungeonPhase.Ready, 323, [definition.Id]) { Definition = definition, Room = room }));
        Check.True(!firstRound.Guard(), "A teammate that enters P2 after queueing must not receive phase-1 finish.");

        await teammate.SubmitAsync(new SeedStateCommand(LocalDungeonState.Empty));
        await lead.SendAsync(1986, []);
        Check.True(!firstRound.Guard(), "Reopening the challenge must invalidate the queued phase-1 finish.");
        pending.Clear();
        await lead.SendAsync(2062, []);
        var nextRound = pending.Single();
        Check.True(nextRound.Guard(), "The new round's phase-1 finish should be publishable.");
        Check.True(!firstRound.Guard(), "A later skip in the same second must not revive the old round's notification.");

        pending.Clear();
        await lead.SendAsync(2062, []);
        Check.Equal(0, pending.Count);
    }
}
