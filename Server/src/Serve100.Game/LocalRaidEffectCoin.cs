using System.Collections.Immutable;
using System.Security.Cryptography;

namespace Serve100.Game;

public sealed record LocalRaidEffectCoinUse(uint Item,ushort Slot,bool IsNew=true):SessionCommand;
public sealed record LocalRaidEffectCoinOutcome(bool Used,LocalAccountSnapshot Account,LocalAssetsSnapshot? Assets,byte Effect=0,string? Reason=null):IModuleOutcome
{
    public string Status=>Used?"Used":"Rejected";
    public ImmutableArray<IModuleState> StateChanges=>Used&&Assets is not null?[Account,Assets]:[];
}
public sealed class LocalRaidEffectCoinExecutor(ILocalAssetsStore store,ILocalItemTemplates templates,ILocalTownRoutes towns,ICommandExecutor inner):ICommandExecutor
{
    public const uint Item=490018229;
    public static LocalCharacter Plan(LocalAccountSnapshot account,LocalAssetsSnapshot assets,LocalRaidEffectCoinUse use,
        ILocalItemTemplates templates,ILocalTownRoutes towns,LocalChannelTownScene? scene,long now)
    {
        LocalAssetsRules.Validate(assets,account);
        scene?.RequireTown(account);
        var c=account.Selected!;
        if(!use.IsNew||use.Item!=Item||now<=0||!LocalChannelTownScene.ReadyTown(account,scene)||!c.Gameplay.Initialized||c.Gameplay.Progression.Hp==0
            ||(scene?.IsSeriaRoom??towns.IsRoom(c.Town,c.Area)))
            throw new InvalidDataException("The Siroco coin requires a living character in an outdoor town");
        var position=scene?.TownCharacter(account)??c;
        var template=templates.Get(Item)??throw new InvalidDataException("Siroco coin resource is unavailable");
        var coin=LocalItemRules.All(assets).SingleOrDefault(row=>row.Location==0&&row.Slot==use.Slot);
        if(coin is null||coin.InstanceId==Guid.Empty||coin.Count!=1||!LocalItemQuickSlots.OpenInventory(coin,assets)
            ||template is not {TemplateId:Item,Kind:LocalItemKind.Stackable,StackLimit:1,FirstBagSlot:65,LastBagSlot:120}
            ||!LocalItemRules.SameBoxSourceTemplate(coin.Template,template)||!LocalItemRules.OrdinaryNew(coin)||coin.Attributes.Locked||!coin.Detail.IsEmpty
            ||LocalFixedExpirationPolicy.IsExpired(coin,now/1000)||LocalFixedExpirationPolicy.EffectiveResourceExpiration(template) is {} end&&end<=now/1000
            ||c.Level<template.MinimumLevel||!LocalItemRules.PermitsJob(template.UsableJobs,c.Job)||!towns.AllowsPosition(position,LocalTownRules.Point(position)))
            throw new InvalidDataException("The Siroco coin source or location is invalid");
        // The intact, reusable source declares a five minute item cooldown and three equal effect weights.
        var cooldowns=LocalPotionRules.ApplyCooldown(c,"item:490018229",now,300000);
        return c with {Gameplay=c.Gameplay with {PotionCooldowns=cooldowns}};
    }
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalRaidEffectCoinUse use)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        CommandEffect Reject(string reason)=>new("LocalRaidEffectCoin",new LocalRaidEffectCoinOutcome(false,account,null,Reason:reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Reject("Coin owner retired");
        var scene=LocalChannelTownScene.CaptureTown(context,account);
        if(LocalChannelTownScene.RequiresScene(context)&&scene is null||!LocalAssetsRules.CanMove(account,
            context.Snapshot.Get<LocalDungeonState>(),context.Snapshot.Get<LocalTownRecovery>(),scene))return Reject("A ready town is required");
        try
        {
            var before=await store.ReadAssetsAsync(account,token);
            var character=Plan(account,before,use,templates,towns,scene,DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            var write=scene is null?await store.PrepareGameplayChangeAsync(account,before,character,before,token)
                :await store.PrepareTownSceneGameplayChangeAsync(account,before,character,before,scene,token);
            try
            {
                LocalPreparedGameplayProof.Validate(write,account,before,character,before);
                var result=new LocalRaidEffectCoinOutcome(true,write.ProposedAccount,write.ProposedAssets,(byte)RandomNumberGenerator.GetInt32(3));
                return new("LocalRaidEffectCoin",Prepared:new LocalDungeonPreparedEffect(write,new("LocalRaidEffectCoin",result),Reject("Coin cooldown rolled back")));
            }
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Reject("Coin owner retired");}
        catch(LocalEntryPersistenceException error){return Reject(error.Phase);}
        catch(InvalidDataException error){return Reject(error.Message);}
    }
}
