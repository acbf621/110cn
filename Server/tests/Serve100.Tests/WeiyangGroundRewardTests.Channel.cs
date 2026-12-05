using System.Collections.Immutable;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WeiyangGroundRewardTests
{
    private sealed class ChannelTowns:ILocalTownRoutes
    {
        public bool IsRoom(ushort town,ushort area)=>false;
        public bool AllowsPosition(ushort town,ushort area,byte level,ushort x,ushort y)
            =>town is 1 or 125 or 126&&area<=2&&x<2000&&y<600;
        public bool AllowsTransition(LocalTownPoint from,LocalTownPoint to,byte level)=>true;
        public LocalTownPoint? RoomExit(ushort town,ushort area,byte level)=>null;
    }
    private sealed class PreviewStore(LocalAssetsSnapshot assets):ILocalAssetsStore
    {
        public int Writes;
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>Task.FromResult(assets);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
        {Writes++;throw new InvalidOperationException("Preview must not write");}
    }
    private sealed class ChannelNoDungeons:ILocalDungeonCatalog
    {
        public ImmutableArray<uint> Available(int gate,byte level)=>[];
        public LocalDungeonDefinition? Get(int gate,uint id,byte level)=>null;
    }
    private sealed class ChannelNoCharacters:ILocalCharacterTemplates
    {public LocalCharacterTemplate? Get(byte job)=>null;}
    private static async Task ChannelPreview()
    {
        var owner=Guid.NewGuid();var templates=new Templates();var dungeons=new Dungeon();
        var character=new LocalCharacter(1,0,"ChannelPreview",0,100,0,0,new(ImmutableDictionary<string,long>.Empty),1,0,100,200,5,0,new('A',64))
            {Gameplay=LocalGameplayProfile.Empty with {Initialized=true,Progression=LocalProgressionState.Empty with {Hp=100},
                Quests=LocalQuestState.Empty with {Cleared=ImmutableDictionary<ushort,byte>.Empty.Add(8718,1)}}};
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.Selected,[character],character);
        var compass=new LocalItemAsset(Guid.NewGuid(),templates.Get(501)!,1,48,0,
            new(0,0){WeiyangCompass=LocalWeiyangCompassPlanner.Generate(dungeons,501,_=>0).State},ImmutableArray.Create(new byte[119]),[]);
        var assets=new LocalAssetsSnapshot(owner,1,1,0,[]){Items=[compass]};
        var store=new PreviewStore(assets);var executor=new LocalWeiyangEntryExecutor(store,new ChannelTowns(),dungeons,new Runtime(),new Odd(),templates,new FoundationExecutor(),true);
        var channel=new LocalChannelState(LocalChannelKind.SpecialLobby,true,new(126,2,600,300,5)){SpecialChannelId=69};
        var body=ImmutableArray.Create(new byte[18]);
        async Task<LocalWeiyangDungeonOutcome> Preview(LocalChannelState value,LocalDungeonState? run=null,LocalTownRecovery? recovery=null,sbyte operation=0)
        {
            var states=ImmutableDictionary<Type,IModuleState>.Empty.Add(typeof(LocalAccountSnapshot),account).Add(typeof(LocalAssetsSnapshot),assets)
                .Add(typeof(LocalChannelState),value).Add(typeof(LocalDungeonState),run??LocalDungeonState.Empty);
            if(recovery is not null)states=states.Add(typeof(LocalTownRecovery),recovery);
            var result=await executor.ExecuteAsync(new LocalWeiyangDungeonCommand(1,operation,0,body.SetItem(13,(byte)operation)),new(owner,new(true,0,null,states)),default);
            Check.True(result.Prepared is null);return (LocalWeiyangDungeonOutcome)result.Outcome!;
        }
        var preview=await Preview(channel);
        Check.Equal(LocalWeiyangDungeonStatus.Previewed,preview.Result);
        Check.Equal(compass.InstanceId,preview.Compass!.InstanceId);Check.Equal(account,preview.Account);
        Check.Equal(new LocalTownPoint(1,0,100,200,5),LocalTownRules.Point(preview.Account.Selected!));
        Check.Equal(LocalEntryPhase.Selected,preview.Account.Phase);Check.Equal(0,store.Writes);
        var removed=await Preview(channel,operation:1);
        Check.Equal(LocalWeiyangDungeonStatus.Cancelled,removed.Result);Check.True(!removed.Apply);
        Check.True(LocalItemRules.SameAssets(assets,removed.Assets!));Check.Equal(0,store.Writes);
        // Confirmation op2 must reach admission qualification, not return Cancelled.
        var refused=await Preview(channel with {Ready=false},operation:2);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,refused.Result);Check.Equal(0,store.Writes);
        foreach(var invalid in new[]{channel with {Ready=false},channel with {SpecialChannelId=67},channel with {PendingPlacement=true},
            channel with {Position=channel.Position! with {Area=0}},channel with {Position=channel.Position! with {Area=1}},
            channel with {Position=channel.Position! with {Town=125}},channel with {Position=null}})
            Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await Preview(invalid)).Result);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await Preview(channel,
            new(owner,1,1,LocalDungeonPhase.Loading,246,[],null,0){RunId=Guid.NewGuid()})).Result);
        Check.Equal(LocalWeiyangDungeonStatus.Rejected,(await Preview(channel,recovery:
            new(owner,1,1,Guid.NewGuid()){WeiyangChannel=true})).Result);
    }
}
