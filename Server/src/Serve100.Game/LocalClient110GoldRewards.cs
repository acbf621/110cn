using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Serve100.Game;

/// <summary>
/// 110 级普通/英豪/神界白图、风暴幽城与风暴逆鳞的金币产出倍率规则（方案 B：统一 ×3 倍，
/// 覆盖地上怪物/物件金币与通关免费/付费翻牌金币；100 级副本及风暴航路保持原有规则不变）。
/// </summary>
public static class LocalClient110GoldRewards
{
    public const uint GoldMultiplier = 3u;
    public const string GroundPolicy = "LocalClient110Gold/normal-and-storm-gold-amount3/v1";
    public const string CardPolicy = "LocalClient110CardGold/normal-and-storm-amount3/v1";

    private static readonly ImmutableHashSet<uint> SupportedIds =
    [
        // 雷米迪奥斯的圣域（WM 324）：白色大地/圣殿贝里科蒂斯（普通+英豪）+ 100~101 升级白图
        100002950u, 100002951u, 100002952u, 100002953u, 100002975u, 100003025u, 100002976u,
        // 毁坏的寂静城（WM 326）：王之摇篮/海伯伦的预言所（普通+英豪）+ 106~107 升级白图
        100002964u, 100002974u, 100002965u, 100002969u, 100002980u, 100002981u,
        // 永恒之光研究所（WM 327）：纳瑟乌森林/永恒之光研究所（普通+英豪）+ 108~109 升级白图
        100002676u, 400001567u, 400001565u, 400001566u, 100002982u, 100002983u,
        // 诺斯匹斯（WM 329）：柯涅恩山/昆法特（普通+英豪）+ 102~105 升级白图
        100002962u, 100002963u, 100002705u, 100002706u, 100002977u, 100002978u, 100002979u,
        // 神界白海 6 张普通地下城（WM 352/372/353/354）
        100003306u, 100003307u, 100003308u, 100003309u, 100003310u, 100003311u,
        // 风暴幽城（普通/冒险）
        400002192u, 400002193u,
        // 风暴逆鳞（每周/普通）
        100003221u, 100003220u, 100003294u, 100003295u, 100003296u, 100003297u
    ];

    public static bool Supported(uint dungeonId) => SupportedIds.Contains(dungeonId);

    public static ImmutableArray<LocalDungeonDropReward> GoldRewards(
        LocalDungeonState run,
        ImmutableArray<LocalDungeonDropReward> rewards)
    {
        if (!Supported(run.Definition?.Id ?? 0u) || rewards.IsDefaultOrEmpty || !rewards.Any(reward => reward.IsGold && reward.Gold > 0))
            return rewards;
        return rewards.Select(reward =>
        {
            if (!reward.IsGold || reward.Gold == 0)
                return reward;
            if (reward.Gold > uint.MaxValue / GoldMultiplier)
                throw new InvalidDataException("Client110 gold reward exceeds its supported amount");
            return reward with { Gold = reward.Gold * GoldMultiplier };
        }).ToImmutableArray();
    }

    public static LocalDungeonCardRewardPlan? Apply(LocalDungeonState run, LocalDungeonCardRewardPlan? reward)
    {
        if (reward is null || !Supported(run.Definition?.Id ?? 0u) || reward.Gold == 0)
            return reward;
        LocalDungeonSettlementRules.ValidateFreePlan(reward);
        return reward with { Gold = Scale(reward.Gold), ResourceHash = Hash(reward.ResourceHash) };
    }

    public static LocalDungeonPaidCardRewardPlan? Apply(LocalDungeonState run, LocalDungeonPaidCardRewardPlan? reward)
    {
        if (reward is null || !Supported(run.Definition?.Id ?? 0u) || reward.Gold == 0)
            return reward;
        LocalDungeonSettlementRules.ValidatePaidPlan(reward);
        return reward with { Gold = Scale(reward.Gold), ResourceHash = Hash(reward.ResourceHash) };
    }

    private static uint Scale(uint value)
    {
        if (value > uint.MaxValue / GoldMultiplier)
            throw new InvalidDataException("Client110 card gold exceeds its supported amount");
        return value * GoldMultiplier;
    }

    private static string Hash(string source)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(CardPolicy + "\n" + source)));
}
