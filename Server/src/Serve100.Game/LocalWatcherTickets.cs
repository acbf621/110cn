using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalWatcherPass(uint Item,string ResourceHash,bool Reusable);
public sealed record LocalWatcherTickets(uint Count,LocalWatcherPass Stone,ImmutableArray<LocalWatcherPass> Passes,string Hash);
public sealed record LocalWatcherTicketSelection(ImmutableArray<LocalAssetDebit> Debits,LocalItemAsset? ReusablePass);
public static class LocalWatcherTicketRules
{
    public static bool TrySelect(LocalAssetsSnapshot assets,LocalWatcherTickets tickets,DateTimeOffset when,out LocalWatcherTicketSelection selection)
    {
        if(tickets is null||tickets.Count!=27||!Hash(tickets.Hash)||tickets.Stone is null
            ||tickets.Stone.Item!=10312874||tickets.Stone.Reusable||!Hash(tickets.Stone.ResourceHash)
            ||tickets.Passes.IsDefault||tickets.Passes.Length>128
            ||tickets.Passes.Any(pass=>pass is null||pass.Item is 0 or uint.MaxValue||pass.Item==tickets.Stone.Item||!Hash(pass.ResourceHash))
            ||tickets.Passes.Select(pass=>pass.Item).Distinct().Count()!=tickets.Passes.Length)
            throw new InvalidDataException("Watcher tickets lack their complete prepared source policy");
        selection=new([],null);long now=when.ToUnixTimeSeconds();var rows=LocalItemRules.All(assets);
        foreach(var pass in tickets.Passes.Where(pass=>pass.Reusable))
            if(Source(pass) is {} source){selection=new([],source);return true;}
        foreach(var pass in tickets.Passes.Where(pass=>!pass.Reusable))
            if(Source(pass) is {} source){selection=new([new(source.InstanceId,1,source)],null);return true;}
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();uint remaining=tickets.Count;
        foreach(var source in rows.Where(row=>Usable(row,tickets.Stone))
            .OrderBy(row=>row.Attributes.ExpiresAt??long.MaxValue).ThenBy(row=>row.Slot).ThenBy(row=>row.InstanceId))
        {
            uint count=Math.Min(remaining,source.Count);debits.Add(new(source.InstanceId,count,source));remaining-=count;
            if(remaining==0){selection=new(debits.ToImmutable(),null);return true;}
        }
        return false;

        LocalItemAsset? Source(LocalWatcherPass pass)=>rows.Where(row=>Usable(row,pass)).OrderBy(row=>row.Slot).ThenBy(row=>row.InstanceId).FirstOrDefault();
        bool Usable(LocalItemAsset row,LocalWatcherPass source)=>row.InstanceId!=Guid.Empty&&row.Template.Kind==LocalItemKind.Stackable
            &&row.Template.TemplateId==source.Item&&row.Template.ResourceHash==source.ResourceHash
            &&row.Count>0&&row.Count<=LocalItemRules.StackCapacity(row.Template)&&LocalItemRules.ValidTemplate(row.Template)
            &&!row.Template.FateCollection&&!row.Template.AccountCommonInventory&&!row.Template.PetConsumable
            &&LocalItemQuickSlots.OpenInventory(row,assets)&&!row.Attributes.Locked&&LocalItemRules.OrdinaryNew(row)
            &&(row.Attributes.ExpiresAt is null||row.Attributes.ExpiresAt>now)
            &&(row.Template.ResourceExpiration is null||row.Template.ResourceExpiration>now);
    }
    private static bool Hash(string? value)=>value is {Length:64}&&value.All(Uri.IsHexDigit);
}
