using Serve100.Game;

namespace Serve100.Tests;

internal static class LocalPartyDungeonPersonalActionsTests
{
    // Called from real ordinary, guild, Exile and Purgatory admission fixtures.
    public static async Task Verify(GameSession session)
    {
        var snapshot=session.Snapshot;var run=snapshot.Get<LocalDungeonState>()!;
        Check.True(run.SharedPartyGeneration!=Guid.Empty&&run.Phase==LocalDungeonPhase.Ready);
        var probe=new Probe();var guard=new LocalPartyDungeonGuardExecutor(probe);
        SessionCommand[] commands=[new LocalSkillMaterialConsumeCommand(1,0,0,1,[new(2,367,3037,1)]),
            new LocalEquipmentMaterialConsumeCommand(2,0,0,0,[new(3,367,3037,1)]),
            new LocalPotionUseCommand(3,65,0,0,100),new LocalSpecialAssetsReadCommand(),new LocalEquipmentDurabilityCommand(4,12),
            new LocalAssetsMoveCommand(new(5,0,9,20,1,0,10,0,0,uint.MaxValue,0,0)),
            new LocalInventoryDiscardCommand(6,0,0,0,[new(1,9,20,1)])];
        foreach(var command in commands)
            Check.Equal("PersonalOwnerReached",(await guard.ExecuteAsync(command,new(session.Id,snapshot),default)).Name);
        Check.Equal(commands.Length,probe.Calls);
        var channel=snapshot.Get<LocalChannelState>()!;
        var stale=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalDungeonState),run with {Owner=Guid.NewGuid()})};
        var wrongChannel=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalChannelState),
            channel with {Kind=channel.Kind==LocalChannelKind.Town?LocalChannelKind.SpecialLobby:LocalChannelKind.Town})};
        foreach(var invalid in new[]{stale,wrongChannel})
            foreach(var command in commands)
            {
                var effect=await guard.ExecuteAsync(command,new(session.Id,invalid),default);
                Check.Equal("Rejected",effect.Outcome!.Status);Check.True(effect.Prepared is null&&effect.Outcome.StateChanges.IsEmpty);
            }
        Check.Equal(commands.Length,probe.Calls);
        LocalDungeonState? missingProof=run.GuildParty is not null?run with {GuildParty=null}
            :run.ExileEntry is not null?run with {ExileEntry=null}:run.BlackPurgatoryEntry is not null?run with {BlackPurgatoryEntry=null}:null;
        if(missingProof is not null)
            foreach(var command in commands)
            {
                var invalid=snapshot with {Modules=snapshot.Modules!.SetItem(typeof(LocalDungeonState),missingProof)};
                Check.Equal("Rejected",(await guard.ExecuteAsync(command,new(session.Id,invalid),default)).Outcome!.Status);
            }
        Check.Equal(commands.Length,probe.Calls);
        foreach(var command in new SessionCommand[]{new LocalDungeonMoveCommand(1,0),new LocalDungeonDeathCommand(402,1,[]),new LocalDungeonFreeCardCommand()})
            Check.Equal("Rejected",(await guard.ExecuteAsync(command,new(session.Id,snapshot),default)).Outcome!.Status);
        Check.Equal(commands.Length,probe.Calls);Check.True(ReferenceEquals(run,session.Snapshot.Get<LocalDungeonState>()));
    }
    private sealed class Probe:ICommandExecutor
    {
        public int Calls {get;private set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {Calls++;return ValueTask.FromResult(new CommandEffect("PersonalOwnerReached"));}
    }
}
