using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>Frozen PVF definitions for the three native talisman reconfiguration sources.</summary>
public sealed class LocalRuneReconfigurationCatalog(PvfResourceProvider provider):ILocalRuneReconfigurationCatalog
{
    public static readonly uint[] SourceIds=[10317421,490020876,490709409];
    private readonly CommerceResourceTexts _resources=new(provider);
    private ImmutableDictionary<uint,LocalItemTemplate> _sources=ImmutableDictionary<uint,LocalItemTemplate>.Empty;
    public LocalItemTemplate? GetSource(uint template)=>_sources.GetValueOrDefault(template);
    public IEnumerable<LocalItemTemplate> SourceTemplates=>_sources.Values;
    public int Prepare()
    {
        var next=ImmutableDictionary.CreateBuilder<uint,LocalItemTemplate>();
        foreach(uint id in SourceIds)
        {
            string path=_resources.Resolve("stackable",id);
            next[id]=ParseSource(id,_resources.Text(path),_resources.Hash(path));
        }
        _sources=next.ToImmutable();return _sources.Count;
    }
    public static LocalItemTemplate ParseSource(uint id,string definition,string hash)
    {
        var script=new GiftResourceScript(definition);
        if(script.Section("stackable type")!="`[town and dungeon]` 0"
            ||script.Section("action type")!="`[change rune type]` 0 0"
            ||script.Fields.Count(field=>field.Name=="stackable type")!=1
            ||script.Fields.Count(field=>field.Name=="action type")!=1)
            throw new InvalidDataException("Talisman reconfiguration source has a different native action");
        return LocalPvfGiftItemTemplates.Parse(id,false,definition,hash);
    }
}
