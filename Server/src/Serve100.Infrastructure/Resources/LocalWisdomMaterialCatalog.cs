using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

// Verified references, not a claim that every event stone in the original
// server is covered. No substitution table was found in the targeted entry,
// hell-party, server-parameter or limited-item resources of this PVF.
public static class LocalWisdomMaterialCatalog
{
    public static readonly ImmutableArray<uint> Sources=[LocalWisdomRules.Ticket,490018956,490705624];

    public static ImmutableArray<LocalWisdomMaterial> Prepare(PvfResourceProvider resources)
    {
        var index=resources.ReadIndex("stackable",1048576);
        var result=Sources.Select(id=>
        {
            if(!index.Entries.TryGetValue(id,out string? path))
                throw new InvalidDataException("Wisdom material has no stackable index source");
            return Parse(id,resources.ReadText(path,1048576),resources.Probe(path).Sha256);
        }).ToImmutableArray();
        Validate(result);
        return result;
    }

    internal static LocalWisdomMaterial Parse(uint id,string definition,string hash)
    {
        if(!Sources.Contains(id)||!ValidHash(hash))
            throw new InvalidDataException("Wisdom material is outside its verified resource references");
        var script=new GiftResourceScript(definition);
        bool limited=id!=LocalWisdomRules.Ticket;
        string explain=script.Section("explain");
        if(script.Section("stackable type")!="`[material]` 0"||script.Section("attach type")!="`[trade]`"
            ||script.Section("minimum level")!="1"||!explain.Contains("智慧的引导",StringComparison.Ordinal)
            ||script.Fields.Any(field=>field.Name=="stack in account common item inventory")
            ||limited&&(!explain.Contains("混用",StringComparison.Ordinal)||!explain.Contains("临近删除时间",StringComparison.Ordinal)))
            throw new InvalidDataException("Wisdom material lacks its ordinary stone classification and admission use");
        var template=LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
        if(template.Kind!=LocalItemKind.Stackable||template.AccountCommonInventory||template.FateCollection
            ||(!LocalFixedExpirationPolicy.DisableFixedExpirations?template.ResourceExpiration.HasValue!=limited:!limited&&template.ResourceExpiration.HasValue)
            ||template.RelativeLifetimeSeconds!=0
            ||template.DailyDeletion||template.WeeklyDeletionDay is not null||template.FatigueTimeMonthlyDeletion)
            throw new InvalidDataException("Wisdom material expiration or inventory source differs from its verified reference");
        return new(id,hash);
    }

    internal static void Validate(ImmutableArray<LocalWisdomMaterial> materials)
    {
        if(materials.IsDefault||materials.Length!=Sources.Length||!materials.Select(row=>row.Item).SequenceEqual(Sources)
            ||materials.Any(row=>!ValidHash(row.ResourceHash)))
            throw new InvalidDataException("Wisdom materials require all three distinct frozen resource sources");
    }
    private static bool ValidHash(string hash)=>hash is {Length:64}&&hash.All(Uri.IsHexDigit);
}
