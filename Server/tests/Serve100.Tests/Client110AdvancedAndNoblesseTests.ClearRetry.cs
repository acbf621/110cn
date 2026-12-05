using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110AdvancedAndNoblesseTests
{
    internal static async Task MeisterClearRetryAfterFailedNotice()
    {
        await using var session = new GameSession(64, new SeedExecutor());
        var hero = MakeTestCharacter(110, 140, 2);
        var account = new LocalAccountSnapshot(LocalAccountSnapshot.LocalAccount, session.Id, 1,
            LocalEntryPhase.TownReady, [hero], hero);
        var room = new LocalDungeonRoom(0, 0, 400004388, [new(407003879, 110, 3)]);
        var definition = new LocalDungeonDefinition(Client110AdvancedDungeonModule.MeisterPhase2DungeonId, 110, 0, 0, 0, room)
        { Rooms = [room], ResourceHash = SampleHash };
        // This test starts at the already committed clear and exercises its projection failure/retry boundary.
        var run = new LocalDungeonState(session.Id, 1, hero.Id, LocalDungeonPhase.Ready, 323, [definition.Id], definition)
        {
            RunId = Guid.NewGuid(), Room = room, ActorFirst = 402, DungeonCleared = true,
            DeadActors = ImmutableHashSet.Create<ushort>(402)
        };
        await session.SubmitAsync(new SeedStateCommand(account,
            new LocalAssetsSnapshot(session.Id, 1, hero.Id, hero.Revision, []), run));

        bool failGridNotice = true;
        var context = new RouteContext(session, (raw, _) =>
        {
            var packet = PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient);
            if (failGridNotice && packet is { Class: 0, Opcode: Client110AdvancedDungeonPackets.MeisterClearedGridsNoticeOpcode })
            {
                failGridNotice = false;
                throw new IOException("Injected grid notification send failure");
            }
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { ChannelId = 1, Client110Bridge = true };
        var inner = new DelegateHandler((_, _) => ValueTask.FromResult(new RouteResult("LocalDungeonCombatReplay")));
        var routes = Client110AdvancedDungeonModule.Routes(
            [new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 39), inner)],
            clock: () => new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero),
            itemTemplates: new FakeMeisterItemTemplates()).ToDictionary(row => row.Key, row => row.Value);
        var handler = routes[new(TransportKind.Game, PacketDirection.ClientToServer, 1, 39)];
        var request = new WirePacket(TransportKind.Game, PacketDirection.ClientToServer, 1, 39, 1, false, [], []);
        bool failed = false;
        try { await handler.HandleAsync(request, context, default); }
        catch (IOException error) when (error.Message == "Injected grid notification send failure") { failed = true; }
        Check.True(failed, "Fixture must reach the injected notification failure");
        Check.True(session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.IsEmpty,
            "Injected failure happens before the first reward delivery");

        await handler.HandleAsync(request with { Sequence = 2 }, context, default);
        Check.Equal(1, session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
        await handler.HandleAsync(request with { Sequence = 3 }, context, default);
        Check.Equal(1, session.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.Mailbox.Mails.Length);
    }
}
