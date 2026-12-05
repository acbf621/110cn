using System.Buffers.Binary;
using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalAuctionItemPermission(uint TemplateId,string ResourceHash,LocalMailAttachmentRule Rule,
    bool LifetimeRestricted=false,int TradeLimit=0,bool AccountAfterTrade=false,bool DailyDeletion=false);

public static class LocalAuctionItemRules
{
    // These three guild construction tickets have a verified daily-delete PVF and ordinary inventory owner.
    public static bool DailyTicket(uint id)=>id is 10157012 or 10157013 or 10157014;

    internal static bool DailyDeadline(LocalItemAsset row,long listedAt)
    {
        if(!DailyTicket(row.Template.TemplateId)||row.Template is not {Kind:LocalItemKind.Stackable,PvfGiftItem:true,DailyDeletion:true,
                RelativeLifetimeSeconds:0,ResourceExpiration:null,WeeklyDeletionDay:null,FatigueTimeMonthlyDeletion:false,TradePolicy:null}
            ||row.Attributes.ExpiresAt is not (>0 and <=int.MaxValue)||!LocalItemRules.OrdinaryNew(row))return false;
        long expiry=row.Attributes.ExpiresAt.Value;
        // The acquisition owner freezes the next 06:00 UTC+8. Reject later days and non-reset timestamps.
        return expiry>listedAt&&expiry-listedAt<=LocalAuctionRules.LifetimeSeconds&&(expiry+2*3600)%86400==0;
    }
    internal static bool EscrowDeadline(LocalItemAsset row,long listedAt)=>DailyDeadline(row,listedAt)
        ||row.Template.TradePolicy is not null&&row.Attributes.TradeState is not null&&LocalItemTradeRules.SupportedDeadline(row,listedAt);

    public static void RequireTradable(LocalItemAsset row,ILocalAuctionPolicy policy,long now)
    {
        LocalItemTradeRules.ValidateState(row);
        if(row.Attributes.Locked)throw new InvalidDataException("Auction item is locked");
        if(LocalWeiyangAssetRules.IsWeiyang(row.Template))
        {
            if(now<=0||row.Count!=1||LocalWeiyangAssetRules.Worn(row)||!LocalWeiyangAssetRules.SupportedNew(row))
                throw new InvalidDataException("Auction cannot prove complete Weiyang instance transfer permission");
            var verified=policy.WeiyangTradeTemplate(row.Template.TemplateId);
            if(verified is null||!LocalItemRules.SameBoxSourceTemplate(row.Template,verified))
                throw new InvalidDataException("Auction cannot prove complete Weiyang instance transfer permission");
            if(row.Template.Kind==LocalItemKind.WeiyangOdd)
            {
                bool oddTradable=row.Template.Weiyang!.AttachType=="[trade]"&&row.Attributes.Binding==0
                    ||row.Template.Weiyang.AttachType=="[sealing]"&&row.Attributes.Binding==1;
                if(!oddTradable)throw new InvalidDataException("Auction attachment permission differs from the current seal or binding");
            }
            else if(row.Template.Weiyang!.AttachType=="[account]"||row.Attributes.Binding!=0||row.Attributes.TradeState is {Completed:>0})
            {
                throw new InvalidDataException("Auction attachment permission differs from the current seal or binding");
            }
            return;
        }
        var rule=policy.AuctionAttachment(row.Template.TemplateId);
        if(now<=0||row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment or LocalItemKind.Stackable)
            ||row.Attributes.Amalgamation is not null||row.Attributes.Selection is not null||!row.Detail.IsDefaultOrEmpty
            ||rule is null||rule.TemplateId!=row.Template.TemplateId||rule.ResourceHash!=row.Template.ResourceHash
            ||rule.Rule==LocalMailAttachmentRule.TradeLimit&&rule.TradeLimit==0
            ||row.Raw119.Length!=119||row.Raw119[13]!=row.Attributes.Binding)
            throw new InvalidDataException("Auction cannot prove complete ordinary instance transfer permission");
        if(rule.LifetimeRestricted||row.Attributes.ExpiresAt is not null||row.Template.ResourceExpiration is not null
            ||row.Template.RelativeLifetimeSeconds!=0||row.Template.DailyDeletion||row.Template.WeeklyDeletionDay is not null
            ||row.Template.FatigueTimeMonthlyDeletion||BinaryPrimitives.ReadInt32LittleEndian(row.Raw119.AsSpan(56,4))!=0)
        {
            bool finite=rule.TradeLimit>0&&policy.TradeTemplate(row.Template.TemplateId) is {} prepared
                &&LocalItemRules.SameBoxSourceTemplate(row.Template,prepared)&&LocalItemTradeRules.SupportedDeadline(row,now)
                &&rule.Rule is LocalMailAttachmentRule.Free or LocalMailAttachmentRule.TradeLimit;
            if(!rule.LifetimeRestricted||!(rule.DailyDeletion&&rule.Rule==LocalMailAttachmentRule.Free&&DailyDeadline(row,now)||finite))
                throw new InvalidDataException("Auction item lifetime is unsupported or has no matching unexpired deadline");
        }
        if(LocalSharedMaterialRules.TrySlot(row.Template.TemplateId,out _)&&(!LocalSharedMaterialRules.Plain(row)||rule.TradeLimit!=0))
            throw new InvalidDataException("Auction shared material cannot be claimed into its native fixed slot");
        if(rule.TradeLimit!=0)
        {
            if(rule.TradeLimit is <1 or >15||row.Attributes.TradeState is not {} state||state.Completed>=state.Limit
                ||state.Limit!=rule.TradeLimit||state.ResourceHash!=rule.ResourceHash||state.AccountAfterTrade!=rule.AccountAfterTrade)
                throw new InvalidDataException("Auction finite trade has no initial creation proof or is exhausted");
        }
        else if(row.Attributes.TradeState is not null||rule.AccountAfterTrade||row.Template.AccountAfterFirstTrade)
            throw new InvalidDataException("Auction resource lost its finite trade policy");
        bool equipment=row.Template.Kind!=LocalItemKind.Stackable;
        if(rule.Rule is LocalMailAttachmentRule.Free or LocalMailAttachmentRule.TradeLimit?row.Attributes.Binding!=0
            :rule.Rule!=LocalMailAttachmentRule.Sealed||!equipment||row.Attributes.Binding!=1||!row.Template.InitialSealed)
            throw new InvalidDataException("Auction attachment permission differs from the current seal or binding");
        if(equipment&&((row.Raw119[10]&31)!=(row.Attributes.Reinforcement&31)
            ||row.Attributes.Reinforcement>31&&row.Attributes.Reinforcement!=row.Raw119[10]||row.Raw119[87]!=row.Attributes.Forge
            ||BinaryPrimitives.ReadUInt32LittleEndian(row.Raw119.AsSpan(14,4))!=row.Attributes.Enchantment
            ||row.Raw119[18]!=row.Attributes.EnchantUpgradeCount||row.Raw119[19]!=row.Attributes.VisibleAmplificationType
            ||BinaryPrimitives.ReadUInt16LittleEndian(row.Raw119.AsSpan(20,2))!=row.Attributes.VisibleAmplificationValue))
            throw new InvalidDataException("Auction native core differs from its complete saved equipment attributes");
    }
    public static LocalItemAsset Transfer(LocalItemAsset source,ILocalAuctionPolicy policy,long now)
    {
        RequireTradable(source,policy,now);
        return LocalItemTradeRules.AdvanceTransfer(source);
    }
    public static ImmutableHashSet<byte> MagicOptionIds(LocalItemAsset source)
    {
        if(source.Attributes.MagicSeal is {} typed)return typed.Options.Select(o=>o.Id).ToImmutableHashSet();
        if(source.Raw119.Length!=119)throw new InvalidDataException("Auction option matching requires a complete item core");
        var raw=source.Raw119.AsSpan();var options=new List<byte>();
        for(int i=0;i<3;i++)if(raw[72+i]!=0)options.Add(raw[72+i]);
        if(raw[71]!=options.Count)throw new InvalidDataException("Auction option count differs from its complete saved item");
        if(options.Count>0&&raw[82]!=byte.MaxValue)
        {
            if(raw[82]>=options.Count||raw[82]!=(raw[83]&3)||raw[84]==0)
                throw new InvalidDataException("Auction changed option index differs from its actual replacement");
            options[raw[82]]=raw[84];
        }
        return options.ToImmutableHashSet();
    }
}
