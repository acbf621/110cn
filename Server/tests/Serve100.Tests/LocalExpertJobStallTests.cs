using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalExpertJobStallTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Expert stall placement advances to the declared point and rejects leaving it",()=>Run(Placement));
        yield return("Expert stall disassembly settles customer equipment, shop fee and keeper progression",()=>Run(Disassemble));
        yield return("Expert stall proof rejects stale participants, expired inputs and forged wallet changes",()=>Run(Rejects));
        yield return("Expert stall enchant consumes customer materials for the keeper's attempt and preserves target identity",()=>Run(Enchant));
    }

    private const long At=1770000000;
    private const uint Fee=50;
    private static Task Run(Action test){test();return Task.CompletedTask;}
    private static readonly string Hash=new('A',64);
    private static readonly LocalItemTemplate Armor=new(700,LocalItemKind.Equipment,9,64,17,1,40,1,ushort.MaxValue,Hash){WornSlotIsNative=true};
    private static readonly LocalItemTemplate Stack=new(3037,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash);
    private static readonly LocalItemTemplate Card=Stack with {TemplateId=800,MonsterCard=true};
    private static readonly LocalItemTemplate Reagent=Stack with {TemplateId=801};
    private static LocalItemAsset Item(LocalItemTemplate template,ushort slot,uint count=1,byte location=0)
        =>new(Guid.NewGuid(),template,count,location,slot,new(template.Kind==LocalItemKind.Equipment?1U:0U,template.MaximumDurability),new byte[119].ToImmutableArray(),[]);
    private static LocalSocialParticipant Player(ushort id,LocalExpertJobState? job,long gold,params LocalItemAsset[] rows)
    {
        var owner=Guid.NewGuid();
        var profile=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},ExpertJob=job};
        var character=new LocalCharacter(id,0,"Stall"+id,0,70,0,1,
            new(ImmutableDictionary<string,long>.Empty.Add("inventory_limit",100000)),38,0,400,300,0,0,Hash)
            {Gameplay=profile,Worn=rows.Where(row=>row.Location==3).ToImmutableArray()};
        var account=new LocalAccountSnapshot($"cloud:{id}",owner,1,LocalEntryPhase.TownReady,[character],character);
        return new(account,new(owner,1,id,1,[]){Gold=gold,Items=rows.ToImmutableArray()});
    }
    private static (LocalSocialParticipant Customer,LocalSocialParticipant Keeper,LocalExpertJobShopState Shop,Resources Catalog) Fixture(
        byte job,long customerGold,long keeperGold,params LocalItemAsset[] rows)
    {
        var customer=Player(11,null,customerGold,rows);
        var keeper=Player(12,new(job,1,0,300,job==1?ImmutableHashSet.Create(812U):ImmutableHashSet<uint>.Empty),keeperGold);
        var resources=new Resources();
        return(customer,keeper,LocalExpertJobShopRules.Open(keeper.Account,job,Fee,410,300,Guid.NewGuid(),resources),resources);
    }
    private static LocalExpertJobShopPlan Plan(LocalSocialParticipant customer,LocalSocialParticipant keeper,LocalExpertJobShopState shop,
        LocalExpertJobCommand request,Resources resources,long position=7)
        =>LocalExpertJobShopRules.Plan(customer,keeper,request,shop,resources,resources,resources,resources,17,At,position);
    private static void Placement()
    {
        var (_,keeper,shop,_)=Fixture(1,0,0);
        shop=shop with {X=463,Y=333};
        var firstStep=AtPosition(401,301);
        var first=shop.AdvancePlacement(firstStep);
        Check.True(first is not null && first.Current(firstStep));
        Check.True(first!.AdvancePlacement(AtPosition(400,301)) is null);
        Check.True(first.AdvancePlacement(AtPosition(402,334)) is null);
        Check.True(first.AdvancePlacement(AtPosition(402,302) with {Epoch=shop.Epoch+1}) is null);
        var deployed=first.AdvancePlacement(AtPosition(463,333));
        Check.True(deployed is not null && deployed.Current(AtPosition(463,333)));
        Check.True(deployed!.AdvancePlacement(AtPosition(462,333)) is null);
        Check.True(deployed.AdvancePlacement(AtPosition(464,334)) is null);

        LocalAccountSnapshot AtPosition(ushort x,ushort y)
        {
            var character=keeper.Account.Selected! with {X=x,Y=y};
            return keeper.Account with {Selected=character,Characters=[character]};
        }
    }

    private static void Disassemble()
    {
        var equipment=Item(Armor,9);var second=Item(Armor,10);
        var (customer,keeper,shop,resources)=Fixture(3,200,10,equipment,second);
        var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Disassemble,Owner:12){SourceSlots=[9]};
        var plan=Plan(customer,keeper,shop,request,resources);
        Check.Equal(150L,plan.Transfer.SenderNext.Assets!.Gold);
        Check.Equal(60L,plan.Transfer.RecipientNext.Assets!.Gold);
        Check.True(plan.Transfer.SenderNext.Character.Gameplay.ExpertJob is null);
        Check.Equal((ushort)297,plan.AfterState.Durability);
        Check.Equal(1U,plan.AfterState.Experience);
        Check.Equal((ushort)1,plan.Result.Successes);
        Check.Equal(7U,plan.Transfer.SenderNext.Assets.Items.Single(row=>row.Template.TemplateId==3037).Count);
        Check.True(!plan.Transfer.SenderNext.Assets.Items.Any(row=>row.InstanceId==equipment.InstanceId));
        Check.True(plan.Transfer.RecipientNext.Assets.Items.IsEmpty);
        Check.Equal(50L,plan.Fee);
        plan.Transfer.Proof.Validate(plan.Transfer,resources);
        var materialized=new Prepared(plan.Transfer);
        plan.Transfer.Proof.ValidateMaterialized(plan.Transfer,materialized);
        var bought=materialized.ProposedSender;
        var owner=materialized.ProposedRecipient;
        Check.Equal(1L,bought.Account.AssetRevision);
        Check.Equal(1L,bought.Assets!.AccountRevision);
        Check.Equal(0L,owner.Account.AssetRevision);
        var continued=Plan(bought,owner,shop,request with {Sequence=8,SourceSlots=[10]},resources,8);
        var originalStack=bought.Assets.Items.Single(row=>row.Template.TemplateId==3037);
        var merged=continued.Transfer.SenderNext.Assets!.Items.Single(row=>row.Template.TemplateId==3037);
        Check.Equal(14U,merged.Count);Check.Equal(originalStack.InstanceId,merged.InstanceId);
        var secondCommit=new Prepared(continued.Transfer);
        continued.Transfer.Proof.ValidateMaterialized(continued.Transfer,secondCommit);
        Check.Equal(2L,secondCommit.ProposedSender.Account.AssetRevision);
        Check.Equal(100L,secondCommit.ProposedSender.Assets!.Gold);
        Check.Equal(110L,secondCommit.ProposedRecipient.Assets!.Gold);
        var batched=Plan(customer,keeper,shop,request with {SourceSlots=[9,10]},resources);
        Check.Equal(100L,batched.Fee);Check.Equal((ushort)2,batched.Result.Successes);
        Check.True(LocalExpertJobShopRules.IsReplay(bought,request,7));
        Check.True(!LocalExpertJobShopRules.IsReplay(materialized.ProposedSender,request,65543));
        Check.Throws<InvalidDataException>(()=>Plan(materialized.ProposedSender,keeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>plan.Transfer.Proof.ValidateMaterialized(plan.Transfer,new Prepared(plan.Transfer,equipment.InstanceId)));
    }
    private static void Rejects()
    {
        var equipment=Item(Armor,9) with {Attributes=new(1,40,ExpiresAt:At+1)};
        var (customer,keeper,shop,resources)=Fixture(3,200,10,equipment);
        var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Disassemble,Owner:12){SourceSlots=[9]};
        var quote=Plan(customer,keeper,shop,request,resources).Transfer;
        var proof=(LocalExpertJobShopProof)quote.Proof;
        proof.RequireUnexpired(quote,At);
        Check.Throws<InvalidDataException>(()=>proof.RequireUnexpired(quote,At+1));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop with {Epoch=shop.Epoch+1},request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop with {Active=false},request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop with {Fee=10001},request,resources));
        Check.Equal((ushort)410,shop.X);Check.Equal((ushort)400,shop.AnchorX);
        var moved=keeper.Account.Selected! with {X=410};
        var movedKeeper=keeper with {Account=keeper.Account with {Selected=moved,Characters=[moved]}};
        Check.Throws<InvalidDataException>(()=>Plan(customer,movedKeeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer with {Assets=customer.Assets! with {Gold=49}},keeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer with {Assets=customer.Assets! with {Items=[equipment with {Attributes=equipment.Attributes with {Locked=true}}]}},keeper,shop,request,resources));
        Check.Throws<InvalidDataException>(()=>Plan(customer,keeper,shop,request with {SourceSlots=[9,9]},resources));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote with {Sender=customer with {Assets=customer.Assets! with {Items=[equipment with {InstanceId=Guid.NewGuid()}]}}},resources));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote with {RecipientNext=quote.RecipientNext with {Assets=quote.RecipientNext.Assets! with {Gold=61}}},resources));
        Check.Throws<InvalidDataException>(()=>proof.Validate(quote with {SenderNext=quote.SenderNext with {Character=quote.SenderNext.Character with
            {Gameplay=quote.SenderNext.Character.Gameplay with {ExpertJob=keeper.Account.Selected!.Gameplay.ExpertJob}}}},resources));
        Check.Equal(200L,customer.Assets!.Gold);
        Check.Equal(10L,keeper.Assets!.Gold);
        Check.Equal(equipment.InstanceId,customer.Assets.Items.Single().InstanceId);
    }
    private static void Enchant()
    {
        var target=Item(Armor,17,location:3);
        var card=Item(Card,121,2);
        var material=Item(Reagent,122,4);
        var (customer,keeper,shop,resources)=Fixture(1,200,10,target,card,material);
        var request=new LocalExpertJobCommand(7,LocalExpertJobOperation.Enchant,812,SourceSlot:121,TargetList:3,TargetSlot:17,Owner:12);
        var plan=Plan(customer,keeper,shop,request,resources);
        Check.Equal(150L,plan.Transfer.SenderNext.Assets!.Gold);
        Check.Equal(60L,plan.Transfer.RecipientNext.Assets!.Gold);
        Check.Equal((ushort)298,plan.AfterState.Durability);
        Check.Equal(1U,plan.AfterState.Experience);
        Check.True(plan.Transfer.SenderNext.Character.Gameplay.ExpertJob is null);
        Check.Equal(1U,plan.Transfer.SenderNext.Assets.Items.Single(row=>row.InstanceId==card.InstanceId).Count);
        Check.Equal(2U,plan.Transfer.SenderNext.Assets.Items.Single(row=>row.InstanceId==material.InstanceId).Count);
        var changed=plan.Transfer.SenderNext.Assets.Worn.Single();
        Check.Equal(target.InstanceId,changed.InstanceId);
        Check.Equal(Card.TemplateId,changed.Attributes.Enchantment);
        plan.Transfer.Proof.ValidateMaterialized(plan.Transfer,new Prepared(plan.Transfer));
        resources.Success=0;
        var failed=Plan(customer,keeper,shop,request,resources);
        Check.Equal((ushort)0,failed.Result.Successes);
        Check.Equal((ushort)1,failed.Result.Failures);
        Check.True(LocalItemRules.Same(target,failed.Transfer.SenderNext.Assets!.Worn.Single()));
        Check.Equal(150L,failed.Transfer.SenderNext.Assets.Gold);
        Check.Equal(1U,failed.Transfer.SenderNext.Assets.Items.Single(row=>row.InstanceId==card.InstanceId).Count);
        Check.Equal((ushort)298,failed.AfterState.Durability);
        Check.Equal(0U,failed.AfterState.Experience);
    }

    private sealed class Prepared : IPreparedLocalSocialTransferWrite
    {
        public Prepared(LocalSocialTransferPlan plan,Guid? assignedId=null)
        {
            ProposedSender=Materialize(plan.Sender,plan.SenderNext,assignedId);
            ProposedRecipient=Materialize(plan.Recipient,plan.RecipientNext,null);
        }
        public LocalSocialParticipant ProposedSender {get;}
        public LocalSocialParticipant ProposedRecipient {get;}
        public LocalCharacter ProposedSenderCharacter=>ProposedSender.Account.Selected!;
        public LocalCharacter ProposedRecipientCharacter=>ProposedRecipient.Account.Selected!;
        public void Commit()=>throw new NotSupportedException();
        public void Dispose(){}
        private static LocalSocialParticipant Materialize(LocalSocialParticipant old,LocalSocialCharacterChange change,Guid? assignedId)
        {
            var assets=change.Assets!;
            assets=LocalItemRules.WithItems(assets,LocalItemRules.All(assets).Select(row=>row.InstanceId==Guid.Empty?row with {InstanceId=assignedId??Guid.NewGuid()}:row))
                with {Revision=assets.Revision+1};
            var grants=LocalAssetMutations.Granted(old.Assets!,assets);
            assets=LocalReceiptChanges.MapNewReceipts(old.Assets!,assets,receipt=>receipt with {Revision=assets.Revision,Grants=grants});
            if(old.Assets!.Items.Where(LocalSharedMaterialRules.IsShared).Sum(row=>(long)row.Count)
                !=assets.Items.Where(LocalSharedMaterialRules.IsShared).Sum(row=>(long)row.Count))
                assets=assets with {AccountRevision=assets.AccountRevision+1};
            var character=change.Character with {Revision=assets.Revision,Weapon=assets.Equipped,Worn=assets.Worn};
            return new(old.Account with {Selected=character,Characters=[character],AssetRevision=assets.AccountRevision},assets);
        }
    }

    private sealed class Resources : ILocalExpertJobCatalog,ILocalItemTemplates,ILocalCommerceCatalog,ILocalEquipmentCraftCatalog,ILocalPlayerMailPolicy
    {
        public byte Success=100;
        public LocalExpertJobDefinition? FindJob(byte job)=>new(job,501,[new(1,20,20)],[],[],300,[new(1,100,300)],[],[])
            {MaximumShopFee=10000,EnchantDurabilityMinimumLevel=1,EnchantDurabilityReduction=2,MonsterCardExperience=[new(1,[Success],100,1,1)]};
        public LocalExpertJobRecipe? FindRecipe(uint id)=>id==812?new(id,1,1,0,813,1,[new(Reagent.TemplateId,2)]) {IsEnchant=true}:null;
        public LocalExpertJobRecipe? FindRecipe(byte job,uint index)=>null;
        public LocalExpertJobCard? FindCard(uint id)=>id==Card.TemplateId?new(id,0,1,813,812,[0]):null;
        public LocalExpertJobDisassemblyQuote? QuoteDisassembly(uint template,byte machineLevel,uint saleGold,byte state,Random random,bool selfService=true)
            =>template==Armor.TemplateId?new([new(Stack.TemplateId,7)],3,1):null;
        public LocalItemTemplate? Get(uint template)=>template==Stack.TemplateId?Stack:null;
        public LocalNpcOffer ResolveNpc(LocalCharacter character,uint npc,uint shop,uint template)=>throw new NotSupportedException();
        public LocalCashOffer ResolveCash(LocalCharacter character,uint commodity)=>throw new NotSupportedException();
        public uint SalePrice(uint template)=>100;
        public IReadOnlyDictionary<uint,uint> DisassemblyRewards(uint template,Random? random=null)=>ImmutableDictionary<uint,uint>.Empty;
        public void RequireNpc(LocalCharacter character,uint npc)=>throw new NotSupportedException();
        public LocalEquipmentCraftEquipmentDefinition? FindEquipment(uint template)=>template==Armor.TemplateId?new(template,Hash,"coat",17,1,1,0):null;
        public LocalEquipmentEnchantDefinition? FindEnchant(uint template)=>template==813?new(813,Card.TemplateId,[0],["coat"],[],[],Hash,Hash):null;
        public LocalEquipmentCraftQuote QuoteUpgrade(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel,LocalEquipmentCraftMethod method)
            =>throw new NotSupportedException();
        public LocalEquipmentCraftQuote QuoteForge(LocalEquipmentCraftEquipmentDefinition equipment,byte currentLevel)=>throw new NotSupportedException();
        public void RequireAccess(LocalCharacter character,LocalEquipmentCraftCommand command)=>throw new NotSupportedException();
        public long GoldCarryLimit(byte level)=>100000;
        public long ItemWeight(uint templateId)=>1;
        public LocalPlayerMailAttachmentPolicy? Attachment(uint template)=>null;
    }
}
