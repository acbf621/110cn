using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalValorTraceTrade(uint NotificationNpc,ImmutableHashSet<uint> Merchants,
    ImmutableDictionary<uint,uint> GoldPrices,uint MedalLimit,uint GoldLimit)
{
    // Reserved NPC-counter source identities, outside the live item template index.
    public const uint MedalQuotaProduct = int.MaxValue;
    public const uint GoldQuotaProduct = int.MaxValue - 1;
    public const DayOfWeek WeeklyResetDay = DayOfWeek.Thursday;

    public static LocalNpcPurchasePlan PlanGold(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalValorTraceGoldProof proof,ILocalCommerceCatalog catalog)
    {
        LocalAssetsRules.Validate(before,account);
        var trade = catalog.ValorTraceTrade ?? throw new InvalidDataException("110CN valor trace trader is unavailable");
        var sale = proof.Sale;
        if (sale.Shop != uint.MaxValue || !trade.Merchants.Contains(sale.Npc)
            || !LocalChannelTownScene.ReadyTown(account,proof.TownScene) || sale.Rows is not {Length:1})
            throw new InvalidDataException("110CN valor trace gold exchange requires its native merchant and one source stack");

        catalog.RequireNpc(proof.TownScene?.TownCharacter(account) ?? account.Selected!, sale.Npc);
        var input = sale.Rows[0];
        var row = LocalItemRules.All(before).SingleOrDefault(item => item.Location == 0 && item.Slot == input.Slot);
        uint count = input.Count;
        if (input.List != 0 || row is not {Template.Kind:LocalItemKind.Stackable} || count == 0 || count > row.Count
            || row.Attributes.Locked || row.Attributes.ExpiresAt is not { } expiry || expiry <= proof.PurchasedAt.ToUnixTimeSeconds()
            || !trade.GoldPrices.TryGetValue(row.Template.TemplateId,out var price))
            throw new InvalidDataException("110CN valor trace gold exchange has no eligible source");

        var window = Window(before,GoldQuotaProduct,proof.PurchasedAt);
        if (window.Future || count > trade.GoldLimit || window.Used > trade.GoldLimit - count)
            throw new InvalidDataException("110CN valor trace gold exchange limit reached");
        var plan = LocalAssetMutations.PlanChange(account,before,[new(row.InstanceId,count,row)],[],new(Gold:checked((long)count*price)));
        plan = plan with { CashPurchases = plan.CashPurchases.SetItem(LocalNpcPurchaseRules.Counter(GoldQuotaProduct),
            new(window.Start,checked(window.Used+count))) };
        return new(account.Selected!,plan){QuotaDeadline=Math.Min(window.Reset,expiry)};
    }

    public static LocalCashPurchaseWindow Window(LocalAssetsSnapshot assets,uint quotaProduct,DateTimeOffset now)
        => LocalCashPurchaseLimits.Resolve(LocalCashPurchasePeriod.Weekly,now,
            assets.CashPurchases.GetValueOrDefault(LocalNpcPurchaseRules.Counter(quotaProduct)),WeeklyResetDay);

    public LocalValorTraceCounts Counts(LocalAssetsSnapshot assets,DateTimeOffset now)
        => new(NotificationNpc,
            (ushort)Math.Min(Window(assets,GoldQuotaProduct,now).Used,GoldLimit),
            (ushort)Math.Min(Window(assets,MedalQuotaProduct,now).Used,MedalLimit));
}

public sealed record LocalValorTraceCounts(uint Npc,ushort GoldUsed,ushort MedalsUsed);

public sealed record LocalValorTraceGoldProof(LocalSellCommand Sale,DateTimeOffset PurchasedAt,LocalChannelTownScene? TownScene)
    : LocalNpcTradeProof(PurchasedAt);
