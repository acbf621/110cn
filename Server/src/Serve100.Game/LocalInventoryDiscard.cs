using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalInventoryDiscardLine(uint Action,ushort Slot,uint Template,uint Count);
public sealed record LocalInventoryDiscardCommand(ushort Seq,uint List,uint Context,byte State,
    ImmutableArray<LocalInventoryDiscardLine> Rows) : LocalCommerceCommand(Seq);
public sealed record LocalInventoryDiscardDefinition(uint Template,string ResourceHash)
{
    public bool LegacyMainBagCompass {get;init;}
}
public interface ILocalInventoryDiscardCatalog
{LocalInventoryDiscardDefinition? GetDiscard(uint template);}

public static class LocalInventoryDiscardRules
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalInventoryDiscardCommand request,ILocalItemTemplates templates)
    {
        if(request.List!=0 || request.State>1 || request.Rows.IsDefaultOrEmpty || request.Rows.Length>64
            || request.Rows.Any(r=>r is null || r.Action!=1 || r.Count==0 || r.Count>int.MaxValue)
            || request.Rows.Select(r=>r.Slot).Distinct().Count()!=request.Rows.Length)
            throw new InvalidDataException("Unsupported ordinary inventory discard request");
        if(templates is not ILocalInventoryDiscardCatalog catalog)throw new InvalidDataException("Inventory discard resource policy is unavailable");
        var debits=ImmutableArray.CreateBuilder<LocalAssetDebit>();
        foreach(var line in request.Rows)
        {
            var row=LocalItemRules.All(before).SingleOrDefault(r=>r.Location==0 && r.Slot==line.Slot)
                ??throw new InvalidDataException("Inventory discard source is absent");
            if(row.Template.TemplateId!=line.Template)
                throw new InvalidDataException("Inventory discard source template changed");
            if(line.Count>row.Count || row.Template.Kind!=LocalItemKind.Stackable && line.Count!=1)
                throw new InvalidDataException("Inventory discard quantity exceeds source");
            if(!LocalItemQuickSlots.OpenInventory(row,before))
                throw new InvalidDataException("Inventory discard slot is not open");
            if(row.Template.FateCollection || row.Template.AccountCommonInventory)
                throw new InvalidDataException("Inventory discard item type is unsupported");
            if(catalog.GetDiscard(line.Template) is not {} definition || definition.Template!=line.Template)
                throw new InvalidDataException("Inventory discard permission is unavailable");
            if(templates.Get(line.Template) is {} current)
            {
                if(!LocalFatigueItemRules.SameSource(row.Template,current,
                    (templates as ILocalFatigueItemCatalog)?.GetFatigueItem(line.Template))
                    || definition.ResourceHash!=current.ResourceHash)
                    throw new InvalidDataException("Inventory discard resource does not match the item");
            }
            else if(!definition.LegacyMainBagCompass || row.Template.Kind!=LocalItemKind.Stackable
                || row.Template.FirstBagSlot!=65 || row.Template.LastBagSlot!=120
                || row.Template.ResourceHash!=definition.ResourceHash || !row.Detail.IsEmpty)
                throw new InvalidDataException("Inventory discard resource does not match the item");
            debits.Add(new(row.InstanceId,line.Count,row));
        }
        // Existing primitive rechecks exact UID, frozen fields, quantity and lock.
        return LocalAssetMutations.PlanChange(account,before,debits.ToImmutable(),[],new());
    }
}
