using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalAuraEmblemMoveCatalog(PvfResourceProvider provider):ILocalAuraEmblemMoveCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly LocalEmblemSocketCatalog _emblems=new(provider);
    private readonly object _gate=new();
    private LocalAuraEmblemMoveDefinition? _source;
    private readonly Dictionary<uint,LocalSpecialTemplate> _auras=[];
    private readonly Dictionary<uint,int> _colors=[];
    public LocalAuraEmblemMoveDefinition? Source {get{lock(_gate)return _source;}}
    public LocalSpecialTemplate? Aura(uint id){lock(_gate)return _auras.GetValueOrDefault(id);}
    public int EmblemColor(uint id){lock(_gate)return _colors.GetValueOrDefault(id);}
    public void PrepareSource()
    {
        lock(_gate)
        {
            if(_source is not null)return;
            string path=_resources.Resolve("stackable",LocalAuraEmblemMoveRules.SourceTemplate);
            _source=ParseSource(_resources.Text(path),_resources.Hash(path));
        }
    }
    public void Prepare(uint source,uint destination,ImmutableArray<uint> emblems)
    {
        PrepareSource();
        lock(_gate)
        {
            foreach(uint id in new[]{source,destination})
            {
                if(_auras.ContainsKey(id))continue;
                if(_auras.Count>=32768)throw new InvalidDataException("Aura transfer resource catalog exceeds its bound");
                string path=_resources.Resolve("equipment",id);
                var template=LocalPvfSpecialTemplates.ParseGift(id,_resources.Text(path),_resources.Hash(path),out _);
                if(template.Kind!=LocalSpecialItemKind.Avatar||template.WornSlot!=9)throw new InvalidDataException("Aura transfer requires native aura resources");
                _auras.Add(id,template);
            }
            if(emblems.Length>10)throw new InvalidDataException("Aura transfer emblem resource set exceeds its bound");
            foreach(uint id in emblems)
            {
                if(_colors.ContainsKey(id))continue;
                if(_colors.Count>=32768)throw new InvalidDataException("Aura transfer emblem catalog exceeds its bound");
                int color=_emblems.EmblemColor(id);if(color==0)throw new InvalidDataException("Aura transfer embedded emblem resource is unavailable");
                _colors.Add(id,color);
            }
        }
    }
    public static LocalAuraEmblemMoveDefinition ParseSource(string text,string hash)
    {
        var script=new GiftResourceScript(text);
        if(script.Section("action type")!="`[emblem move]`"||script.Section("stackable type")!="`[etc]` 1")
            throw new InvalidDataException("Aura transfer source action differs");
        var template=LocalPvfGiftItemTemplates.Parse(LocalAuraEmblemMoveRules.SourceTemplate,false,text,hash);
        var places=Regex.Matches(script.Section("action usable place"),@"`\[([^\]]+)\]`").Select(match=>match.Groups[1].Value).ToImmutableArray();
        if(template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65||template.LastBagSlot!=120||places.IsDefaultOrEmpty
            ||places.Any(x=>x is not ("village" or "seria room" or "dont use assult")))throw new InvalidDataException("Aura transfer source acquisition or places differ");
        return new(template,places);
    }
}
