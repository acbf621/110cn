using System.Text.Json.Serialization;

namespace Serve100.Game;

public sealed record LocalItemTradePolicy(int Limit,bool AccountAfterTrade,string ResourceHash);
public sealed record LocalItemTradeState(int Completed,int Limit,bool AccountAfterTrade,string ResourceHash);
public sealed partial record LocalItemTemplate
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalItemTradePolicy? TradePolicy {get;init;}
}
public sealed partial record LocalItemAttributes
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public LocalItemTradeState? TradeState {get;init;}
}
public static class LocalItemTradeRules
{
    public static bool SupportedDeadline(LocalItemAsset row,long at)
    {
        var t=row.Template;
        if(at is <=0 or >int.MaxValue||row.Attributes.ExpiresAt is not {} end||end<=at||end>int.MaxValue
            ||t.Kind!=LocalItemKind.Stackable||!(t.PvfGiftItem||t.CashPackage||t.CashPackageReward)||!LocalItemRules.ValidTemplate(t)
            ||!LocalItemRules.OrdinaryCore(row))return false;
        long? latest=LocalGiftBoxRules.AcquisitionDeadline(t,DateTimeOffset.FromUnixTimeSeconds(at));
        // A relative-period instance could have been acquired before the current quote.
        // A fixed or calendar deadline must equal this period's original cutoff.
        return latest is {} bound&&(t.RelativeLifetimeSeconds==0?end==bound:end<=bound);
    }
    internal static LocalItemAsset AdvanceTransfer(LocalItemAsset source)
    {
        var state=source.Attributes.TradeState;
        if(state is null&&source.Template.Kind==LocalItemKind.WeiyangCompass&&source.Template.Weiyang?.AccountAfterFirstTrade==true)
            state=new(0,1,true,source.Template.ResourceHash);
        if(state is null)return source;
        ValidateState(source);
        if(state.Completed>=state.Limit)throw new InvalidDataException("Saved item has exhausted its finite trade count");
        return source with {Attributes=source.Attributes with {TradeState=state with {Completed=checked(state.Completed+1)}}};
    }
    public static bool ValidPolicy(LocalItemTemplate template)=>template.TradePolicy is null
        ||template.TradePolicy is {Limit:>=1 and <=15} policy&&policy.ResourceHash==template.ResourceHash
            &&(!policy.AccountAfterTrade||template.AccountAfterFirstTrade);
    public static LocalItemTradeState? NewState(LocalItemTemplate template)
    {
        if(!ValidPolicy(template))throw new InvalidDataException("New trade state requires its exact frozen resource policy");
        return template.TradePolicy is {} policy?new(0,policy.Limit,policy.AccountAfterTrade,policy.ResourceHash):null;
    }
    public static bool InitialOrAbsent(LocalItemAsset row)=>row.Attributes.TradeState is null
        ||ValidPolicy(row.Template)&&row.Attributes.TradeState==NewState(row.Template);
    public static bool IsValidState(LocalItemAsset row)
    {
        if(!ValidPolicy(row.Template))return false;
        if(row.Attributes.TradeState is not {} state)return true;
        var policy=row.Template.TradePolicy;
        if(policy is null&&row.Template.Kind==LocalItemKind.WeiyangCompass&&row.Template.Weiyang?.AccountAfterFirstTrade==true)
            policy=new(1,true,row.Template.ResourceHash);
        return policy is not null&&state.Limit==policy.Limit&&state.AccountAfterTrade==policy.AccountAfterTrade
            &&state.ResourceHash==policy.ResourceHash&&state.Completed>=0&&state.Completed<=state.Limit;
    }
    public static void ValidateState(LocalItemAsset row)
    {
        if(!ValidPolicy(row.Template))throw new InvalidDataException("Saved item trade policy differs from its frozen template");
        if(row.Attributes.TradeState is not {} state)return;
        var policy=row.Template.TradePolicy;
        if(policy is null&&row.Template.Kind==LocalItemKind.WeiyangCompass&&row.Template.Weiyang?.AccountAfterFirstTrade==true)
            policy=new(1,true,row.Template.ResourceHash);
        if(policy is null||state.Limit!=policy.Limit||state.AccountAfterTrade!=policy.AccountAfterTrade||state.ResourceHash!=policy.ResourceHash
            ||state.Completed<0||state.Completed>state.Limit)
            throw new InvalidDataException("Saved item finite trade state is absent or inconsistent");
    }
}
