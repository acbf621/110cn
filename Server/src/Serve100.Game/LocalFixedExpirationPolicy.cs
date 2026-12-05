using System.Collections.Concurrent;

namespace Serve100.Game;

/// <summary>
/// 固定日期期限（[expiration date] / [fatiguetime monthly delete]）全局去除策略。
/// 仅去除固定日期与月删期限，保留相对期限（[usable period]）以及每日/每周删除（[daily delete item] / [weekly delete item]）。
/// 默认关闭以保持既有期限回归测试严格验证原始行为；宿主配置 server.json 默认开启。
/// </summary>
public static class LocalFixedExpirationPolicy
{
    /// <summary>110CN 客户端 32 位有符号时间戳安全上限：2037-12-31 23:59:59 UTC+8。</summary>
    public const uint Client110ExtendedFixedExpirySeconds = 2145887999u;

    private static readonly ConcurrentDictionary<uint, byte> FixedExpirationTemplates = new();

    public static bool DisableFixedExpirations { get; set; }

    /// <summary>
    /// 110CN 客户端在 PVF 声明 [expiration date] 时会按 raw119[56..60] - now 计算剩余时间；
    /// 当开启 DisableFixedExpirations 且此开关为 true 时，对带固定期限的模板在发包层写入 2037-12-31 23:59:59，
    /// 避免写入 0 被客户端判定为已过期。100 级保持 false 零回归。
    /// </summary>
    public static bool ExtendFixedExpirationsOnWire { get; set; }

    public static void MarkFixedExpirationTemplate(uint templateId)
    {
        if (templateId is > 0 and < uint.MaxValue)
            FixedExpirationTemplates[templateId] = 1;
    }

    public static void MarkFixedExpirationTemplates(IEnumerable<uint> templateIds)
    {
        foreach (uint templateId in templateIds)
        {
            if (templateId is > 0 and < uint.MaxValue)
                FixedExpirationTemplates[templateId] = 1;
        }
    }

    public static bool IsFixedExpirationTemplate(uint templateId)
        => FixedExpirationTemplates.ContainsKey(templateId);

    public static bool ShouldExtendFixedExpiryOnWire(uint templateId)
        => DisableFixedExpirations && ExtendFixedExpirationsOnWire && FixedExpirationTemplates.ContainsKey(templateId);

    public static uint ResolveWireExpiry(uint templateId, uint currentRawExpiry)
        => currentRawExpiry == 0 && ShouldExtendFixedExpiryOnWire(templateId)
            ? Client110ExtendedFixedExpirySeconds
            : currentRawExpiry;

    public static bool IsLegacyFixedExpiry(LocalItemAsset row)
        => DisableFixedExpirations
           && row.Attributes.ExpiresAt is not null
           && !row.Attributes.CompoundEmblemDeadline
           && !row.Template.RentalWeapon
           && row.Template.RelativeLifetimeSeconds == 0
           && !row.Template.DailyDeletion
           && row.Template.WeeklyDeletionDay is null
           && (row.Template.ResourceExpiration is not null
               || row.Template.FatigueTimeMonthlyDeletion
               || FixedExpirationTemplates.ContainsKey(row.Template.TemplateId));

    public static bool IsLegacyFixedExpiry(LocalSpecialAsset row)
        => DisableFixedExpirations
           && row.Attributes.ExpiresAt is not null
           && row.Template.RelativeLifetimeSeconds == 0
           && !row.Template.DailyDeletion
           && row.Template.WeeklyDeletionDay is null
           && (row.Template.ResourceExpiration is not null
               || FixedExpirationTemplates.ContainsKey(row.Template.TemplateId));

    public static long? EffectiveExpiry(LocalItemAsset row)
        => IsLegacyFixedExpiry(row) ? null : row.Attributes.ExpiresAt;

    public static long? EffectiveExpiry(LocalSpecialAsset row)
        => IsLegacyFixedExpiry(row) ? null : row.Attributes.ExpiresAt;

    public static long? EffectiveResourceExpiration(LocalItemTemplate template)
        => DisableFixedExpirations ? null : template.ResourceExpiration;

    public static long? EffectiveResourceExpiration(LocalSpecialTemplate template)
        => DisableFixedExpirations ? null : template.ResourceExpiration;

    public static bool EffectiveMonthlyDeletion(LocalItemTemplate template)
        => !DisableFixedExpirations && template.FatigueTimeMonthlyDeletion;

    public static bool IsExpired(LocalItemAsset row, long nowSeconds)
        => EffectiveExpiry(row) is { } expiry && expiry <= nowSeconds
           || EffectiveResourceExpiration(row.Template) is { } end && end <= nowSeconds;

    public static bool IsExpired(LocalSpecialAsset row, long nowSeconds)
        => EffectiveExpiry(row) is { } expiry && expiry <= nowSeconds
           || EffectiveResourceExpiration(row.Template) is { } end && end <= nowSeconds;
}
