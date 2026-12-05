using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class EquipmentRepairTests
{
    internal static readonly string Hash=new('A',64);
    internal static LocalItemTemplate Template(uint id)=>new(id,id==20?LocalItemKind.Weapon:LocalItemKind.Equipment,
        9,64,id==20?(ushort)12:(ushort)14,1,id==20?(ushort)45:(ushort)50,1,ushort.MaxValue,Hash)
        {WornSlotIsNative=id!=20,WeaponQualification=LocalWeaponQualification.None};
    internal sealed class Catalog(ushort town=39,Func<LocalEquipmentRepairDefinition,LocalEquipmentRepairDefinition>? change=null) : ILocalCommerceCatalog
    {
        public int QuickRepairPercent=>150;
        public void RequireNpc(LocalCharacter character,uint npc)
        {if(character.Town!=town || character.Area!=0 || npc!=1)throw new InvalidDataException("Synthetic NPC absent");}
        public void RequireRepair(LocalCharacter character,uint sourceContext)
        {if(sourceContext!=ushort.MaxValue)throw new InvalidDataException("Synthetic repair-item source unsupported");RequireNpc(character,1);}
        public LocalEquipmentRepairDefinition? FindRepair(uint id)
        {
            if(id is not (20 or 30))return null;
            var result=new LocalEquipmentRepairDefinition(id,Hash,id==20?3:5,id==20?1680:1000,Template(id).MaximumDurability,0.08415f);
            return change?.Invoke(result)??result;
        }
        public LocalNpcOffer ResolveNpc(LocalCharacter c,uint npc,uint shop,uint id)=>throw new InvalidDataException();
        public LocalCashOffer ResolveCash(LocalCharacter c,uint id)=>throw new InvalidDataException();
        public uint SalePrice(uint id)=>throw new InvalidDataException();
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint id,Random? random=null)=>throw new InvalidDataException();
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Equipment repair independent native23 fields and scalar-float cost rounding",WireAndCost);
        yield return("Equipment repair preserves crafted mythology variants and rejects corrupted tails",MythologyRepair);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Equipment repair exact batch payment UID guards rollback poison plan and reconnect",Storage);
        yield return("Equipment repair real TCP23 and 217 single all replay rejection and SQL rollback",CommerceIntegrationTests.EquipmentRepairTcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Equipment repair actual PVF rusty katana price grade durability rate and Linus menu",Actual);}
    private static Task WireAndCost()
    {
        var one=LocalEquipmentRepairPackets.Read(Convert.FromHexString("030C000100000000"));
        Check.Equal(new LocalEquipmentRepairRequest(3,12,1,0,0),one);
        Check.Equal(new LocalEquipmentRepairRequest(3,12,65535,0,0),LocalEquipmentRepairPackets.Read(Convert.FromHexString("030C00FFFF000000")));
        Check.Equal(new LocalEquipmentRepairRequest(0,11,65535,0,0),LocalEquipmentRepairPackets.Read(Convert.FromHexString("000B00FFFF000000")));
        Check.Equal(new LocalEquipmentRepairRequest(0,65535,1,0,0),LocalEquipmentRepairPackets.Read(Convert.FromHexString("00FFFF0100000000")));
        Check.Bytes(Convert.FromHexString("01E8030000030C000000"),LocalEquipmentRepairPackets.Repaired(1000,3,12));
        foreach(string hex in new[]{"","00000000000000","030C00010000000000","010C000100000000"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentRepairPackets.Read(Convert.FromHexString(hex)));
        foreach(string hex in new[]{"012700","002600","01B101"})LocalEquipmentRepairPackets.ReadAll(Convert.FromHexString(hex));
        foreach(string hex in new[]{"","0127","01270000"})
            Check.Throws<ProtocolException>(()=>LocalEquipmentRepairPackets.ReadAll(Convert.FromHexString(hex)));
        var definition=new Catalog().FindRepair(20)!;
        Check.Equal(113u,LocalEquipmentRepairRules.Cost(definition,0));
        Check.Equal(88u,LocalEquipmentRepairRules.Cost(definition,10));
        Check.Equal(3u,LocalEquipmentRepairRules.Cost(definition,44));
        Check.Equal(0u,LocalEquipmentRepairRules.Cost(definition,45));
        Check.Equal(67u,LocalEquipmentRepairRules.Cost(new Catalog().FindRepair(30)!,10));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Cost(definition,46));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Cost(definition with {CostRate=float.NaN},0));
        return Task.CompletedTask;
    }
    private static Task MythologyRepair()
    {
        var fixture=EquipmentSelectionTests.Fixture();
        var template=Template(30) with {MinimumLevel=100,MythologyHash=Hash,MythologyOptions=3};
        var variants=new LocalMythologyState(Hash,3,1,2,3);
        var raw=new byte[119];variants.Bytes().CopyTo(raw,114);
        var item=new LocalItemAsset(Guid.NewGuid(),template,1,3,14,
            new LocalItemAttributes(123456,10){Mythology=variants},raw.ToImmutableArray(),[]);
        item=LocalEquipmentCraftRules.WithAttributes(item,item.Attributes with {Reinforcement=12,Enchantment=123});
        var assets=LocalItemRules.WithItems(fixture.Assets,[item]);
        var before=EquipmentSelectionTests.Match(fixture.Account,assets);
        var catalog=new Catalog(before.Account.Selected!.Town);
        var request=new LocalEquipmentRepairCommand(1,3,14,65535,0,0);
        var plan=LocalEquipmentRepairRules.Plan(before.Account,before.Assets,request,catalog);
        var repaired=LocalItemRules.All(plan).Single();
        Check.Equal((ushort)50,repaired.Attributes.Durability);
        Check.Equal(before.Assets.Gold-67,plan.Gold);
        Check.True(LocalItemRules.Same(item,repaired with {Attributes=repaired.Attributes with {Durability=10}}));
        Check.True(LocalEquipmentRepairRules.ValidateTransition(before.Account,before.Assets,before.Account.Selected!,plan,catalog).Contains(item.InstanceId));
        foreach(var invalid in new[]{item with {Raw119=item.Raw119.SetItem(114,9)},
            item with {Raw119=item.Raw119.SetItem(100,1)},item with {Attributes=item.Attributes with {Locked=true}}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(before.Account,
                LocalItemRules.WithItems(before.Assets,[invalid]),request,catalog));
        return Task.CompletedTask;
    }
    private static async Task Storage()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var grants=new[]{20u,30u}.Select(id=>new LocalAssetGrant(Template(id),1,new(123,10))).ToImmutableArray();
        var seeded=LocalAssetMutations.PlanChange(f.Account,f.Assets,[],grants,new(Gold:1000));
        using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,seeded,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var worn=LocalItemRules.WithItems(f.Assets,LocalItemRules.All(f.Assets).Select(row=>row.Template.TemplateId==30
            ?row with {Location=3,Slot=14}:row));
        using(var write=await f.AssetsStore.PrepareAssetsAsync(f.Account,f.Assets,worn,default))
        {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
        var seal=new LocalMagicSealState(new(74,23,24),null,null,244,1300,Hash);
        string sealJson=JsonSerializer.Serialize(seal).Replace("'","''");
        await using(var db=await f.OpenMySqlAsync())
        {
            using var sql=db.CreateCommand();
            sql.CommandText="""
                UPDATE local_item_assets SET attributes_json=JSON_SET(CONVERT(attributes_json USING utf8mb4),'$.MagicSeal',CAST(@seal AS JSON))
                WHERE character_id=@id AND location=3
                """;
            sql.Parameters.AddWithValue("@seal",sealJson);
            sql.Parameters.AddWithValue("@id",f.Account.Selected!.Id);
            Check.Equal(1,await sql.ExecuteNonQueryAsync());
        }
        await f.Reconnect(Guid.NewGuid());
        var before=f.Assets;var command=new LocalEquipmentRepairCommand(1,0,65535,65535,0,0);var catalog=new Catalog();
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,command,new Catalog(38)));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account with {Selected=f.Account.Selected! with {Area=1}},before,command,catalog));
        var single=LocalEquipmentRepairRules.Plan(f.Account,before,new(2,3,14,65535,0,0),catalog);
        Check.Equal(933L,single.Gold);Check.Equal((ushort)50,LocalItemRules.All(single).Single(row=>row.Location==3).Attributes.Durability);
        Check.Equal((ushort)10,LocalItemRules.All(single).Single(row=>row.Location==0).Attributes.Durability);
        var plan=LocalEquipmentRepairRules.Plan(f.Account,before,command,catalog);
        Check.Equal(845L,plan.Gold);Check.Equal(2,LocalItemRules.All(plan).Length);
        Check.True(LocalItemRules.All(plan).All(row=>row.Attributes.Durability==row.Template.MaximumDurability));
        Check.True(LocalItemRules.All(before).Select(row=>row.InstanceId).Order().SequenceEqual(LocalItemRules.All(plan).Select(row=>row.InstanceId).Order()));
        using(var aborted=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,plan,catalog,default)){}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        foreach(var invalid in new[]{command with {Mode=1},command with {Quick=1},command with {Npc=0},command with {Npc=1},command with {Npc=2},command with {List=3},command with {Slot=64}})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,invalid,catalog));
        Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before with {Gold=154},command,catalog));
        foreach(var mutate in new Func<LocalItemAsset,LocalItemAsset>[]
        {
            row=>row with {Attributes=row.Attributes with {Locked=true}},
            row=>row with {Attributes=row.Attributes with {Reinforcement=1}},
            row=>row with {Attributes=row.Attributes with {ExpiresAt=1}},
            row=>row with {Detail=[1]},row=>row with {Raw119=row.Raw119.SetItem(100,1)}
        })
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,
                LocalItemRules.WithItems(before,LocalItemRules.All(before).Select(mutate)),command,catalog));
        foreach(var changedCatalog in new[]{new Catalog(change:d=>d with {ResourceHash=new string('B',64)}),
            new Catalog(change:d=>d with {MaximumDurability=44}),new Catalog(change:d=>d with {CostRate=float.NaN})})
            Check.Throws<InvalidDataException>(()=>LocalEquipmentRepairRules.Plan(f.Account,before,command,changedCatalog));
        var forged=plan with {Gold=plan.Gold+1};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,forged,catalog,default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,plan with {Receipts=before.Receipts},default);});
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,before,f.Account.Selected!,plan,default);});
        var entry=plan.Receipts.Single(pair=>!before.Receipts.ContainsKey(pair.Key));
        var input=JsonSerializer.Deserialize<LocalEquipmentRepairInput>(entry.Value.Input)!;
        var cheap=input with {Items=input.Items.Select(line=>line with {Definition=line.Definition with {RepairPrice=0}}).ToImmutableArray()};
        var tampered=plan with {Gold=before.Gold,Receipts=plan.Receipts.SetItem(entry.Key,entry.Value with
            {Input=JsonSerializer.Serialize(cheap),Result=JsonSerializer.Serialize(new LocalEquipmentRepairResult(0))})};
        await Check.ThrowsAsync<InvalidDataException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,tampered,catalog,default);});
        await Check.ThrowsAsync<OperationCanceledException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,plan,catalog,new CancellationToken(true));});
        await f.ExecuteMySqlAsync("""
            CREATE TRIGGER reject_repair BEFORE UPDATE ON local_weapon_assets FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='repair rollback'
            """);
        try{await Check.ThrowsAsync<LocalEntryPersistenceException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(f.Account,before,plan,catalog,default);write.Commit();});}
        finally{await f.ExecuteMySqlAsync("DROP TRIGGER reject_repair");}
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new CommerceIntegrationTests.Items(),new FoundationExecutor());
        var effect=await executor.ExecuteAsync(command,f.Context(),default);
        using(var prepared=effect.Prepared)
        {
            Check.True(prepared is not null,"Mixed bag/worn repair must enter the shared prepared commerce effect");
            Check.True(prepared!.Commit() is null);var result=(LocalCommerceOutcome)prepared.Success.Outcome!;
            Check.Equal(LocalCommerceStatus.EquipmentRepaired,result.Result);f.Account=result.Account;f.Assets=result.Assets!;
        }
        long revision=f.Account.Selected!.Revision;
        Check.True(ReferenceEquals(f.Assets,LocalEquipmentRepairRules.Plan(f.Account,f.Assets,command,catalog)));
        Check.Equal(revision,f.Account.Selected.Revision);
        var saved=f.Assets;var retired=f.Account;await f.Reconnect(Guid.NewGuid());Check.Equal(845L,f.Assets.Gold);
        Check.True(LocalItemRules.All(saved).All(old=>LocalItemRules.All(f.Assets).Any(row=>LocalItemRules.Same(old,row))));
        Check.Equal(1,f.Assets.Receipts.Count(pair=>pair.Key.StartsWith("equipment-repair:",StringComparison.Ordinal)));
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>{using var write=await f.AssetsStore.PrepareEquipmentRepairAsync(retired,saved,saved,catalog,default);});
    }
    private static Task Actual()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var catalog=new LocalCommerceCatalog(provider);catalog.Prepare();catalog.PreheatItem(27601);
        var definition=catalog.FindRepair(27601)!;Check.True(definition is not null);
        var character=new LocalCharacter(1,0,"catalog",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),38,2,0,0,0,0,"");
        catalog.RequireRepair(character,ushort.MaxValue);
        Check.Throws<InvalidDataException>(()=>catalog.RequireRepair(character with {Area=ushort.MaxValue},ushort.MaxValue));
        foreach(var (npc,path) in new[]{
            (100000610u,"map/kcontents2/black_purgatory/black_purgatory/black_purgatory_(10.1).map"),
            (1051u,"map/lost_land/distraction_forest/38039(0,1)npc.map")})
        {
            var placed=LocalDungeonCatalog.UnconditionalNpcs(provider.ReadText(path,1024*1024));
            Check.Equal(npc,catalog.PlacedRepairMerchant(new LocalDungeonRoom(0,0,1,[]){NpcTemplates=placed}));
        }
        Check.Equal(0u,catalog.PlacedRepairMerchant(new LocalDungeonRoom(0,0,1,[]){NpcTemplates=[1054]}));
        catalog.RequireRepair(character with {Town=131,Area=2},ushort.MaxValue);
        Check.Throws<InvalidDataException>(()=>catalog.RequireRepair(character with {Town=131,Area=0},ushort.MaxValue));
        Check.Equal(150,catalog.QuickRepairPercent);
        Check.Equal(1680,definition!.RepairPrice);Check.Equal(3,definition.Grade);Check.Equal((ushort)45,definition.MaximumDurability);
        Check.Equal(0.08415f,definition.CostRate);Check.Equal(113u,LocalEquipmentRepairRules.Cost(definition,0));
        Check.True(definition.SupportsCrafted,"Actual native100 upgrade and amplify repair multipliers must all be1 before permitting crafted repairs");
        return Task.CompletedTask;
    }
}
