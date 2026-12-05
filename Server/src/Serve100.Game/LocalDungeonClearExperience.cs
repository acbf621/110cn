using System.Collections.Immutable;

namespace Serve100.Game;

public interface ILocalDungeonClearExperienceCatalog
{
    LocalDungeonClearExperienceRate ClearExperience { get; }
    LocalDungeonRankExperienceRate? RankExperience=>null;
}
public sealed record LocalDungeonClearExperienceRate(string ResourceHash,decimal Multiplier);
public sealed record LocalDungeonClearExperienceProof(string Policy,LocalDungeonClearExperienceRate Rate,ulong Before,ulong After)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LocalDungeonRankExperienceRate? Rank {get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public byte? GrowthBonusPercent {get;init;}
}
public sealed record LocalDungeonRankExperienceRate(string ResourceHash,ImmutableArray<byte> Grades,ImmutableArray<decimal> Rates);

public static class LocalDungeonClearExperienceRules
{
    // Explicit local policy: committed kill EXP is the base. Its level, dungeon
    // and event multipliers have already been applied; never apply them twice.
    public const string Policy="CommittedMonsterTotalClear/v1";
    public static bool Eligible(LocalDungeonDefinition definition)=>!definition.DisableExperience
        &&!definition.DisableClearReward&&definition.UsesOrdinaryRewards;
    public static uint Award(ImmutableArray<uint> totals,LocalDungeonClearExperienceRate rate,ulong before)
        =>Award(totals,rate,before,growthBonusPercent:null);
    public static uint Award(ImmutableArray<uint> totals,LocalDungeonClearExperienceRate rate,ulong before,byte? growthBonusPercent)
    {
        if(totals.IsDefault||totals.Length!=4||rate is null||rate.ResourceHash is not {Length:64}
            ||rate.ResourceHash.Any(c=>!Uri.IsHexDigit(c))||rate.Multiplier<0||rate.Multiplier>1000)
            throw new InvalidDataException("Invalid clear experience source");
        if(growthBonusPercent is not (null or LocalDungeonCombatRules.GrowthContractBonusPercent))
            throw new InvalidDataException("Invalid clear experience growth contract bonus");
        decimal sum=totals.Aggregate(0m,(n,value)=>n+value);
        uint amount=(uint)Math.Min(uint.MaxValue,decimal.Truncate(sum*rate.Multiplier));
        if(growthBonusPercent is {} bonus)
            amount=(uint)Math.Min((ulong)uint.MaxValue,(ulong)amount*(100UL+bonus)/100UL);
        return (uint)Math.Min(amount,ulong.MaxValue-before);
    }
    public static void ValidateRank(LocalDungeonRankExperienceRate rate)
    {
        if(rate.ResourceHash is not {Length:64}||rate.ResourceHash.Any(c=>!Uri.IsHexDigit(c))
            ||rate.Grades.IsDefault||rate.Grades.Length!=8||rate.Rates.IsDefault||rate.Rates.Length!=5
            ||rate.Grades.Any(n=>n>100)||rate.Grades.Zip(rate.Grades.Skip(1)).Any(p=>p.First<=p.Second)
            ||rate.Rates.Any(n=>n<0||n>1000))throw new InvalidDataException("Invalid rank experience resources");
    }
    public static uint RankAward(uint basis,byte score,LocalDungeonRankExperienceRate rate,ulong before)
    {
        ValidateRank(rate);if(score>100)throw new InvalidDataException("Rank percentage exceeds100");
        if(basis>ulong.MaxValue-before)throw new InvalidDataException("Clear basis exceeds remaining experience space");
        int index=-1;for(int i=0;i<5;i++)if(score>=rate.Grades[i]){index=4-i;break;}
        if(index<0)return 0;
        uint award=(uint)Math.Min(uint.MaxValue-basis,decimal.Truncate(basis*rate.Rates[index]));
        return (uint)Math.Min(award,ulong.MaxValue-before-basis);
    }
    public static void Validate(LocalDungeonSettlementReceiptResult result,LocalDungeonState run)
    {
        if(result.ClearExperience is not {} proof)
        {
            if(result.ClearExperienceAward!=0||result.RankExperienceAward!=0)throw new InvalidDataException("Clear experience lacks a permanent policy proof");
            return; // Legacy zero-award receipts stay zero, including on replay.
        }
        if(run.Definition is not {} definition||!Eligible(definition)||result.OculusReward is not null
            ||proof.Policy!=Policy||proof.After<proof.Before
            ||proof.GrowthBonusPercent is not (null or LocalDungeonCombatRules.GrowthContractBonusPercent)
            ||proof.After-proof.Before!=(ulong)result.ClearExperienceAward+result.RankExperienceAward
            ||Award(result.MonsterExperienceTotals,proof.Rate,proof.Before,proof.GrowthBonusPercent)!=result.ClearExperienceAward)
            throw new InvalidDataException("Frozen clear experience conflicts with its source or restrictions");
        uint rank=proof.Rank is {} rate?RankAward(result.ClearExperienceAward,result.RankPoint,rate,proof.Before):0;
        if(rank!=result.RankExperienceAward)throw new InvalidDataException("Rank experience differs from its frozen resources and score");
    }
}
