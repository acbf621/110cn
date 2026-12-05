using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayAssetsTests
{
    private static Task WeeklyExpiry()
    {
        var now=new DateTimeOffset(2026,11,17,0,0,0,TimeSpan.Zero);
        var template=new LocalItemTemplate(490020105,LocalItemKind.Stackable,121,176,ushort.MaxValue,uint.MaxValue,0,1,ushort.MaxValue,new string('B',64))
            {PvfGiftItem=true,WeeklyDeletionDay=4,WeaponQualification=LocalWeaponQualification.None};
        var character=new LocalCharacter(1,0,"Expiry",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,new string('B',64));
        var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        LocalItemAsset Row(ushort slot,DateTimeOffset acquired)
        {
            var grant=LocalGiftBoxRules.Grant(template,16,acquired);
            return new(Guid.NewGuid(),template,16,0,slot,grant.Attributes,grant.Raw119,[]);
        }
        var expired=Row(147,now.AddDays(-8));var future=Row(148,now);
        var before=new LocalAssetsSnapshot(owner,1,1,character.Revision,[]){Items=[expired,future],Gold=17,Coin=2};
        var catalog=new ExpiryTemplates(template);
        var next=LocalInventoryExpiryRules.Plan(account,before,catalog,now);
        Check.Equal(1,next.Items.Length);Check.True(LocalItemRules.Same(future,next.Items.Single()));
        Check.Equal(before.Gold,next.Gold);Check.Equal(before.Coin,next.Coin);Check.Equal(before.Cera,next.Cera);
        var receipt=next.Receipts["inventory:weekly-expiry:"+expired.InstanceId.ToString("N")];
        var retired=JsonSerializer.Deserialize<LocalItemAsset>(receipt.Input)!;
        Check.True(LocalItemRules.Same(expired,retired));Check.Equal(expired.Attributes.ExpiresAt,retired.Attributes.ExpiresAt);
        Check.True(ReferenceEquals(next,LocalInventoryExpiryRules.Plan(account,next,catalog,now.AddDays(1))));
        foreach(var unproven in new[]{expired with {Raw119=expired.Raw119.SetItem(56,(byte)(expired.Raw119[56]^1))},
            expired with {Detail=[1]},expired with {Attributes=expired.Attributes with {Locked=true}}})
        {
            var state=before with {Items=[unproven]};
            Check.True(ReferenceEquals(state,LocalInventoryExpiryRules.Plan(account,state,catalog,now)));
        }
        foreach(var other in new[]{template with {ResourceHash=new string('C',64)},template with {TemplateId=490020106},template with {WeeklyDeletionDay=null}})
            Check.True(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(account,before,new ExpiryTemplates(other),now)));
        var atDeadline=DateTimeOffset.FromUnixTimeSeconds(expired.Attributes.ExpiresAt!.Value);
        Check.True(ReferenceEquals(before,LocalInventoryExpiryRules.Plan(account,before,catalog,atDeadline.AddSeconds(-1))));
        Check.Equal(1,LocalInventoryExpiryRules.Plan(account,before,catalog,atDeadline).Items.Length);
        return Task.CompletedTask;
    }
}
