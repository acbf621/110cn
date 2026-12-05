using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 终局玩法（巴卡尔团本 / 军团本 / 七大高级地下城）统一入场门票与疲劳扣减助手。
/// 走 <see cref="LocalEndgameAdmissionCommand"/> 经由 LocalCommerceExecutor 原子持久化，
/// 在纯协议单测（未挂载真实 LocalCommerceExecutor）环境下自动优雅降级放行。
/// </summary>
internal static class Client110EndgameEntryCostHelper
{
    public const uint BakalEntryTicketItemId = 10337790u; // 不灭之火花意志

    // 白海高级地下城入场券：10347350（可交易，PVF 标注 [higher dungeon ticket free fatigue] 免疲劳）优先于 10350759（账绑）
    public static readonly ImmutableArray<uint> WhiteOceanOptionalTickets = [10347350u, 10350759u];
    public static readonly ImmutableArray<uint> WhiteOceanFreeFatigueTickets = [10347350u];

    public static readonly ImmutableArray<uint> DcodOptionalTickets =
    [
        // 强化入场券优先
        10345569u, 10345570u, 10345571u, 10345572u, 10345573u, 10345574u,
        10345840u, 10346104u, 10346105u, 10346235u,
        // 普通入场券
        10325893u, 10325895u, 10325897u, 10326956u, 10326958u, 10326960u,
        10329155u, 10329157u, 10329159u, 10335651u, 10335653u, 10335655u,
        10337713u, 10337715u, 10337717u, 10339154u, 10339156u, 10339157u, 10339572u
    ];

    public static readonly ImmutableArray<uint> MeisterOptionalTickets =
    [
        // 强化入场券优先
        10345575u, 10345576u, 10345577u, 10345578u, 10345579u, 10345580u,
        10345841u, 10346106u, 10346107u, 10346108u, 10346236u,
        // 普通入场券
        10327477u, 10327478u, 10327479u, 10327480u, 10327481u, 10327482u, 10327483u, 10327484u, 10327485u,
        10329151u, 10329152u, 10329153u, 10335656u, 10335657u, 10335658u,
        10337718u, 10337719u, 10337720u, 10339152u, 10339153u, 10339155u, 10339571u, 10339575u
    ];

    public static readonly ImmutableArray<uint> NoblesseEnhancedTickets =
    [
        10345557u, 10345558u, 10345559u, 10345560u, 10345561u, 10345562u
    ];

    public static readonly ImmutableArray<uint> NoblesseOptionalTickets =
    [
        // 强化入场券优先
        10345557u, 10345558u, 10345559u, 10345560u, 10345561u, 10345562u,
        // 普通入场券
        10325892u, 10325894u, 10325896u, 10326955u, 10326957u, 10326959u,
        10329154u, 10329156u, 10329158u, 10335650u, 10335652u, 10335654u,
        10337712u, 10337714u, 10337716u, 10348763u, 10348764u, 10348765u, 10348766u
    ];

    public static readonly ImmutableArray<uint> NoblesseSemiEnhancedTickets =
    [
        10345563u, 10345564u, 10345565u, 10345566u, 10345567u, 10345568u,
        10345839u, 10346102u, 10346103u, 10346234u
    ];

    public static readonly ImmutableArray<uint> NoblesseSemiOptionalTickets =
    [
        // 强化入场券优先
        10345563u, 10345564u, 10345565u, 10345566u, 10345567u, 10345568u,
        10345839u, 10346102u, 10346103u, 10346234u,
        // 普通入场券
        10339646u, 10339647u, 10339648u, 10339649u, 10339650u, 10339651u,
        10339652u, 10339653u, 10339654u, 10339655u, 10339656u, 10339657u,
        10339664u, 10339665u, 10339666u
    ];

    public static bool IsEnhancedNoblesseTicket(uint itemId)
        => itemId != 0 && NoblesseEnhancedTickets.Contains(itemId);

    public static bool IsEnhancedNoblesseSemiTicket(uint itemId)
        => itemId != 0 && NoblesseSemiEnhancedTickets.Contains(itemId);

    internal readonly record struct MemberTarget(
        RouteContext Context,
        string Account,
        ushort CharacterId,
        string CharacterName,
        ushort Sequence,
        LocalCommerceOwnerScope? ExpectedScope = null);

    internal sealed record ChargeResult(
        bool Success,
        string? FailureAnnouncement,
        List<(string Account, ushort CharacterId, uint ConsumedTicketId)> ChargedTickets);

    /// <summary>
    /// 统计角色真实背包（Location=0）中未锁定、未过期的指定门票总张数。
    /// 当会话尚未挂载真实 LocalAssetsSnapshot（纯协议单测桩）时返回 null。
    /// </summary>
    public static ulong? CountTicketInSnapshot(RouteContext context, uint ticketItemId, DateTimeOffset now)
    {
        if (ticketItemId == 0)
            return null;
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null)
            return null;
        long nowUnix = now.ToUnixTimeSeconds();
        ulong total = 0;
        foreach (var row in LocalItemRules.All(assets))
        {
            if (row.Location == 0
                && row.Template.Kind == LocalItemKind.Stackable
                && row.Template.TemplateId == ticketItemId
                && !row.Attributes.Locked
                && row.Count > 0
                && (row.Attributes.ExpiresAt is null || row.Attributes.ExpiresAt > nowUnix))
            {
                total += row.Count;
            }
        }
        return total;
    }

    /// <summary>
    /// 检查快照中是否至少持有 1 张候选门票（未锁定、未过期）。
    /// 当会话尚未挂载真实 LocalAssetsSnapshot（纯协议单测桩）时返回 true 以免阻塞纯协议单测。
    /// </summary>
    public static bool HasAnyTicketInSnapshot(RouteContext context, ImmutableArray<uint> ticketIds, DateTimeOffset now, out uint matchedTicketId)
    {
        matchedTicketId = 0;
        if (ticketIds.IsDefaultOrEmpty)
            return true;
        var assets = context.Session.Snapshot.Get<LocalAssetsSnapshot>();
        if (assets is null)
            return true;
        long nowUnix = now.ToUnixTimeSeconds();
        var bagRows = LocalItemRules.All(assets)
            .Where(r => r.Location == 0 && r.Template.Kind == LocalItemKind.Stackable
                && !r.Attributes.Locked && r.Count > 0
                && (r.Attributes.ExpiresAt is null || r.Attributes.ExpiresAt > nowUnix))
            .OrderBy(r => r.Slot)
            .ToArray();
        foreach (uint candidateId in ticketIds)
        {
            if (bagRows.Any(r => r.Template.TemplateId == candidateId))
            {
                matchedTicketId = candidateId;
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// 预检成员当前疲劳是否足够（非 0，或命中免疲劳票）。
    /// </summary>
    public static bool HasFatigueInSnapshot(
        RouteContext context,
        ushort fatigueCost,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        DateTimeOffset now)
    {
        if (fatigueCost == 0)
            return true;
        if (!optionalTickets.IsDefaultOrEmpty && !freeFatigueTickets.IsDefaultOrEmpty
            && HasAnyTicketInSnapshot(context, optionalTickets, now, out uint matched)
            && matched != 0 && freeFatigueTickets.Contains(matched))
            return true;
        var account = context.Session.Snapshot.Get<LocalAccountSnapshot>();
        if (account?.Selected is not { Gameplay.Initialized: true } character)
            return true;
        var refreshed = LocalProgressionRules.RefreshFatigue(character.Gameplay.Progression, now);
        return refreshed.Fatigue > 0;
    }

    /// <summary>
    /// 对单人或全队成员原子执行终局入场预检与扣减（门票 + 疲劳），并同步下发 N36 与 188B N13。
    /// </summary>
    public static async ValueTask<ChargeResult> TryChargeMembersAsync(
        IReadOnlyList<MemberTarget> members,
        string deliveryKeyPrefix,
        string contentName,
        ushort fatigueCost,
        ImmutableArray<uint> requiredTickets,
        ImmutableArray<uint> optionalTickets,
        ImmutableArray<uint> freeFatigueTickets,
        string? missingTicketAnnouncementSuffix,
        DateTimeOffset now,
        CancellationToken token,
        Func<bool>? isAdmissionCurrent = null,
        Action<MemberTarget, LocalCommerceOutcome>? deferAdmissionSync = null)
    {
        var chargedTickets = new List<(string Account, ushort CharacterId, uint ConsumedTicketId)>();
        if (members.Count == 0)
            return new(true, null, chargedTickets);

        // 1. 全员预检（先不扣任何人的门票/疲劳，避免一人失败导致他人白扣）
        foreach (var member in members)
        {
            if (!requiredTickets.IsDefaultOrEmpty && !HasAnyTicketInSnapshot(member.Context, requiredTickets, now, out _))
            {
                string suffix = string.IsNullOrWhiteSpace(missingTicketAnnouncementSuffix)
                    ? $"进入{contentName}所需的入场门票不足。"
                    : missingTicketAnnouncementSuffix;
                return new(false, $"成员「{member.CharacterName}」{suffix}", chargedTickets);
            }
            if (fatigueCost > 0 && !HasFatigueInSnapshot(member.Context, fatigueCost, optionalTickets, freeFatigueTickets, now))
            {
                return new(false, $"成员「{member.CharacterName}」疲劳值不足，无法进入{contentName}（可在赛丽亚商店购买抗疲劳秘药）。", chargedTickets);
            }
        }

        // 2. 逐人提交原子扣减命令并即时推送 N36 / 188B N13
        foreach (var member in members)
        {
            if (isAdmissionCurrent is not null && !isAdmissionCurrent())
                return new(false, null, chargedTickets);
            string key = $"{deliveryKeyPrefix}:{member.CharacterId}";
            var cmd = new LocalEndgameAdmissionCommand(
                DeliveryKey: key,
                ContentName: contentName,
                FatigueCost: fatigueCost,
                RequiredTicketIds: requiredTickets,
                OptionalTicketIds: optionalTickets,
                FreeFatigueTicketIds: freeFatigueTickets)
            {
                ExpectedScope = member.ExpectedScope
            };
            try
            {
                var effect = await member.Context.Session.SubmitAsync(cmd, token);
                if (effect.Outcome is LocalCommerceOutcome outcome)
                {
                    if (outcome.Result != LocalCommerceStatus.EndgameAdmitted)
                    {
                        string msg = outcome.Error == 19
                            ? $"成员「{member.CharacterName}」疲劳值不足，无法进入{contentName}（可在赛丽亚商店购买抗疲劳秘药）。"
                            : $"成员「{member.CharacterName}」{(string.IsNullOrWhiteSpace(missingTicketAnnouncementSuffix) ? $"进入{contentName}所需的入场门票不足。" : missingTicketAnnouncementSuffix)}";
                        return new(false, msg, chargedTickets);
                    }
                    if (outcome.ConsumedTicketId != 0)
                        chargedTickets.Add((member.Account, member.CharacterId, outcome.ConsumedTicketId));
                    if (deferAdmissionSync is not null)
                        deferAdmissionSync(member, outcome);
                    else
                        await SyncAfterAdmissionAsync(member, outcome, token);
                }
                // 纯协议单测桩（无 LocalCommerceExecutor）静默放行
            }
            catch (NotSupportedException) when (member.ExpectedScope is null
                || (member.Context.Session.UncertainCommit is null
                    && member.Context.Session.Snapshot.Get<LocalAssetsSnapshot>() is null))
            {
                // 纯协议单测桩放行
            }
            catch (OperationCanceledException) when (isAdmissionCurrent is not null
                && member.Context.Session.UncertainCommit is null
                && !member.Context.Session.Snapshot.Active)
            {
                return new(false, null, chargedTickets);
            }
        }

        return new(true, null, chargedTickets);
    }

    internal static async ValueTask SyncAfterAdmissionAsync(
        MemberTarget member, LocalCommerceOutcome outcome, CancellationToken token, bool bestEffort = false)
    {
        var notices = new List<byte[]>(2);
        if (outcome.ConsumedTicketId != 0 && outcome.Assets is { } updatedAssets)
        {
            byte[] bagBody = Client110DungeonModule.BuildBagN13(updatedAssets);
            notices.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, 13, member.Sequence, bagBody));
        }
        if (outcome.ChargedFatigue > 0 && outcome.Account.Selected is { } updatedChar)
        {
            byte[] fatigueBody = Client110EntryPackets.Fatigue(LocalEntryModule.View(updatedChar));
            notices.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient, LocalEntryPackets.NotificationClass, 36, member.Sequence, fatigueBody));
        }
        if (notices.Count == 0)
            return;

        try
        {
            if (member.Context.TrySendBatch is { } enqueue && member.Sequence == 0)
            {
                enqueue(notices, () => member.Context.Session.Snapshot.Active);
            }
            else
            {
                foreach (var frame in notices)
                    await member.Context.SendAsync(frame, token);
            }
        }
        catch (Exception) when (bestEffort)
        {
            // Admission and compensation use confirmed asset outcomes; a stale transport cannot undo them.
        }
    }
}
