using System.Collections.Immutable;

namespace Serve100.Game;

public enum LocalBattlePassMissionGroup : byte { Daily=0,Weekly=1,Season=2 }
public sealed record LocalBattlePassMissionDefinition(int Id,int Target,int Experience,int EventType,string Title,int Parameter);
public sealed record LocalBattlePassMissionProgress(int Id,int Progress=0,bool Claimed=false);
// Gameplay counters require verified facts. The specifically authorized native
// shop-visit report uses its own fixed-count plan, never this arbitrary counter.
public sealed record LocalBattlePassMissionEvent(int EventType,int Count=1,int Parameter=-1);
public enum LocalBattlePassMissionOperation { Refresh=0,Claim=1,ShopVisit=2 }
public sealed record LocalBattlePassMissionPlan(LocalAssetsSnapshot Assets,LocalBattlePassDefinition Definition,DateTimeOffset At,
    LocalBattlePassMissionOperation Operation,bool CountLogin=false,LocalBattlePassMissionGroup Group=LocalBattlePassMissionGroup.Daily,
    int MissionId=0,LocalBattlePassState? FrozenSelection=null)
{public LocalChannelTownScene? TownScene {get;init;}}
public sealed record LocalBattlePassMissionState
{
    public long DailyPeriod {get;init;}
    public long WeeklyPeriod {get;init;}
    public ImmutableArray<LocalBattlePassMissionProgress> Daily {get;init;}=[];
    public ImmutableArray<LocalBattlePassMissionProgress> Weekly {get;init;}=[];
    public ImmutableArray<LocalBattlePassMissionProgress> Season {get;init;}=[];
    public long LastLoginDay {get;init;}
    public int DailyClaims {get;init;}
    public int WeeklyClaims {get;init;}
    public int SeasonDailyClaims {get;init;}
    public int SeasonWeeklyClaims {get;init;}
    public bool Equals(LocalBattlePassMissionState? other)=>other is not null&&DailyPeriod==other.DailyPeriod&&WeeklyPeriod==other.WeeklyPeriod
        &&LastLoginDay==other.LastLoginDay&&DailyClaims==other.DailyClaims&&WeeklyClaims==other.WeeklyClaims
        &&SeasonDailyClaims==other.SeasonDailyClaims&&SeasonWeeklyClaims==other.SeasonWeeklyClaims
        &&Equal(Daily,other.Daily)&&Equal(Weekly,other.Weekly)&&Equal(Season,other.Season);
    private static bool Equal(ImmutableArray<LocalBattlePassMissionProgress> a,ImmutableArray<LocalBattlePassMissionProgress> b)
        =>a.IsDefault?b.IsDefault:!b.IsDefault&&a.SequenceEqual(b);
    public override int GetHashCode()
    {
        var hash=new HashCode();hash.Add(DailyPeriod);hash.Add(WeeklyPeriod);hash.Add(LastLoginDay);hash.Add(DailyClaims);hash.Add(WeeklyClaims);
        hash.Add(SeasonDailyClaims);hash.Add(SeasonWeeklyClaims);
        foreach(var rows in new[]{Daily,Weekly,Season})if(!rows.IsDefault)foreach(var row in rows)hash.Add(row);
        return hash.ToHashCode();
    }
}

/// <summary>User-approved local test v1. Sampling is frozen in the account transaction, never repeated during commit validation.</summary>
public static class LocalBattlePassMissionRules
{
    public static LocalBattlePassMissionPlan PlanRefresh(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,DateTimeOffset now,bool countLogin=false,Random? random=null)
    {
        LocalAssetsRules.Validate(before,account);
        RequireRefreshPhase(account,countLogin);
        var selected=Refresh(before.Premium.BattlePass,definition,now,random);
        var next=countLogin?Apply(selected,definition,new(30),now):selected;
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.Refresh,
            CountLogin:countLogin,FrozenSelection:selected);
    }
    public static LocalBattlePassMissionPlan PlanClaim(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,LocalBattlePassMissionGroup group,int id,DateTimeOffset now,
        LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        townScene?.RequireTown(account);
        var next=Claim(before.Premium.BattlePass,definition,group,id,now);
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.Claim,Group:group,MissionId:id)
            {TownScene=townScene};
    }
    public static LocalBattlePassMissionPlan PlanShopVisit(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalBattlePassDefinition definition,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        LocalAssetsRules.Validate(before,account);
        var next=ShopVisit(account,before.Premium.BattlePass,definition,now,townScene);
        return new(before with {Premium=before.Premium with {BattlePass=next}},definition,now,LocalBattlePassMissionOperation.ShopVisit)
            {TownScene=townScene};
    }
    public static void ValidatePlan(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalBattlePassMissionPlan plan)
    {
        LocalAssetsRules.Validate(before,account);LocalBattlePassState expected;
        if(plan.Operation==LocalBattlePassMissionOperation.Refresh)
        {
            RequireRefreshPhase(account,plan.CountLogin);
            if(plan.FrozenSelection is null||plan.MissionId!=0||plan.Group!=LocalBattlePassMissionGroup.Daily||plan.TownScene is not null)
                throw new InvalidDataException("Battle Pass mission refresh proof is incomplete");
            ValidateRefresh(before.Premium.BattlePass,plan.FrozenSelection,plan.Definition,plan.At);
            expected=plan.CountLogin?Apply(plan.FrozenSelection,plan.Definition,new(30),plan.At):plan.FrozenSelection;
        }
        else if(plan.Operation==LocalBattlePassMissionOperation.Claim)
        {
            if(plan.FrozenSelection is not null||plan.CountLogin)throw new InvalidDataException("Battle Pass mission claim contains unrelated progress");
            plan.TownScene?.RequireTown(account);
            expected=Claim(before.Premium.BattlePass,plan.Definition,plan.Group,plan.MissionId,plan.At);
        }
        else if(plan.Operation==LocalBattlePassMissionOperation.ShopVisit)
        {
            if(plan.FrozenSelection is not null||plan.CountLogin||plan.MissionId!=0||plan.Group!=LocalBattlePassMissionGroup.Daily)
                throw new InvalidDataException("Battle Pass shop visit contains unrelated mission input");
            expected=ShopVisit(account,before.Premium.BattlePass,plan.Definition,plan.At,plan.TownScene);
        }
        else throw new InvalidDataException("Unknown Battle Pass mission transaction operation");
        if(!LocalItemRules.SameAssets(before with {Premium=before.Premium with {BattlePass=expected}},plan.Assets))
            throw new InvalidDataException("Battle Pass mission transaction differs from its complete account proof");
    }
    private static void RequireRefreshPhase(LocalAccountSnapshot account,bool countLogin)
    {
        if(!LocalEntryRules.CanTownSync(account)||countLogin&&account.Phase!=LocalEntryPhase.Selected)
            throw new InvalidDataException("Battle Pass login progress requires a successfully selected character");
    }
    public static long DailyPeriod(DateTimeOffset now)
    {
        var local=now.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
        return new DateTimeOffset(local.Year,local.Month,local.Day,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
    }
    public static long WeeklyPeriod(DateTimeOffset now)
    {
        var daily=DateTimeOffset.FromUnixTimeSeconds(DailyPeriod(now)).ToOffset(TimeSpan.FromHours(8));
        return daily.AddDays(-(((int)daily.DayOfWeek+6)%7)).ToUnixTimeSeconds();
    }
    public static ImmutableArray<LocalBattlePassMissionProgress> Rows(LocalBattlePassMissionState state,LocalBattlePassMissionGroup group)=>group switch
    {LocalBattlePassMissionGroup.Daily=>state.Daily,LocalBattlePassMissionGroup.Weekly=>state.Weekly,LocalBattlePassMissionGroup.Season=>state.Season,_=>throw new InvalidDataException("Invalid Battle Pass mission group")};
    public static void Validate(LocalBattlePassMissionState state)
    {
        // These persisted Int64 period keys are not sent in the 505-byte mission
        // packet. The signed N108 deadline limit must not expire permanent seasons.
        long maximumPeriod=new DateTimeOffset(9999,12,31,6,0,0,TimeSpan.FromHours(8)).ToUnixTimeSeconds();
        if(state is null||state.DailyPeriod<0||state.DailyPeriod>maximumPeriod||state.WeeklyPeriod<0||state.WeeklyPeriod>maximumPeriod||state.LastLoginDay<0||state.DailyClaims<0||state.WeeklyClaims<0
            ||state.SeasonDailyClaims<0||state.SeasonWeeklyClaims<0||state.Daily.IsDefault||state.Weekly.IsDefault||state.Season.IsDefault)
            throw new InvalidDataException("Invalid saved Battle Pass mission state");
        bool empty=state.DailyPeriod==0&&state.WeeklyPeriod==0;
        if(empty)
        {
            ValidateRows(state.Daily,0);ValidateRows(state.Weekly,0);ValidateRows(state.Season,0);
        }
        else
        {
            if(state.Daily.Length is not (3 or 6)||state.Weekly.Length is not (6 or 13)||state.Season.Length is not (10 or 30))
                throw new InvalidDataException("Invalid saved Battle Pass mission selection");
            ValidateRows(state.Daily,state.Daily.Length);ValidateRows(state.Weekly,state.Weekly.Length);ValidateRows(state.Season,state.Season.Length);
        }
        if(empty&&(state.LastLoginDay!=0||state.DailyClaims!=0||state.WeeklyClaims!=0||state.SeasonDailyClaims!=0||state.SeasonWeeklyClaims!=0)
            ||!empty&&(state.DailyPeriod==0||state.WeeklyPeriod==0||state.DailyPeriod<state.WeeklyPeriod||state.DailyPeriod-state.WeeklyPeriod>=7*86400
                ||DailyPeriod(DateTimeOffset.FromUnixTimeSeconds(state.DailyPeriod))!=state.DailyPeriod
                ||WeeklyPeriod(DateTimeOffset.FromUnixTimeSeconds(state.WeeklyPeriod))!=state.WeeklyPeriod)
            ||state.DailyClaims!=state.Daily.Count(r=>r.Claimed)||state.WeeklyClaims!=state.Weekly.Count(r=>r.Claimed)
            ||state.SeasonDailyClaims<state.DailyClaims||state.SeasonWeeklyClaims<state.WeeklyClaims
            ||state.LastLoginDay>state.DailyPeriod)
            throw new InvalidDataException("Inconsistent Battle Pass mission period or claim count");
    }
    private static void ValidateRows(ImmutableArray<LocalBattlePassMissionProgress> rows,int count)
    {
        if(rows.Length!=count||rows.Select(r=>r.Id).Distinct().Count()!=rows.Length
            ||rows.Any(r=>r.Id is <1 or >ushort.MaxValue||r.Progress<0))throw new InvalidDataException("Invalid saved Battle Pass mission selection");
    }
    private static void ValidateDefinition(LocalBattlePassDefinition definition)
    {
        int dailyCount=definition.DailyMissionCount,weeklyCount=definition.WeeklyMissionCount,seasonCount=definition.SeasonMissionCount;
        if(dailyCount is not (3 or 6)||weeklyCount is not (6 or 13)||seasonCount is not (10 or 30)
            ||definition.GoldenMissionExpRatio<1||definition.WeeklyMissionRewardLimit<1||definition.WeeklyMissionRewardLimit>weeklyCount
            ||definition.Missions.IsEmpty||definition.Missions.Any(pair=>pair.Key is <1 or >ushort.MaxValue||pair.Value.Id!=pair.Key
                ||pair.Value.Target<=0||pair.Value.Experience<=0||pair.Value.EventType<0||pair.Value.Parameter< -1||string.IsNullOrWhiteSpace(pair.Value.Title)))
            throw new InvalidDataException("Battle Pass local mission policy has incomplete PVF definitions");
        if(!ValidRows(definition.DailyMissionRows,definition,dailyCount).Any()||!ValidRows(definition.WeeklyMissionRows,definition,weeklyCount).Any()
                ||definition.SeasonMissionIds.IsDefault||definition.SeasonMissionIds.Length!=seasonCount||definition.SeasonMissionIds.Distinct().Count()!=seasonCount
                ||definition.SeasonMissionIds.Any(id=>!definition.Missions.ContainsKey(id)))
            throw new InvalidDataException("Battle Pass PVF has no complete unambiguous mission combinations");
    }
    private static IEnumerable<ImmutableArray<int>> ValidRows(ImmutableArray<ImmutableArray<int>> rows,LocalBattlePassDefinition definition,int width)
        =>rows.IsDefault?[]:rows.Where(row=>!row.IsDefault&&row.Length==width&&row.Distinct().Count()==width&&row.All(id=>definition.Missions.ContainsKey(id)));
    private static void ValidateResources(LocalBattlePassMissionState state,LocalBattlePassDefinition definition)
    {
        Validate(state);ValidateDefinition(definition);
        if(state.DailyPeriod!=0&&(!ValidRows(definition.DailyMissionRows,definition,definition.DailyMissionCount).Any(row=>row.SequenceEqual(state.Daily.Select(r=>r.Id)))
            ||!ValidRows(definition.WeeklyMissionRows,definition,definition.WeeklyMissionCount).Any(row=>row.SequenceEqual(state.Weekly.Select(r=>r.Id)))
            ||!definition.SeasonMissionIds.SequenceEqual(state.Season.Select(r=>r.Id))))
            throw new InvalidDataException("Saved Battle Pass missions differ from their complete PVF combination");
        if(state.WeeklyClaims>definition.WeeklyMissionRewardLimit||state.Daily.Concat(state.Weekly).Concat(state.Season)
            .Any(r=>r.Progress>definition.Missions[r.Id].Target||r.Claimed&&r.Progress!=definition.Missions[r.Id].Target))
            throw new InvalidDataException("Saved Battle Pass mission progress exceeds its PVF target");
    }
    public static LocalBattlePassState Refresh(LocalBattlePassState state,LocalBattlePassDefinition definition,DateTimeOffset now,Random? random=null)
    {
        definition.Schedule.RequireActive(now);var bound=LocalBattlePassRules.Bind(state,definition);var current=bound.MissionState;
        ValidateResources(current,definition);long day=DailyPeriod(now),week=WeeklyPeriod(now);
        if(day<current.DailyPeriod||week<current.WeeklyPeriod)throw new InvalidDataException("Battle Pass clock moved before saved mission period");
        if(day==current.DailyPeriod&&week==current.WeeklyPeriod)return bound;
        random??=Random.Shared;
        var next=current with
        {
            DailyPeriod=day,WeeklyPeriod=week,
            Daily=day==current.DailyPeriod?current.Daily:Select(definition,LocalBattlePassMissionGroup.Daily,random),
            Weekly=week==current.WeeklyPeriod?current.Weekly:Select(definition,LocalBattlePassMissionGroup.Weekly,random),
            Season=current.Season.IsEmpty?Select(definition,LocalBattlePassMissionGroup.Season,random):current.Season,
            DailyClaims=day==current.DailyPeriod?current.DailyClaims:0,
            WeeklyClaims=week==current.WeeklyPeriod?current.WeeklyClaims:0
        };
        return bound with {MissionState=next};
    }
    private static ImmutableArray<LocalBattlePassMissionProgress> Select(LocalBattlePassDefinition definition,LocalBattlePassMissionGroup group,Random random)
    {
        if(group==LocalBattlePassMissionGroup.Season)return definition.SeasonMissionIds.Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray();
        var candidates=ValidRows(group==LocalBattlePassMissionGroup.Daily?definition.DailyMissionRows:definition.WeeklyMissionRows,
            definition,group==LocalBattlePassMissionGroup.Daily?definition.DailyMissionCount:definition.WeeklyMissionCount).ToArray();
        return candidates[random.Next(candidates.Length)].Select(id=>new LocalBattlePassMissionProgress(id)).ToImmutableArray();
    }
    public static void ValidateRefresh(LocalBattlePassState before,LocalBattlePassState after,LocalBattlePassDefinition definition,DateTimeOffset now)
    {
        definition.Schedule.RequireActive(now);var bound=LocalBattlePassRules.Bind(before,definition);
        ValidateResources(bound.MissionState,definition);ValidateResources(after.MissionState,definition);
        var old=bound.MissionState;var next=after.MissionState;long day=DailyPeriod(now),week=WeeklyPeriod(now);
        if(day<old.DailyPeriod||week<old.WeeklyPeriod||next.DailyPeriod!=day||next.WeeklyPeriod!=week
            ||(bound with {MissionState=next})!=after||old.LastLoginDay!=next.LastLoginDay
            ||old.SeasonDailyClaims!=next.SeasonDailyClaims||old.SeasonWeeklyClaims!=next.SeasonWeeklyClaims)
            throw new InvalidDataException("Battle Pass refresh changed unrelated account state");
        bool SameOrFresh(ImmutableArray<LocalBattlePassMissionProgress> a,ImmutableArray<LocalBattlePassMissionProgress> b,bool same)
            =>same?a.SequenceEqual(b):b.All(r=>r.Progress==0&&!r.Claimed);
        if(!SameOrFresh(old.Daily,next.Daily,day==old.DailyPeriod)||!SameOrFresh(old.Weekly,next.Weekly,week==old.WeeklyPeriod)
            ||!SameOrFresh(old.Season,next.Season,!old.Season.IsEmpty))throw new InvalidDataException("Battle Pass refresh rerolled or forged progress");
    }
    private static LocalBattlePassState RequireCurrent(LocalBattlePassState state,LocalBattlePassDefinition definition,DateTimeOffset now)
    {
        definition.Schedule.RequireActive(now);state=LocalBattlePassRules.Bind(state,definition);ValidateResources(state.MissionState,definition);
        if(state.MissionState.DailyPeriod!=DailyPeriod(now)||state.MissionState.WeeklyPeriod!=WeeklyPeriod(now))
            throw new InvalidDataException("Battle Pass mission period requires an explicit persisted refresh");
        return state;
    }
    private static LocalBattlePassState ShopVisit(LocalAccountSnapshot account,LocalBattlePassState state,
        LocalBattlePassDefinition definition,DateTimeOffset now,LocalChannelTownScene? townScene=null)
    {
        townScene?.RequireTown(account);
        if(!LocalChannelTownScene.ReadyTown(account,townScene)||account.Selected is null)
            throw new InvalidDataException("Battle Pass shop visit requires a ready town");
        state=RequireCurrent(state,definition,now);
        // D10960 reports only mission ID 2, and searches the daily/weekly lists.
        // Its client-side accumulated argument is not a quantity to add or set.
        if(!definition.Missions.TryGetValue(2,out var mission)||mission.EventType!=11||mission.Parameter!=-1
            ||!state.MissionState.Daily.Concat(state.MissionState.Weekly).Any(row=>row.Id==2))
            throw new InvalidDataException("Battle Pass shop-visit mission is absent from the current period");
        ImmutableArray<LocalBattlePassMissionProgress> Update(ImmutableArray<LocalBattlePassMissionProgress> rows)=>rows.Select(row=>
            row.Id==2&&!row.Claimed?row with {Progress=(int)Math.Min(mission.Target,(long)row.Progress+1)}:row).ToImmutableArray();
        return state with {MissionState=state.MissionState with
            {Daily=Update(state.MissionState.Daily),Weekly=Update(state.MissionState.Weekly)}};
    }
    public static LocalBattlePassState Apply(LocalBattlePassState state,LocalBattlePassDefinition definition,LocalBattlePassMissionEvent fact,DateTimeOffset now)
    {
        state=RequireCurrent(state,definition,now);
        if(fact.Count<=0||fact.Parameter< -1||fact.EventType<0||fact.EventType==36)
            throw new InvalidDataException("Invalid authoritative Battle Pass mission event");
        var progress=state.MissionState;
        if(fact.EventType==30)
        {
            if(fact.Count!=1||fact.Parameter!=-1)throw new InvalidDataException("Login event must represent one authoritative login date");
            if(progress.LastLoginDay==progress.DailyPeriod)return state;
            progress=progress with {LastLoginDay=progress.DailyPeriod};
        }
        return state with {MissionState=Advance(progress,definition,fact)};
    }
    private static LocalBattlePassMissionState Advance(LocalBattlePassMissionState state,LocalBattlePassDefinition definition,LocalBattlePassMissionEvent fact)
    {
        ImmutableArray<LocalBattlePassMissionProgress> Update(ImmutableArray<LocalBattlePassMissionProgress> rows)=>rows.Select(row=>
        {
            var m=definition.Missions[row.Id];
            if(row.Claimed||m.EventType!=fact.EventType||m.Parameter!=fact.Parameter)return row;
            return row with {Progress=(int)Math.Min(m.Target,(long)row.Progress+fact.Count)};
        }).ToImmutableArray();
        var next=state with {Daily=Update(state.Daily),Weekly=Update(state.Weekly),Season=Update(state.Season)};
        return next==state?state:next;
    }
    public static LocalBattlePassState Claim(LocalBattlePassState state,LocalBattlePassDefinition definition,LocalBattlePassMissionGroup group,int id,DateTimeOffset now)
    {
        state=RequireCurrent(state,definition,now);var current=state.MissionState;var rows=Rows(current,group);
        int index=-1;for(int i=0;i<rows.Length;i++)if(rows[i].Id==id){index=i;break;}
        if(index<0||rows[index].Claimed||rows[index].Progress!=definition.Missions[id].Target
            ||group==LocalBattlePassMissionGroup.Weekly&&current.WeeklyClaims>=definition.WeeklyMissionRewardLimit)
            throw new InvalidDataException("Battle Pass mission is absent, incomplete, already claimed or capped");
        rows=rows.SetItem(index,rows[index] with {Claimed=true});
        current=group switch
        {
            LocalBattlePassMissionGroup.Daily=>current with {Daily=rows,DailyClaims=current.DailyClaims+1,SeasonDailyClaims=checked(current.SeasonDailyClaims+1)},
            LocalBattlePassMissionGroup.Weekly=>current with {Weekly=rows,WeeklyClaims=current.WeeklyClaims+1,SeasonWeeklyClaims=checked(current.SeasonWeeklyClaims+1)},
            _=>current with {Season=rows}
        };
        if(group is LocalBattlePassMissionGroup.Daily or LocalBattlePassMissionGroup.Weekly)
            current=Advance(current,definition,new(36,1,(int)group));
        int experience=checked(definition.Missions[id].Experience*(group==LocalBattlePassMissionGroup.Daily&&state.Advanced?definition.GoldenMissionExpRatio:1));
        return AddExperience(state with {MissionState=current},definition,experience);
    }
    public static LocalBattlePassState AddExperience(LocalBattlePassState state,LocalBattlePassDefinition definition,int amount)
    {
        state=LocalBattlePassRules.Bind(state,definition);
        if(amount<0)throw new InvalidDataException("Negative Battle Pass experience");
        long experience=(long)state.Experience+amount;int level=state.Level;
        while(level<definition.MaxLevel)
        {
            int required=definition.Experience[level-1];if(required<=0)throw new InvalidDataException("Battle Pass experience table is invalid");
            if(experience<required)break;experience-=required;level++;
        }
        if(experience>int.MaxValue)throw new InvalidDataException("Battle Pass experience exceeds persisted range");
        return state with {Level=level,Experience=(int)experience};
    }
}
