using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed class LocalAvatarDrillCatalog(PvfResourceProvider provider):ILocalAvatarDrillCatalog
{
    private readonly CommerceResourceTexts _resources=new(provider);
    private readonly object _gate=new();
    private LocalAvatarDrillDefinition? _source;
    private readonly Dictionary<uint,LocalAvatarDrillTarget> _targets=[];
    private System.Collections.Immutable.ImmutableDictionary<uint,System.Collections.Immutable.ImmutableDictionary<byte,ushort>>? _cases;
    public LocalAvatarDrillDefinition? GetDrill(uint id){lock(_gate)return id==7421?_source:null;}
    public LocalAvatarDrillTarget? GetTarget(uint id){lock(_gate)return _targets.GetValueOrDefault(id);}
    public void Prepare(byte job,IEnumerable<uint> targets)
    {
        lock(_gate)
        {
            if(job>16)throw new InvalidDataException("Drill job exceeds native bounds");
            foreach(uint id in targets.Distinct())
            {
                if(_targets.ContainsKey(id))continue;
                if(_targets.Count>=32768)throw new InvalidDataException("Drill target catalog exceeds its bound");
                _cases??=LocalCashAvatarCatalog.ParseAbilityCases(_resources.Text("skill/abilitydatas.dat"));
                string targetPath=_resources.Resolve("equipment",id),targetText=_resources.Text(targetPath);
                var product=LocalPvfGiftSpecialResources.Parse(id,targetText,_resources.Hash(targetPath),4,cases:_cases);
                byte grade=byte.Parse(new GiftResourceScript(targetText).Section("grade"),System.Globalization.CultureInfo.InvariantCulture);
                _targets.Add(id,new(product.Template,grade));
            }
            if(_source is not null)return;
            string path=_resources.Resolve("stackable",7421),text=_resources.Text(path);
            var script=new GiftResourceScript(text);
            if(script.Section("action type")!="`[add avatar socket]` 2"||script.Section("stackable type")!="`[waste]` 0"
                ||script.Section("stack limit")!="10"||script.Section("minimum level")!="1"||script.Section("usable job")!="`[all]`")
                throw new InvalidDataException("Avatar drill7421 resource differs from the supported socket action");
            var source=LocalPvfGiftItemTemplates.Parse(7421,false,text,_resources.Hash(path));
            if(source.Kind!=LocalItemKind.Stackable||source.FirstBagSlot!=65||source.LastBagSlot!=120||source.ResourceExpiration is not null
                ||source.RelativeLifetimeSeconds!=0||source.DailyDeletion||source.WeeklyDeletionDay is not null)
                throw new InvalidDataException("Avatar drill source policy is unsupported");
            _source=new(source,2);
        }
    }
}
