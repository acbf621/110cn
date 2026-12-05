namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalDungeonCatalog
{
    // This server counts its admitted normal and advanced world maps for the
    // PVF's category predicates. Mirror the corresponding gameplay directory.
    internal static IEnumerable<uint> Client110MainMissionNormalIds =>
        Client110NormalDungeonGateMap.SelectMany(row => row.DungeonIds);

    internal static IEnumerable<uint> Client110MainMissionAdvancedIds =>
        Client110AdvancedDungeonGateMap.SelectMany(row => row.DungeonIds);

    // The 110CN equipment guide's advanced category names the final stage of
    // multi-stage dungeons. The other routes can still serve explicit PVF missions.
    internal static ReadOnlySpan<int> Client110MainMissionAdvancedCompletions =>
        [400001978, 100003315, 100002627, 400001392, 100003312, 100003318];
}
