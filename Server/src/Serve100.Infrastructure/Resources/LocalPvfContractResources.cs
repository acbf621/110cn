using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 脚本识别「契约道具」并登记到 <see cref="LocalContractRegistry"/>。
/// 判定条件来自脚本本身：stackable type 为 etc/contract/单契约booster 且本地化名称含契约名。
/// 这样新增天数/小时档位或活动/任务/战令契约不需要硬编码清单。
/// </summary>
internal static class LocalPvfContractResources
{
    private static readonly Regex ContractType=new(@"^`\[(etc|contract|booster)\]`\s+0$",RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);

    public static void Register(CommerceResourceTexts texts,uint template,GiftResourceScript script)
    {
        if(template==0)return;
        string type=script.Section("stackable type").Replace("\r","").Trim();
        if(!ContractType.IsMatch(type))return;
        string raw=script.Section("name").Replace("\r","").Trim();
        if(raw.Length==0)return;
        string name;
        try{name=texts.LocalizedText(raw);}
        catch(InvalidDataException){return;}
        catch(IOException){return;}
        if(!LocalContractRegistry.Parse(name,out var grant))return;
        // [booster] 类型只登记纯单张契约包装（仅含 [cera] 或无 [stackable]/[equipment] 池），绝不误收随机礼袋/礼盒。
        if(type.Contains("[booster]",StringComparison.OrdinalIgnoreCase))
        {
            string booster=script.Section("booster info");
            if(booster.Contains("[stackable]",StringComparison.OrdinalIgnoreCase)
                ||booster.Contains("[equipment]",StringComparison.OrdinalIgnoreCase)
                ||booster.Contains("[avatar]",StringComparison.OrdinalIgnoreCase))
                return;
        }
        LocalContractRegistry.Register(template,grant);
    }

    /// <summary>
    /// 全量扫描 stackable 索引中的契约道具定义：覆盖 /cash/contract_*、chn_*、活动/任务/战令与 [booster] 契约。
    /// </summary>
    public static int Scan(CommerceResourceTexts texts)
    {
        int registered=LocalContractRegistry.Count;
        IReadOnlyDictionary<long,string> index;
        try{index=texts.Index("stackable");}
        catch(InvalidDataException){return 0;}
        catch(IOException){return 0;}
        foreach(var row in index.OrderBy(r=>r.Key))
        {
            if(row.Key<=0||row.Key>uint.MaxValue)continue;
            try
            {
                string rawText=texts.Text(row.Value);
                if(!rawText.Contains("契约",StringComparison.Ordinal)
                    &&!rawText.Contains("contract",StringComparison.OrdinalIgnoreCase)
                    &&!rawText.Contains("monarch",StringComparison.OrdinalIgnoreCase)
                    &&!rawText.Contains("expert",StringComparison.OrdinalIgnoreCase))
                    continue;
                Register(texts,(uint)row.Key,new GiftResourceScript(rawText));
            }
            catch(InvalidDataException){}
            catch(IOException){}
        }
        return LocalContractRegistry.Count-registered;
    }
}
