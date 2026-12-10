using System.Collections.Immutable;

namespace Serve100.Game;

public static partial class LocalDungeonCombatRules
{
    public static ImmutableArray<ushort> BakalDragonLadyCleanupActors(
        LocalDungeonState before, LocalDungeonState after, ushort bossActor)
    {
        if (before.DungeonCleared || !after.DungeonCleared || before.RunId == Guid.Empty
            || before.RunId != after.RunId || before.InCinematicLayer || after.InCinematicLayer
            || before.Definition is not { UsesOrdinaryRewards: false, UsesOrdinaryMonsterDrops: false } dungeon
            || after.Definition != dungeon || before.Scene is not { } scene || after.Scene != scene
            || before.DeadActors.Contains(bossActor) || !after.DeadActors.Contains(bossActor))
            return [];

        static uint BossCodeFor(uint dungeonId, uint mapId, int x, int y) => (dungeonId, mapId, x, y) switch
        {
            (100003153, 100007461, 1, 0) => 109014474,
            (100003155, 100007473, 1, 0) => 109014468,
            (100003159, 100007489, 0, 1) => 109014469,
            _ => 0,
        };

        var targetRoom = scene;
        uint bossCode = BossCodeFor(dungeon.Id, targetRoom.MapId, targetRoom.X, targetRoom.Y);
        if (bossCode == 0 && dungeon.Rooms.FirstOrDefault(r => r.X == dungeon.BossX && r.Y == dungeon.BossY) is { } bossRoom)
        {
            bossCode = BossCodeFor(dungeon.Id, bossRoom.MapId, bossRoom.X, bossRoom.Y);
            if (bossCode != 0)
                targetRoom = bossRoom;
        }
        if (bossCode == 0)
            return [];

        ushort first = LocalDungeonNavigation.ActorBase(before with { Room = targetRoom });
        int bossIndex = bossActor - first;
        if ((uint)bossIndex >= (uint)targetRoom.Monsters.Length
            || targetRoom.Monsters[bossIndex] is not { Type: 3, BlocksRoom: true } boss || boss.Code != bossCode)
            return [];

        // These fixed PVF spawns start hidden and already have no room-blocking authority.
        var cleanup = ImmutableArray.CreateBuilder<ushort>();
        for (int index = 0; index < targetRoom.Monsters.Length; index++)
        {
            if (targetRoom.Monsters[index] is not { BlocksRoom: false, WatcherIntruder: false,
                Code: 109014490 or 109014491 or 109014492 or 109014525 })
                continue;

            ushort actor = checked((ushort)(first + index));
            if (!before.DeadActors.Contains(actor))
                cleanup.Add(actor);
        }
        return cleanup.ToImmutable();
    }
}
