using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

internal sealed partial class TownRouteCatalog
{
    private static readonly ushort[] DeathValleyChapterQuests=[6061,6062,6063,6064,6065];
    private static bool DeathValleyChapterCleared(LocalCharacter character)
        =>DeathValleyChapterQuests.Any(id=>character.Gameplay.Quests.Cleared.GetValueOrDefault(id)!=0);

    private static bool EricaEntryRole(string text)
    {
        if(!Tokens(LocalGameplayResourceText.Section(text,"role")).SequenceEqual(
            new[]{"`[item shop]`","244","`[move town]`","100000257"},StringComparer.OrdinalIgnoreCase)
            ||Blocks(text,"npc role data").Count!=1)return false;
        string data=LocalGameplayResourceText.Section(text,"npc role data");
        var prefix=Regex.Match(data,@"\A\s*`\[move town\]`",RegexOptions.CultureInvariant);
        if(!prefix.Success)return false;
        data=data[prefix.Length..];
        foreach(var (tag,expected) in new (string,int[])[]{("in progress quest",[6061]),
            ("open quest",[6061,6062,6063,6064,6065]),("close quest",[6066])})
            if(Blocks(data,tag).Count!=1||!LocalGameplayResourceText.Integers(LocalGameplayResourceText.Section(data,tag)).SequenceEqual(expected))
                return false;
        return string.IsNullOrWhiteSpace(Regex.Replace(data,@"\[(in progress quest|open quest|close quest)\].*?\[/\1\]","",
            RegexOptions.Singleline|RegexOptions.CultureInvariant));
    }
    private static bool EricaReturnRole(string text)
        =>Tokens(LocalGameplayResourceText.Section(text,"role")).SequenceEqual(new[]{"`[move town]`","353"},StringComparer.OrdinalIgnoreCase)
            &&BareTagCount(text,"npc role data")==0;
    private static bool EricaRoute(AreaKey source,uint npc,uint target,LocalTownPoint destination)
        =>source==new AreaKey(22,4)&&npc==353&&target==100000257&&destination is {Town:75,Area:0}
            ||source==new AreaKey(75,0)&&npc==100000257&&target==353&&destination is {Town:22,Area:4};
    private static bool EricaQuestStage(LocalCharacter character,NpcMove move)
    {
        if(character.Level<95)return false;
        bool closed=character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6066)!=0;
        if(move.Source==new AreaKey(75,0)&&closed)return true;
        return !closed&&(character.Gameplay.Quests.Active.ContainsKey(6061)||DeathValleyChapterCleared(character));
    }
    private static bool EricaClosedSource(Snapshot snapshot,LocalCharacter character,LocalTownPoint origin,bool relaxedQuestGates)
        =>origin is {Town:75,Area:0}&&character is {Town:75,Area:0}&&origin.X<=short.MaxValue&&origin.Y<=short.MaxValue
            &&character.Gameplay.Quests.Cleared.GetValueOrDefault((ushort)6066)!=0
            &&snapshot.Areas.TryGetValue(new(75,0),out var area)&&area.Permission.DeathValleyEpisode
            &&(area.Permission with {Except=[],ActiveAny=[]}).Allows(character.Level,character,relaxedQuestGates)
            &&EffectiveMaps(snapshot,area,character).All(path=>snapshot.Maps.ContainsKey(path));
}
