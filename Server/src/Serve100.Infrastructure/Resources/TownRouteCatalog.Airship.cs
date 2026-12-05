using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    // The captain's Seria-return action emits an ordinary-kind36 body.
    // This resource-qualified menu is not an ordinary road or a login entrance.
    private static bool HasAirshipRoomMenu(string text)
    {
        var blocks = Blocks(text, "teleport area option");
        if (blocks.Count != 1 || BareTagCount(text, "teleport area option") != 1
            || BareTagCount(text, "/teleport area option") != 1) return false;
        var row = Match(blocks[0].Groups[1].Value,
            @"\A\s*`dock`\s+(-?\d+)\s+(-?\d+)\s+0\s+0\s+`airship`\s+(-?\d+)\s+(-?\d+)\s+0\s+0\s*\z");
        return row.Success && Enumerable.Range(1, 4).All(index =>
            TryNumber(row.Groups[index].Value, out int value) && Coordinate(value, out _));
    }

    private static bool AirshipRoomReturn(Snapshot snapshot, AreaKey source, LocalTownPoint target, LocalCharacter? character, bool relaxedQuestGates = false) =>
        target == new LocalTownPoint(38, 1, 450, 210, 5) && HasActiveAirshipRoomMenu(snapshot, source, character, relaxedQuestGates);

    private static bool HasActiveAirshipRoomMenu(Snapshot snapshot, AreaKey source, LocalCharacter? character, bool relaxedQuestGates = false)
    {
        if (character is null || source != new AreaKey(76, 0)
            || !snapshot.Maps[snapshot.Areas[Home].Path].Routes.TryGetValue(source, out var roomRoute)
            || !roomRoute.Allows(character.Level, character, relaxedQuestGates)
            || snapshot.Phases[source.Town].Any(rule => rule.Kind is not ("completed quest" or "by event" or "depend townarea event"))) return false;
        return EffectiveMaps(snapshot, snapshot.Areas[source], character).All(path =>
            snapshot.Maps.TryGetValue(path, out var map) && map.AirshipRoomMenu);
    }
}
