using System.Collections.Immutable;

namespace Serve100.Game;

public sealed partial class LocalWeiyangOddPlanner
{
    // Generation changed without changing compound, compass, drop-selection or old receipt policies.
    public const string GenerationPolicy="LocalWeiyangOddGeneration/v2";
    internal static bool SupportsGenerationPolicy(string policy)=>policy is LocalWeiyangSampling.Policy or GenerationPolicy;
    /// <summary>Current executable option positions, shared by random generation and explicit operator creation.</summary>
    public ImmutableArray<string> GetGenerationSlots(uint id)
    {
        var context=new Context();var template=Template(id,context);
        return GenerationSlots(template,template.AttachType=="[trade]"?"trade":"seal",context);
    }
    private LocalWeiyangOddPlan GenerateCore(uint id,int floor,Func<int,int> random,bool legacy=false)
    {
        var context=new Context();var template=Template(id,context);Options(context);var pool=Floor(floor,context);
        string trade=template.AttachType=="[trade]"?"trade":"seal";
        var slots=legacy?template.MountingSlots:GenerationSlots(template,trade,context);
        var options=slots.Select(slot=>GenerateOption(template,slot,pool,context,random,true)).ToArray();
        var state=State(options);Input(new(id,state,trade),context);
        return new(id,state,trade,[],legacy?LocalWeiyangSampling.Policy:GenerationPolicy,[],LocalWeiyangOddOperation.Generate,floor,false,[],context.Sources);
    }
    private ImmutableArray<string> GenerationSlots(LocalWeiyangOddTemplate template,string trade,Context context)
    {
        var compound=catalog.GetCompoundResources();context.Add(compound.Source);
        var outputs=(template.SubType==0?compound.RealOutputs:compound.VirtualOutputs)
            .Where(output=>output.TemplateId==template.TemplateId&&output.TradeType==trade).ToArray();
        if(outputs.Length>1)throw Bad("Odd generation output metadata is ambiguous");
        if(template.SubType==0)
        {
            int count=template.Rarity switch{2=>1,3=>2,6=>3,4=>4,_=>throw Bad("Odd real generation rarity is unsupported")};
            if(outputs.Length==1&&(outputs[0].OptionCount!=count||!outputs[0].MountingSlots.IsEmpty))
                throw Bad("Odd real generation output disagrees with its rarity");
            // Real mounting labels declare applicability; all real equ files carry one label.
            return Enumerable.Repeat("[real]",count).ToImmutableArray();
        }
        if(outputs.Length==1)
        {
            var output=outputs[0];
            if(output.OptionCount is <1 or >2||output.MountingSlots.IsDefault||output.MountingSlots.Length!=output.OptionCount
                ||template.Rarity!=(output.OptionCount==1?2:3)
                ||!output.MountingSlots.Distinct().Order(StringComparer.Ordinal)
                    .SequenceEqual(template.MountingSlots.Distinct().Order(StringComparer.Ordinal)))
                throw Bad("Odd virtual generation output has inconsistent colors or multiplicity");
            return output.MountingSlots;
        }
        // These registered trade variants have no compound output row and one verified color each.
        string? fallback=template.TemplateId switch
        {400410188=>"[virtual_red]",400410189=>"[virtual_green]",400410190=>"[virtual_blue]",_=>null};
        if(fallback is null||template.Rarity!=2||template.AttachType!="[trade]"
            ||template.MountingSlots.Length!=1||template.MountingSlots[0]!=fallback)
            throw Bad("Odd virtual generation lacks verified output metadata");
        return template.MountingSlots;
    }
    private LocalWeiyangOddOption GenerateOption(LocalWeiyangOddTemplate template,string slot,LocalWeiyangOddFloorPool pool,Context context,Func<int,int> random,bool special)
    {
        if(!LocalWeiyangOddNativeTypes.TryGetMounting(slot,out byte mounting)||(template.SubType==0?mounting!=0:mounting==0))throw Bad("Odd output color is invalid");
        if(!pool.Pools.TryGetValue(slot,out var bands))throw Bad("Odd color pool is missing");
        if(special&&mounting==1)
        {
            var header=pool.SpecialRed.NativeHeader;
            if(header.Length!=2||header[1]<=0||header[0]<0||header[0]>header[1])throw Bad("Odd special red header is invalid");
            if(header[0]>0&&random(header[1])<header[0])bands=pool.SpecialRed.Bands;
        }
        var band=ChooseBand(bands,random);var option=OptionFromKey(band.Key,mounting,NonZero(band.Minimum,band.Maximum,random),context);
        return option;
    }
    private static LocalWeiyangOddOptionBand ChooseBand(ImmutableArray<LocalWeiyangOddOptionBand> bands,Func<int,int> random)
    {
        if(bands.IsDefaultOrEmpty)throw Bad("Odd generation pool is empty");
        return bands[LocalWeiyangSampling.Weighted(bands.Select(b=>(ulong)b.Weight).ToArray(),random)];
    }
    private LocalWeiyangOddOption OptionFromKey(string key,byte mounting,int value,Context context)
    {
        if(!LocalWeiyangOddNativeTypes.TryGetTypeId(key,out byte type))throw Bad("Odd pool option key has no native id");
        var definition=Definition(type,mounting,context);
        if(value==0||value<definition.NativeColumns[0]||value>definition.NativeColumns[1]
            ||(mounting==0?value is <-128 or >127:value is <1 or >255))throw Bad("Odd generated value exceeds its native definition");
        return new(type,value,mounting);
    }
    private static int NonZero(int minimum,int maximum,Func<int,int> random)
    {
        long count=(long)maximum-minimum+1-(minimum<=0&&maximum>=0?1:0);
        if(count<=0||count>int.MaxValue)throw Bad("Odd nonzero range is invalid");
        long value=(long)minimum+random((int)count);if(minimum<=0&&value>=0)value++;
        return checked((int)value);
    }
}
