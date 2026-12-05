using System.Globalization;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalUniqueAvatarActionCatalog(PvfResourceProvider provider):ILocalUniqueAvatarActionCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private readonly Dictionary<uint,LocalUniqueAvatarActionPart?> _parts=[];
    public LocalUniqueAvatarActionPart? Part(uint id){lock(_gate)return _parts.GetValueOrDefault(id);}
    public void Prepare(IEnumerable<uint> ids)
    {
        var requested=ids.Distinct().ToArray();if(requested.Length>8)throw new InvalidDataException("Unique avatar action has too many parts");
        lock(_gate)foreach(uint id in requested)
        {
            if(_parts.ContainsKey(id))continue;
            if(_parts.Count>=8192)throw new InvalidDataException("Unique avatar action resource cache is full");
            string path=_resources.Resolve("equipment",id),text=_resources.Text(path);var script=new GiftResourceScript(text);
            if(script.Section("unique avatar type").Length==0){_parts.Add(id,null);continue;}
            int Integer(string name)=>int.TryParse(script.Section(name).Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out var n)
                ?n:throw new InvalidDataException("Invalid unique avatar effect field: "+name);
            int kind=Integer("unique avatar type"),set=Integer("effect part set index");
            string type=script.Section("equipment type").Trim();string[] slots=["hat","hair","face","coat","pants","shoes","breast","waist"];
            int slot=Array.FindIndex(slots,s=>type==$"`[{s} avatar]` 0");
            // This contract covers the two native seasons, including their per-job forms.
            if(kind is <0 or >31||set is <1000 or >1014||slot<0||Integer("grade")!=4)
                throw new InvalidDataException("Unsupported unique avatar effect resource");
            _parts.Add(id,new(id,_resources.Hash(path),(byte)kind,set,(byte)slot));
        }
    }
}
