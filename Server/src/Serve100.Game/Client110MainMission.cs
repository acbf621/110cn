using System.Collections.Immutable;

namespace Serve100.Game;

public enum Client110MainMissionGoal
{
    ProperClear, DungeonClear, HigherClear, ProperKill, Disassemble, DailyClaim, LimitedClaim, NormalChat, GuildChat
}

public sealed record Client110MainMissionDefinition(int Id, int Slot, int Level, uint Fame,
    Client110MainMissionGoal Goal, int Count, ImmutableArray<int> Conditions, int Points,
    ImmutableArray<LocalAssetGrant> Rewards)
{
    public int Variant { get; init; }
    public bool AccountFame { get; init; }
}

public sealed record Client110MainMissionTier(int Id, int Level, uint Fame,
    ImmutableSortedDictionary<int, ImmutableArray<LocalAssetGrant>> Rewards);

public sealed record Client110MainMissionCatalog(
    ImmutableArray<Client110MainMissionDefinition> Daily, ImmutableArray<Client110MainMissionDefinition> Weekly,
    ImmutableArray<int> ProperDungeons, ImmutableArray<int> HigherDungeons, int FreeChanges,
    ImmutableArray<int> ChangeCosts, string ResourceHash)
{
    public int MaxRest { get; init; } = 12;
    public int RestPerBonus { get; init; } = 3;
    public ImmutableArray<Client110MainMissionTier> DailyTiers { get; init; } = [];
    public ImmutableArray<Client110MainMissionTier> WeeklyTiers { get; init; } = [];
    public Func<LocalAccountSnapshot, LocalAssetsSnapshot, uint>? FameResolver { get; init; }
    public Func<LocalAccountSnapshot, LocalAssetsSnapshot, uint>? DailyStartFameResolver { get; init; }

    public uint Fame(LocalAccountSnapshot account, LocalAssetsSnapshot assets, bool firstDailySelection)
        => (firstDailySelection ? DailyStartFameResolver ?? FameResolver : FameResolver)?.Invoke(account, assets) ?? 0;
}

public sealed record Client110MainMissionRow(int Slot, int Id, int Progress = 0, bool Claimed = false);

public sealed record Client110MainMissionState(int Day, int Week, string ResourceHash,
    ImmutableArray<Client110MainMissionRow> Daily, ImmutableArray<Client110MainMissionRow> Weekly)
{
    public int Rest { get; init; }
    public int Changes { get; init; }
    public int DailyPoints { get; init; }
    public int WeeklyPoints { get; init; }
    public int DailyTier { get; init; } = -1;
    public int WeeklyTier { get; init; } = -1;
    public ImmutableHashSet<int> DailyMilestones { get; init; } = ImmutableHashSet<int>.Empty;
    public ImmutableHashSet<int> WeeklyMilestones { get; init; } = ImmutableHashSet<int>.Empty;
    public uint AccountFame { get; init; }
}

public static class Client110MainMissionRules
{
    public static int DayAt(long now) => Client110ReturnState.DayAt(now);

    public static int WeekAt(long now)
    {
        int day = DayAt(now);
        return day - day % 7; // Unix day 0 was Thursday. Local period rolls at 06:00 CST.
    }

    public static Client110MainMissionState Refresh(Client110MainMissionState? state, Client110MainMissionCatalog catalog,
        int level, uint fame, long now, uint seed, uint accountFame = 0, bool guildMember = false)
    {
        int day = DayAt(now), week = WeekAt(now);
        if (state is { } previous && (previous.Day > day || previous.Week > week))
            throw new InvalidDataException("Main mission clock predates the persisted period");
        uint best = Math.Max(fame, accountFame);
        var next = state ?? new Client110MainMissionState(0, 0, catalog.ResourceHash, [], []);
        if (next.ResourceHash != catalog.ResourceHash && (next.Day == day || next.Week == week))
            throw new InvalidDataException("Main mission resource changed during a frozen period");
        if (next.Day != day)
        {
            int completed = next.ResourceHash == catalog.ResourceHash
                ? next.Daily.Count(row => row.Slot != 3 && row.Progress >= Definition(catalog, false, row.Id).Count) : 0;
            int rest = next.Day == 0 ? 0 : (int)Math.Min(catalog.MaxRest, next.Rest + ((long)day - next.Day) * 3 - completed);
            next = next with { Day = day, Daily = Pick(catalog.Daily, level, fame, best, seed, guildMember, unchecked((uint)day * 0x9e3779b9u)), Rest = rest, Changes = 0,
                DailyPoints = 0, DailyMilestones = ImmutableHashSet<int>.Empty,
                DailyTier = Tier(catalog.DailyTiers, level, fame), ResourceHash = catalog.ResourceHash };
        }
        if (next.Week != week)
            next = next with { Week = week, Weekly = Pick(catalog.Weekly, level, fame, best, seed ^ 0x79e4582bu),
                WeeklyPoints = 0, WeeklyMilestones = ImmutableHashSet<int>.Empty,
                WeeklyTier = Tier(catalog.WeeklyTiers, level, best), AccountFame = best, ResourceHash = catalog.ResourceHash };
        return next;
    }

    private static int Tier(ImmutableArray<Client110MainMissionTier> tiers, int level, uint fame)
        => tiers.Where(row => level >= row.Level && fame >= row.Fame).OrderByDescending(row => row.Fame)
            .ThenByDescending(row => row.Level).Select(row => row.Id).DefaultIfEmpty(-1).First();

    private static ImmutableArray<Client110MainMissionRow> Pick(ImmutableArray<Client110MainMissionDefinition> rows,
        int level, uint fame, uint accountFame, uint seed, bool guildMember = false, uint? limitedSeed = null)
    {
        var selected = ImmutableArray.CreateBuilder<Client110MainMissionRow>();
        foreach (var group in rows.Where(row => Qualified(row, level, fame, accountFame) && (guildMember || row.Goal != Client110MainMissionGoal.GuildChat)).GroupBy(row => row.Slot).OrderBy(group => group.Key))
        {
            var candidates = group.GroupBy(row => row.Variant).Select(variants => variants
                .OrderByDescending(row => row.Fame).ThenByDescending(row => row.Level).ThenBy(row => row.Id).First())
                .OrderBy(row => row.Id).ToArray();
            uint draw = group.Key == 3 && limitedSeed is { } shared ? shared : seed;
            selected.Add(new(group.Key, candidates[(int)((draw + (uint)group.Key * 101u) % (uint)candidates.Length)].Id));
        }
        return selected.ToImmutable();
    }

    private static bool Qualified(Client110MainMissionDefinition row, int level, uint fame, uint accountFame)
        => level >= row.Level && (row.AccountFame ? accountFame : fame) >= row.Fame;

    public static Client110MainMissionDefinition Definition(Client110MainMissionCatalog catalog, bool weekly, int id)
        => (weekly ? catalog.Weekly : catalog.Daily).SingleOrDefault(row => row.Id == id)
            ?? throw new InvalidDataException("Unknown main mission");

    public static Client110MainMissionRow Selected(Client110MainMissionState state, bool weekly, int slot)
        => (weekly ? state.Weekly : state.Daily).SingleOrDefault(row => row.Slot == slot)
            ?? throw new InvalidDataException("Main mission slot is empty");

    public static Client110MainMissionState Observe(Client110MainMissionState state, Client110MainMissionCatalog catalog,
        Client110MainMissionGoal goal, int target = 0, int count = 1, int monsterType = -1)
    {
        if (count <= 0) return state;
        var daily = Advance(state.Daily, false);
        var weekly = Advance(state.Weekly, true);
        return daily == state.Daily && weekly == state.Weekly ? state : state with { Daily = daily, Weekly = weekly };

        ImmutableArray<Client110MainMissionRow> Advance(ImmutableArray<Client110MainMissionRow> rows, bool isWeekly)
        {
            var updated = rows;
            foreach (var row in rows)
            {
                if (row.Claimed) continue;
                var definition = Definition(catalog, isWeekly, row.Id);
                bool match = definition.Goal switch
                {
                    Client110MainMissionGoal.ProperClear => goal == Client110MainMissionGoal.DungeonClear && catalog.ProperDungeons.Contains(target),
                    Client110MainMissionGoal.HigherClear => goal == Client110MainMissionGoal.DungeonClear && catalog.HigherDungeons.Contains(target),
                    Client110MainMissionGoal.DungeonClear => goal == definition.Goal && definition.Conditions.Contains(target),
                    Client110MainMissionGoal.ProperKill => goal == definition.Goal && catalog.ProperDungeons.Contains(target)
                        && !definition.Conditions.IsEmpty && definition.Conditions[0] == monsterType,
                    _ => goal == definition.Goal
                };
                if (match && row.Progress < definition.Count)
                    updated = updated.Replace(row, row with { Progress = checked((int)Math.Min(definition.Count, (long)row.Progress + count)) });
            }
            return updated;
        }
    }

    public static Client110MainMissionState Claim(Client110MainMissionState state, Client110MainMissionCatalog catalog,
        bool weekly, int slot)
    {
        var row = Selected(state, weekly, slot);
        var definition = Definition(catalog, weekly, row.Id);
        if (row.Claimed || row.Progress < definition.Count)
            throw new InvalidDataException("Main mission is incomplete or already claimed");
        var claimed = row with { Claimed = true };
        if (weekly)
            return state with { Weekly = state.Weekly.Replace(row, claimed), WeeklyPoints = Math.Min(200, state.WeeklyPoints + definition.Points) };
        bool bonus = HasRestBonus(state, catalog, slot);
        var next = state with
        {
            Daily = state.Daily.Replace(row, claimed),
            DailyPoints = Math.Min(150, state.DailyPoints + definition.Points),
            Rest = bonus ? state.Rest - catalog.RestPerBonus : state.Rest
        };
        next = Observe(next, catalog, Client110MainMissionGoal.DailyClaim);
        return slot == 3 ? Observe(next, catalog, Client110MainMissionGoal.LimitedClaim) : next;
    }

    public static bool HasRestBonus(Client110MainMissionState state, Client110MainMissionCatalog catalog, int slot)
        => slot != 3 && state.Rest >= catalog.RestPerBonus;

    public static int ChangeCost(Client110MainMissionState state, Client110MainMissionCatalog catalog)
    {
        if (state.Changes < catalog.FreeChanges) return 0;
        int paid = state.Changes - catalog.FreeChanges + 1;
        for (int i = 0; i < catalog.ChangeCosts.Length; i += 2)
            if (paid <= catalog.ChangeCosts[i]) return catalog.ChangeCosts[i + 1];
        throw new InvalidDataException("No further daily mission changes are available");
    }

    public static Client110MainMissionState Reroll(Client110MainMissionState state, Client110MainMissionCatalog catalog,
        int slot, int level, uint fame, uint seed, bool guildMember = false)
    {
        var old = Selected(state, false, slot);
        if (slot == 3 || old.Claimed)
            throw new InvalidDataException("Cannot change a limited or claimed daily mission");
        var pool = catalog.Daily.Where(row => row.Slot == slot && row.Id != old.Id).ToImmutableArray();
        var replacement = Pick(pool, level, fame, state.AccountFame, seed, guildMember).SingleOrDefault();
        if (replacement is null)
            throw new InvalidDataException("No supported alternative for this daily mission");
        return state with { Daily = state.Daily.Replace(old, replacement), Changes = checked(state.Changes + 1) };
    }
}
