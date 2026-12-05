using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private const string DungeonListGuideResource =
        "Contents/2022/110LevelExtensionSystem/ContentsGuide/Cos/DungeonListGuideInfo.cos";

    private static ImmutableArray<SeriaWarpCatalog.Warp> ReadSpecialDungeonGuideWarps(string? text, int maximumBytes)
    {
        if (text is null || text.Length > maximumBytes)
            return [];

        var groups = Blocks(text, "contents guide info group").Cast<Match>()
            .Select(group => group.Groups[1].Value)
            .Where(group => Match(group, @"^[ \t]*\[icon name\][ \t]*<20::New_contents_guide_category_10>[ \t\r]*$").Success)
            .ToArray();
        if (groups.Length != 1)
            return [];

        var warps = new HashSet<SeriaWarpCatalog.Warp>();
        foreach (Match card in Blocks(groups[0], "contents guide info"))
        {
            string body = card.Groups[1].Value;
            var destinations = GuideField(body, "move town area on click");
            var levels = GuideField(body, "open condition level");
            var quests = GuideField(body, "open condition quest");
            if (destinations.Count != 1 || levels.Count != 1 || quests.Count > 1)
                continue;
            string[] point = Tokens(destinations[0].Groups[1].Value);
            if (point.Length != 4
                || !byte.TryParse(point[0], out byte town) || !byte.TryParse(point[1], out byte area)
                || !ushort.TryParse(point[2], out ushort x) || x > short.MaxValue
                || !ushort.TryParse(point[3], out ushort y) || y > short.MaxValue
                || !byte.TryParse(levels[0].Groups[1].Value, out byte level) || level == 0)
                continue;

            ushort? requiredQuest = null;
            if (quests.Count == 1)
            {
                if (!ushort.TryParse(quests[0].Groups[1].Value, out ushort quest) || quest == 0)
                    continue;
                requiredQuest = quest;
            }
            // The captured guide action is a kind-5 warp from the Seria room.
            // Channel-opening actions and variants without independent conditions have no separate route here.
            warps.Add(new(town, area, 5, level, requiredQuest, x, y, 0, 0));
        }

        return [.. warps];
    }

    private static MatchCollection GuideField(string text, string tag) =>
        Matches(text, @"^[ \t]*\[" + Regex.Escape(tag) + @"\][ \t]*([^\r\n]+)");
}
