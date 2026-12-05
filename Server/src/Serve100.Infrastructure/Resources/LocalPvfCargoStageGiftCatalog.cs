using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalPvfCargoStageGiftCatalog(PvfResourceProvider provider):ILocalCargoStageGiftCatalog
{
    internal const string Client110SourceHash="9AB80CAB2AA3E77992D93864E79447C04E790BB11A33AD079532E7ABE694ADF6";
    private readonly CommerceResourceTexts _resources=new(provider);
    public LocalItemTemplate? Source {get;private set;}
    public void Prepare()
    {
        string path=_resources.Resolve("stackable",LocalCargoStageGiftRules.SourceId);
        Source=Parse(_resources.Text(path),_resources.Hash(path),_resources.BudgetPolicy.IsClient110);
    }
    public static LocalItemTemplate Parse(string text,string hash,bool isClient110=false)
    {
        var script=new GiftResourceScript(text);
        bool removedExpiry=!script.Fields.Any(x=>x.Name=="expiration date");
        string requiredHash=isClient110?Client110SourceHash:removedExpiry
            ?"E05F7C394EFD3AC926795B79F166491881E3FE8A97E94DA9A10FC0720C4371C7"
            :"0DAA9FDDEE456F543BE4D58D085926E1DADDFA61B7AC62CD2D7064193442BD68";
        if(!hash.Equals(requiredHash,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Cargo stage gift source revision is unverified");
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "icon","stackable type","move wav","expiration date","stack limit","booster info","etc","/etc","/booster info","hide booster info",
            "action usable place","/action usable place"];
        if(script.Fields.Any(x=>!fields.Contains(x.Name,StringComparer.Ordinal))
            ||script.Section("stackable type")!="`[booster]` 0"||script.Section("etc")!="1 490709687 30000 1"
            ||script.Section("hide booster info")!="1"||script.Section("action usable place")!="`[seria room]` `[village]` `[dont use assult]`")
            throw new InvalidDataException("Cargo stage gift complete definition differs");
        var template=LocalPvfGiftItemTemplates.Parse(LocalCargoStageGiftRules.SourceId,false,text,hash);
        bool requireExpiry=!removedExpiry&&!LocalFixedExpirationPolicy.DisableFixedExpirations;
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120||(requireExpiry&&template.ResourceExpiration is null))
            throw new InvalidDataException("Cargo stage gift source metadata is incomplete");
        return template;
    }
}
