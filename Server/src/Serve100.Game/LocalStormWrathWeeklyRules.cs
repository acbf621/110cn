using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed partial record LocalAdventureState
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalStormWrathWeek? StormWrathWeek {get;init;}
}

public sealed record LocalStormWrathWeek(long Week,ImmutableArray<ushort> Bound,ImmutableArray<ushort> Cleared)
{
    public bool Same(LocalStormWrathWeek? other)
        =>other is not null&&Week==other.Week&&Bound.SequenceEqual(other.Bound)&&Cleared.SequenceEqual(other.Cleared);
}

public static class LocalStormWrathWeeklyRules
{
    private const string Prefix="storm-wrath-weekly:";
    public const int CharacterLimit=10;
    public const ushort FirstEntryFatigue=30;

    public static bool Supports(uint dungeon)=>dungeon is 100003221u or 100003220u or 100003294u;

    public static bool Claimed(LocalAssetsSnapshot assets,DateTimeOffset now)
        =>assets.Receipts.ContainsKey(Key(LocalOculusEntryRules.Periods(now).Week,true));

    public static void RequireAdmission(LocalAccountSnapshot account,LocalDungeonState run)
    {
        var state=account.Adventure.StormWrathWeek;
        if(run.StormWrathWeek==0||state?.Week!=run.StormWrathWeek||!state.Bound.Contains(run.CharacterId)||state.Cleared.Contains(run.CharacterId))
            throw new InvalidDataException("Storm's Wrath requires current committed weekly admission");
    }

    public static void Validate(LocalStormWrathWeek? state)
    {
        if(state is null)return;
        if(state.Week<19991230||state.Bound.IsDefaultOrEmpty||state.Bound.Length>CharacterLimit||state.Bound.Contains((ushort)0)
            ||state.Bound.Distinct().Count()!=state.Bound.Length||state.Cleared.IsDefault
            ||state.Cleared.Distinct().Count()!=state.Cleared.Length||state.Cleared.Any(id=>!state.Bound.Contains(id)))
            throw new InvalidDataException("Invalid saved Storm's Wrath weekly bindings");
    }

    public static (long Week,ushort Cost) Admission(LocalAccountSnapshot account,DateTimeOffset now)
    {
        var state=account.Adventure.StormWrathWeek;
        Validate(state);
        long week=LocalOculusEntryRules.Periods(now).Week;
        if(state is null||state.Week<week)return (week,FirstEntryFatigue);
        ushort id=account.Selected?.Id??throw new LocalEntryLeaseException();
        if(state.Cleared.Contains(id))
            throw new InvalidDataException("本角色本周已领取风暴逆鳞奖励。");
        if(state.Bound.Contains(id))return (state.Week,0);
        if(state.Bound.Length>=CharacterLimit)
            throw new InvalidDataException("本账号本周参与风暴逆鳞的角色已达10个。");
        return (state.Week,FirstEntryFatigue);
    }

    private static string Key(long week,bool clear)=>FormattableString.Invariant($"{Prefix}{week}:{(clear?"clear":"bind")}");

    public static LocalAssetsSnapshot Attach(LocalAssetsSnapshot assets,LocalDungeonState run,string? deathKey=null)
    {
        bool clear=deathKey is not null;
        var change=new Change(run.StormWrathWeek,run.Definition!.Id,run.RunId,deathKey);
        return LocalReceiptChanges.Add(assets,new(Key(change.Week,clear),JsonSerializer.Serialize(change),clear?"cleared":"bound"){NoAssetGrants=true});
    }

    internal static LocalAdventureState Apply(LocalAdventureState adventure,LocalAssetsSnapshot before,LocalAssetsSnapshot next)
    {
        if(ReferenceEquals(before.Receipts,next.Receipts)||before.Receipts.Count==next.Receipts.Count)return adventure;
        var rows=LocalReceiptChanges.NewReceipts(before,next).Where(row=>row.Key.StartsWith(Prefix,StringComparison.Ordinal)).ToArray();
        if(rows.Length==0)return adventure;
        if(rows.Length!=1)throw new InvalidDataException("Storm's Wrath requires one weekly transition");
        var receipt=rows[0];
        var change=JsonSerializer.Deserialize<Change>(receipt.Input)??throw new InvalidDataException("Missing Storm's Wrath weekly transition");
        var state=adventure.StormWrathWeek;
        Validate(state);
        ushort id=before.CharacterId;
        bool clear=change.DeathKey is not null;
        if(change.Week<19991230||!Supports(change.Dungeon)||change.Run==Guid.Empty||id==0
            ||receipt.Key!=Key(change.Week,clear)||!receipt.MetadataOnly||receipt.Result!=(clear?"cleared":"bound")
            ||state is not null&&change.Week<state.Week)
            throw new InvalidDataException("Invalid Storm's Wrath weekly transition");
        if(clear)
        {
            if(state?.Week!=change.Week||!state.Bound.Contains(id)||state.Cleared.Contains(id)
                ||!change.DeathKey!.StartsWith($"dungeon-death:{change.Run:N}:",StringComparison.Ordinal)
                ||before.Receipts.ContainsKey(change.DeathKey)||!next.Receipts.TryGetValue(change.DeathKey,out var death)
                ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(death.Input) is not {} proof
                ||proof.RunId!=change.Run||proof.Dungeon!=change.Dungeon||proof.Character!=id
                ||JsonSerializer.Deserialize<LocalDungeonDeathReceiptResult>(death.Result) is not {DungeonCleared:true,RoomCleared:true} result
                ||proof.Actor!=result.Actor)
                throw new InvalidDataException("Storm's Wrath reward requires a new committed dungeon clear");
            return adventure with {StormWrathWeek=state with {Cleared=state.Cleared.Add(id)}};
        }
        if(state?.Week!=change.Week)return adventure with {StormWrathWeek=new(change.Week,[id],[])};
        if(state.Bound.Contains(id)||state.Bound.Length>=CharacterLimit)
            throw new InvalidDataException("Storm's Wrath weekly character slots are unavailable");
        return adventure with {StormWrathWeek=state with {Bound=state.Bound.Add(id)}};
    }

    private sealed record Change(long Week,uint Dungeon,Guid Run,string? DeathKey);
}
