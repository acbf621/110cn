using System.Collections.Immutable;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Serve100.Game;

public sealed record LocalWeiyangDungeonCommand(ushort Sequence,sbyte Operation,int CompassSlot,ImmutableArray<byte> Body):SessionCommand;
public enum LocalWeiyangDungeonStatus {Previewed,Cancelled,Admitted,Replayed,Rejected,LeaseLost,PersistenceFailure}
public sealed record LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus Result,LocalAccountSnapshot Account,
    LocalAssetsSnapshot? Assets,LocalDungeonState Run,LocalItemAsset? Compass=null,bool Apply=false,string? Reason=null):IModuleOutcome
{
    public LocalDungeonActorSpace? ActorSpace {get;init;}
    public string Status=>Result.ToString();
    public ImmutableArray<IModuleState> StateChanges=>!Apply||Assets is null?[]:Result==LocalWeiyangDungeonStatus.Admitted
        ?[Account,Assets,Run,ActorSpace!,LocalDungeonSettlementState.Empty,LocalDungeonPendingConfirmationState.Empty]:[Assets];
}

/// <summary>Native MDP entry on the existing serial session and asset transaction.</summary>
public sealed class LocalWeiyangEntryExecutor(ILocalAssetsStore store,ILocalTownRoutes towns,ILocalWeiyangDungeonCatalog dungeons,
    ILocalWeiyangRuntimeCatalog runtime,ILocalWeiyangOddCatalog odd,ILocalWeiyangAssetCatalog templates,ICommandExecutor inner,
    bool clientDelegatedCombat,Func<int,int>? random=null,Func<DateTimeOffset>? clock=null):ICommandExecutor
{
    public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
    {
        if(command is not LocalWeiyangDungeonCommand entry)return await inner.ExecuteAsync(command,context,token);
        var account=context.Snapshot.Get<LocalAccountSnapshot>()??LocalAccountSnapshot.Empty(context.SessionId);
        var before=context.Snapshot.Get<LocalAssetsSnapshot>();var run=context.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        CommandEffect Result(LocalWeiyangDungeonStatus status,string? reason=null,LocalItemAsset? compass=null,bool apply=false)
            =>new("LocalWeiyang",new LocalWeiyangDungeonOutcome(status,account,before,run,compass,apply,reason));
        if(!LocalEntryRules.Owns(account,context.SessionId))return Result(LocalWeiyangDungeonStatus.LeaseLost);
        try
        {
            if(entry.Body.IsDefault||entry.Body.Length!=18||entry.Operation is <0 or >2)
                return Result(LocalWeiyangDungeonStatus.Rejected,"Unsupported native Weiyang request");
            if(entry.Body[13]!=(byte)entry.Operation||BinaryPrimitives.ReadInt32LittleEndian(entry.Body.AsSpan(14,4))!=entry.CompassSlot)
                return Result(LocalWeiyangDungeonStatus.Rejected,"Weiyang command fields differ from the complete native request");
            if(before is null||!before.Current(account))before=await store.ReadAssetsAsync(account,token);
            token.ThrowIfCancellationRequested();LocalAssetsRules.Validate(before,account);
            // Native compassBase removal sends1; the enter confirmation callback sends2.
            if(entry.Operation==1)return Result(LocalWeiyangDungeonStatus.Cancelled);
            if(entry.Operation==2&&run.Current(account)&&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready
                &&run.WeiyangEntry is {} previous&&!LocalWeiyangEntryScene.IsClearedWeiyangRun(account,run))
            {
                var committed=LocalWeiyangEntryRules.RequireCommitted(account,before,run);
                return committed.Body==Convert.ToHexString(entry.Body.AsSpan())&&previous.Compass.Slot==entry.CompassSlot
                    ?Result(LocalWeiyangDungeonStatus.Replayed,compass:previous.Compass)
                    :Result(LocalWeiyangDungeonStatus.Rejected,"A Weiyang run is already active");
            }
            var channelEntrance=LocalWeiyangEntryScene.Require(context,account,towns);
            var selected=LocalWeiyangEntryRules.Compass(account,before,entry.CompassSlot,templates);
            if(entry.Operation==0)return Result(LocalWeiyangDungeonStatus.Previewed,compass:selected,apply:true);
            if(!clientDelegatedCombat)return Result(LocalWeiyangDungeonStatus.Rejected,"Weiyang requires the enabled local combat policy");
            uint seed=unchecked((uint)RandomNumberGenerator.GetInt32(int.MinValue,int.MaxValue));
            bool relaxedClient110=context.Snapshot.Get<LocalChannelState>()?.RelaxedClient110Admission==true;
            var plan=LocalWeiyangEntryRules.Plan(account,before,entry.CompassSlot,entry.Body,dungeons,runtime,odd,templates,
                Guid.NewGuid(),seed,(clock??(()=>DateTimeOffset.UtcNow))(),random??RandomNumberGenerator.GetInt32,channelEntrance,relaxedClient110);
            var definition=plan.Entry.RunPlan.Definition;
            var allocation=(context.Snapshot.Get<LocalDungeonActorSpace>()??new(context.SessionId)).Reserve(context.SessionId,definition);
            var started=Start(account,plan,allocation.First,Stopwatch.GetTimestamp());
            var write=await store.PrepareWeiyangEntryAsync(account,before,plan,dungeons,runtime,odd,templates,token);
            try{return new("LocalWeiyang",Prepared:new Prepared(write,account,before,plan,started,allocation.Next));}
            catch{write.Dispose();throw;}
        }
        catch(LocalEntryLeaseException){return Result(LocalWeiyangDungeonStatus.LeaseLost);}
        catch(LocalEntryPersistenceException error){return Result(LocalWeiyangDungeonStatus.PersistenceFailure,error.Phase);}
        catch(InvalidDataException error){return Result(LocalWeiyangDungeonStatus.Rejected,error.Message);}
        catch(OverflowException){return Result(LocalWeiyangDungeonStatus.Rejected,"Weiyang count or state overflow");}
    }
    internal static LocalDungeonState Start(LocalAccountSnapshot account,LocalWeiyangAdmissionPlan plan,ushort firstActor,long startedAt)
    {
        var run=plan.Entry.RunPlan;
        var definition=run.Definition;
        var party=plan.Entry.Party;
        return new(account.OwnerGuid,account.Epoch,account.Selected!.Id,LocalDungeonPhase.Loading,246,[definition.Id],definition,run.Seed)
        {
            RunId=run.RunId,WeiyangEntry=plan.Entry,ActorFirst=firstActor,
            WeiyangAltarObservations=ImmutableDictionary<ushort,LocalWeiyangAltarObservation>.Empty,
            RewardLevel=account.Selected.Level,PartyMemberCount=checked((byte)(party?.Characters.Length??1)),
            PartyCombatMembers=party?.Characters??[],PartyCombatSlots=party?.Slots??[],SharedPartyGeneration=party?.Generation??Guid.Empty,
            StartedAtTimestamp=startedAt,RequestedDungeon=definition.Id,
            Room=definition.Start,Visited=ImmutableHashSet.Create((definition.Start.X,definition.Start.Y))
        };
    }
    private sealed class Prepared:IPreparedCommandEffect
    {
        private readonly IPreparedLocalAssetsWrite write;private readonly CommandEffect failure;private int disposed;
        public CommandEffect Success {get;}
        public Prepared(IPreparedLocalAssetsWrite transaction,LocalAccountSnapshot account,LocalAssetsSnapshot before,
            LocalWeiyangAdmissionPlan plan,LocalDungeonState run,LocalDungeonActorSpace actors)
        {
            write=transaction;LocalPreparedGameplayProof.Validate(transaction,account,before,plan.Character,plan.Assets);
            _=LocalWeiyangEntryRules.RequireCommitted(transaction.ProposedAccount,transaction.ProposedAssets,run);
            Success=new("LocalWeiyang",new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.Admitted,transaction.ProposedAccount,
                transaction.ProposedAssets,run,plan.Entry.Compass,true){ActorSpace=actors});
            failure=new("LocalWeiyang",new LocalWeiyangDungeonOutcome(LocalWeiyangDungeonStatus.PersistenceFailure,account,before,
                LocalDungeonState.Empty,Reason:"Weiyang entry commit rolled back"));
        }
        public CommandEffect? Commit(){try{write.Commit();return null;}catch(LocalEntryPersistenceException){Dispose();return failure;}}
        public void Dispose(){if(Interlocked.Exchange(ref disposed,1)==0)write.Dispose();}
    }
}
