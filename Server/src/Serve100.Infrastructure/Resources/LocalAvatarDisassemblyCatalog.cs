using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;
public sealed class LocalAvatarDisassemblyCatalog(PvfResourceProvider provider,LocalPlayerMailPolicy carrying):ILocalAvatarDisassemblyCatalog
{
    private readonly CommerceResourceTexts resources=new(provider);
    private readonly object gate=new();
    private readonly Dictionary<uint,LocalAvatarDisassemblyDefinition> targets=[];
    private ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>? cases;
    private ImmutableArray<LocalAvatarDisassemblyTier> preparedTiers;
    private ImmutableDictionary<uint,LocalAvatarDisassemblyNode>? preparedNodes;
    public LocalAvatarDisassemblyDefinition? Get(uint id){lock(gate)return targets.GetValueOrDefault(id);}
    public void Prepare(byte job,uint id,IEnumerable<uint> emblemIds)
    {
        lock(gate)
        {
            if(job>16||targets.Count>=32768&&!targets.ContainsKey(id))throw new InvalidDataException("Disassembly catalog exceeds bounds");
            string config=resources.Text("etc/avatardisjointinfo_chn.etc");var rules=new GiftResourceScript(config);
            static Dictionary<uint,int> Points(string text)
            {
                var a=GiftResourceScript.Integers(text);if(a.Length==0||a.Length%2!=0)throw new InvalidDataException("Invalid disassembly points");
                var d=new Dictionary<uint,int>();for(int i=0;i<a.Length;i+=2)if(a[i+1]>100000||!d.TryAdd(a[i],(int)a[i+1]))throw new InvalidDataException("Ambiguous disassembly points");return d;
            }
            var grades=Points(rules.Section("avatar grade point"));var emblemGrades=Points(rules.Section("emblem grade point"));
            string path=resources.Resolve("equipment",id),text=resources.Text(path);var script=new GiftResourceScript(text);
            var grade=GiftResourceScript.Integers(script.Section("grade"));
            if(grade.Length!=1||!grades.TryGetValue(grade[0],out int points)||CommerceResourceTexts.Number(text,"disjoint",1)==0
                ||CommerceResourceTexts.Number(text,"cannot disjoint")!=0||CommerceResourceTexts.Block(text,"impossible contents").Contains("disjoint",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("PVF avatar cannot be disassembled");
            cases??=LocalCashAvatarCatalog.ParseAbilityCases(resources.Text("skill/abilitydatas.dat"));
            var product=LocalPvfGiftSpecialResources.Parse(id,text,resources.Hash(path),4,cases:cases,isClient110:resources.BudgetPolicy.IsClient110);
            if(product.Template.Kind!=LocalSpecialItemKind.Avatar)throw new InvalidDataException("Disassembly target is not an avatar");
            var emblemPoints=targets.GetValueOrDefault(id)?.Emblems.ToBuilder()??ImmutableDictionary.CreateBuilder<uint,int>();
            foreach(uint emblem in emblemIds.Distinct())
            {
                if(emblemPoints.ContainsKey(emblem))continue;
                string et=resources.Text(resources.Resolve("stackable",emblem));var es=new GiftResourceScript(et);
                var eg=GiftResourceScript.Integers(es.Section("grade"));
                if(es.Section("stackable type")!="`[avatar emblem]` 0"||eg.Length!=1)throw new InvalidDataException("Unknown embedded emblem point grade");
                int point;
                if(!emblemGrades.TryGetValue(eg[0],out point))
                {
                    if(eg[0]==0)point=0; // 110CN 黯淡徽章(grade=0)未列于 avatardisjointinfo_chn.etc，按 0 分计入而非拒绝分解
                    else throw new InvalidDataException("Unknown embedded emblem point grade");
                }
                emblemPoints.Add(emblem,point);
            }
            if(targets.TryGetValue(id,out var existing)){targets[id]=existing with {Emblems=emblemPoints.ToImmutable()};return;}
            if(preparedNodes is not null)
            {targets.Add(id,new(product.Template,points,emblemPoints.ToImmutable(),preparedTiers,preparedNodes));return;}
            var tiers=ImmutableArray.CreateBuilder<LocalAvatarDisassemblyTier>();var nodes=ImmutableDictionary.CreateBuilder<uint,LocalAvatarDisassemblyNode>();var visiting=new HashSet<uint>();
            void Load(uint item,int depth)
            {
                if(visiting.Contains(item)||depth>8||nodes.Count>=32768)throw new InvalidDataException("Cyclic or oversized disassembly booster graph");
                if(nodes.ContainsKey(item))return;visiting.Add(item);
                string ip=resources.Resolve("stackable",item),it=resources.Text(ip);var source=new GiftResourceScript(it);
                if(LocalPvfRandomGiftPools.IsRandomType(source.Section("stackable type")))
                {
                    var fields=source.Fields;int first=fields.ToList().FindIndex(f=>f.Name=="booster info"),last=fields.ToList().FindIndex(f=>f.Name=="/booster info");
                    if(first<0||last<=first)throw new InvalidDataException("Disassembly booster is incomplete");
                    var pools=LocalPvfRandomGiftPools.Parse(fields.Skip(first+1).Take(last-first-1).ToArray(),(reward,count,_)=>
                    {Load(reward,depth+1);return new(reward,count,nodes[reward].Leaf);},isClient110:resources.BudgetPolicy.IsClient110);
                    nodes.Add(item,new(null,pools));
                }
                else
                {
                    if(source.Section("stackable type")!="`[avatar emblem]` 0")throw new InvalidDataException("Disassembly reward must be an emblem");
                    var leaf=LocalPvfGiftItemTemplates.Parse(item,false,it,resources.Hash(ip));carrying.Prepare([item]);_=carrying.ItemWeight(item);nodes.Add(item,new(leaf,[]));
                }
                visiting.Remove(item);
            }
            foreach(Match m in Regex.Matches(rules.Section("result info file list"),"`([^`]+)`"))
            {
                var tier=new GiftResourceScript(resources.Text("etc/"+m.Groups[1].Value.ToLowerInvariant()));var range=GiftResourceScript.Integers(tier.Section("min max value"));
                var boosters=GiftResourceScript.Integers(tier.Section("result booster"));
                if(range.Length!=2||range[0]>range[1]||range[1]>100000||boosters.Length==0||!double.TryParse(tier.Section("weight value"),NumberStyles.Float,CultureInfo.InvariantCulture,out double weight)||!double.IsFinite(weight)||weight<=0)
                    throw new InvalidDataException("Invalid avatar disassembly tier");
                foreach(uint booster in boosters)Load(booster,0);
                tiers.Add(new((int)range[0],(int)range[1],boosters.ToImmutableArray()));
            }
            var ordered=tiers.OrderBy(x=>x.Minimum).ToArray();if(ordered.Length==0||ordered.Zip(ordered.Skip(1)).Any(x=>x.First.Maximum+1!=x.Second.Minimum))throw new InvalidDataException("Disassembly score tiers overlap or have gaps");
            preparedTiers=tiers.ToImmutable();preparedNodes=nodes.ToImmutable();
            targets.Add(id,new(product.Template,points,emblemPoints.ToImmutable(),preparedTiers,preparedNodes));
        }
    }
}
