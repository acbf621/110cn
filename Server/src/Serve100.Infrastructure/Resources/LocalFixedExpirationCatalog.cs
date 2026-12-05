using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// 从 PVF 的 equipment 与 stackable 索引全量提取含固定日期/月删/称号过期标签的模板 ID，
/// 以单条快照持久化写入 PvfPreparationCache，并在每次启动时毫秒级恢复至 LocalFixedExpirationPolicy，
/// 彻底避免热启动命中模板缓存后内存标记丢失或零散解析器漏标导致的“开出来即过期”。
/// </summary>
public static class LocalFixedExpirationCatalog
{
    private static readonly HashSet<string> FixedExpirationSectionTags = new(StringComparer.Ordinal)
    {
        "[expiration date]",
        "[fatiguetime monthly delete]",
        "[monthly delete]",
        "[title expiry date]"
    };

    private sealed record CachedFixedExpirationTemplates(uint[] TemplateIds);

    public static int Prepare(PvfResourceProvider resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        var cached = resources.Cached("fixed-expiration-templates-v1", "equipment+stackable", () =>
        {
            uint[] equipment = resources.ScanScriptSectionTagTemplateIds("equipment", FixedExpirationSectionTags);
            uint[] stackable = resources.ScanScriptSectionTagTemplateIds("stackable", FixedExpirationSectionTags);
            var combined = new HashSet<uint>(equipment.Length + stackable.Length);
            foreach (uint id in equipment) combined.Add(id);
            foreach (uint id in stackable) combined.Add(id);
            var sorted = combined.ToArray();
            Array.Sort(sorted);
            return new CachedFixedExpirationTemplates(sorted);
        });
        LocalFixedExpirationPolicy.MarkFixedExpirationTemplates(cached.TemplateIds);
        return cached.TemplateIds.Length;
    }
}
