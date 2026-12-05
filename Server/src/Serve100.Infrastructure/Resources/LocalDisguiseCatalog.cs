using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public sealed class LocalDisguiseCatalog:ILocalDisguiseCatalog
{
    private readonly CommerceResourceTexts _resources;
    public LocalDisguiseDefinition? Definition {get;private set;}
    public LocalDisguiseCatalog(PvfResourceProvider provider)=>_resources=new(provider);
    public void Prepare()
    {
        if(_resources.OptionalIndex("stackable").GetValueOrDefault(LocalDisguiseRules.Book) is not {} path)return;
        Definition=Parse(_resources.Text(path),_resources.Hash(path));
    }
    public static LocalDisguiseDefinition Parse(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        string[] fields=["name","explain","flavor text","grade","rarity","usable job","/usable job","attach type","minimum level",
            "icon","field image","stackable type","move wav","string data","/string data","int data","/int data",
            "disguise appendage","/disguise appendage","action usable place","/action usable place","reusable disguise"];
        foreach(var field in script.Fields)
            if(!fields.Contains(field.Name,StringComparer.Ordinal))throw new InvalidDataException("Unverified random disguise field: "+field.Name);
        foreach(string name in script.Fields.Select(x=>x.Name).Distinct())_=script.Section(name);
        foreach(string name in new[]{"usable job","string data","int data","disguise appendage","action usable place"})
            if(script.Fields.Count(x=>x.Name==name)!=1||script.Fields.Count(x=>x.Name=="/"+name)!=1||script.Section("/"+name)!="")
                throw new InvalidDataException("Random disguise resource block is incomplete");
        if(script.Section("disguise appendage").Trim()!="`village moving speed` `%` 10"
            ||script.Section("action usable place").Trim()!="`[village]` `[seria room]` `[dont use assult]`"
            ||script.Fields.Count(x=>x.Name=="reusable disguise")!=1||script.Section("reusable disguise").Trim()!="")
            throw new InvalidDataException("Random disguise requires the verified native town appendage and reuse flag");
        var strings=Regex.Matches(script.Section("string data"),"`([^`]*)`").Select(x=>x.Groups[1].Value).ToArray();
        string[] tokens=script.Section("int data").Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if(tokens.Length<2||tokens.Length%2!=0||tokens.Length>512||strings.Length<tokens.Length/2
            ||strings.Any(x=>x!="monster"))throw new InvalidDataException("Random disguise target vectors are incomplete or unknown");
        var forms=ImmutableArray.CreateBuilder<LocalDisguiseForm>();
        for(int i=0;i<tokens.Length;i+=2)
        {
            if(!uint.TryParse(tokens[i],NumberStyles.None,CultureInfo.InvariantCulture,out uint id)||id is 0 or >int.MaxValue
                ||!int.TryParse(tokens[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out int seconds)||seconds is <1 or >2147483)
                throw new InvalidDataException("Random disguise target or native millisecond duration exceeds bounds");
            // Native 04091AB1..04091AEC maps "monster" to 2 (1 is "npc").
            forms.Add(new(2,id,seconds));
        }
        return new(LocalPvfCashDisguiseTemplates.Parse(LocalDisguiseRules.Book,text,hash),forms.ToImmutable());
    }
}
