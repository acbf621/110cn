using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class PetEvolutionPersistenceTests
{
    private const uint Stone=490708637, Input=400990573, Output=400990575;

    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Item transformation native C874 TCP SQLite rejection rollback replay result slot and cold restore",()=>NativeFlow(false));
        yield return("Item transformation native C874 shared scene refuses without disconnect or asset change",()=>NativeFlow(false,true));
        yield return("Pet evolution C507 SQLite rolls back atomically and refreshes worn pet on replay",()=>Flow(false));
        yield return("Pet evolution native C874 SQLite rollback replay and bag projection",()=>Flow(false,true));
        yield return("Item transformation registers native C874 instead of leaving the client pending",()=>
        {
            Check.True(LocalPetEvolutionModule.Routes([],Catalog()).Any(route=>route.Key.Opcode==874));
            var frame=LocalItemTransformationPackets.Read(Convert.FromHexString("00090077DBF9056F00"));
            Check.Equal(new LocalItemTransformationDto(0,9,100260727,111),frame);
            Check.Bytes([1,0,0,9,0],LocalItemTransformationPackets.Succeeded(0,9));
            Check.Bytes([0,22,0],LocalItemTransformationPackets.Rejected());
            return Task.CompletedTask;
        });
        yield return("Item transformation native C874 falls back to authoritative store when session snapshot is missing or stale",MissingOrStaleSessionSnapshotFallback);
    }

    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        yield return("Item transformation native C874 TCP MySQL rejection rollback replay result slot and cold restore",()=>NativeFlow(true));
        yield return("Pet evolution C507 MySQL rolls back stone and pet together and survives reconnect",()=>Flow(true));
        yield return("Pet evolution native C874 MySQL rollback replay and bag projection",()=>Flow(true,true));
    }

    private static LocalPetEvolutionCatalog Catalog()
    {
        const string input="[name]\n`Before`\n[equipment type]\n`[creature]` 0\n[sub type]\n0\n[attach type]\n`[account]`\n";
        const string stone="""
            [name]
            `Evolution stone`
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [stackable type]
            `[waste]` 0
            [action type]
            `[item change]`
            [/action type]
            [transformation input]
            1 400990573
            [/transformation input]
            [transformation output]
            1 400990575 1000
            [/transformation output]
            """;
        var catalog=new LocalPetEvolutionCatalog(new CommerceResourceTexts(new Dictionary<string,string>
        {
            ["stone.stk"]=stone,["before.equ"]=input,["after.equ"]=input.Replace("Before","After",StringComparison.Ordinal)
        },new Dictionary<string,IReadOnlyDictionary<long,string>>
        {
            ["stackable"]=new Dictionary<long,string>{{Stone,"stone.stk"}},
            ["equipment"]=new Dictionary<long,string>{{Input,"before.equ"},{Output,"after.equ"}}
        }));
        catalog.Prepare(Stone,Input);
        return catalog;
    }

    private static async Task Flow(bool mysql,bool native=false)
    {
        ushort opcode=native?(ushort)874:(ushort)507;
        var catalog=Catalog();
        var bootstrap=new Bootstrap(catalog);
        await using var owner=new GameSession(8,bootstrap);
        await using var fixture=mysql?await QuestCinematicTests.Fixture.CreateMySql(owner.Id)
            :await QuestCinematicTests.Fixture.Create("pet-evolution-persistence",owner.Id);
        bootstrap.Fixture=fixture;
        var target=catalog.GetTarget(Input)!;
        var character=fixture.Account.Selected!;
        var initial=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
            [LocalGiftSpecialRewards.Pet(target.Template,DateTimeOffset.UtcNow,target.Name)]);
        await fixture.Save(character with {Gameplay=initial});
        character=fixture.Account.Selected!;
        var worn=character.Gameplay.SpecialAssets.Items.Single();
        byte targetList=native?(byte)7:(byte)3;ushort targetSlot=native?(ushort)0:(ushort)26;
        worn=worn with {Location=targetList,Slot=targetSlot};
        await fixture.Save(character with {Gameplay=character.Gameplay with
        {SpecialAssets=character.Gameplay.SpecialAssets with {Items=[worn]}}});

        var grant=LocalGiftBoxRules.Grant(catalog.GetEvolution(Stone)!.Source,2,DateTimeOffset.UtcNow);
        var next=LocalAssetsRules.PlanGrant(fixture.Account,fixture.Assets,grant);
        using(var seed=await fixture.AssetsStore.PrepareGameplayChangeAsync(fixture.Account,fixture.Assets,fixture.Account.Selected!,next,default))
        {
            seed.Commit();
            fixture.Account=seed.ProposedAccount;
            fixture.Assets=seed.ProposedAssets;
        }
        var stack=fixture.Assets.Items.Single(x=>x.Template.TemplateId==Stone);
        var command=new LocalPetEvolutionCommand(12,stack.Slot,0,0,0,targetList,targetSlot);
        var plan=LocalPetEvolutionRules.Plan(fixture.Account,fixture.Assets,command,catalog,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        await Check.ThrowsAsync<InvalidDataException>(async()=>
        {
            using var forged=await fixture.AssetsStore.PreparePetEvolutionAsync(fixture.Account,fixture.Assets,
                plan with {Character=plan.Character with {Level=99}},default);
        });

        string originalFacts=await fixture.ReadFactsAsync();
        long revision=fixture.Assets.Revision;
        await owner.SubmitAsync(new ObserveFrameCommand("PetEvolutionBootstrap"));
        KeyValuePair<RouteKey,IFrameHandler> fallback=new(new(TransportKind.Game,PacketDirection.ClientToServer,1,507),new UnexpectedFallback());
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0,ReceiveQueueCapacity=8,SendQueueCapacity=8,SessionQueueCapacity=8},
            new RouteRegistry(LocalPetEvolutionModule.Routes([fallback],catalog)),new MemorySink(),NullLogger.Instance,()=>owner);
        await server.StartAsync(deadline.Token);
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp){NoDelay=true};
        using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);

        await LocalEntryTests.Send(socket,opcode,Request(7,159),10);
        await Rejection(10);
        await Unchanged();
        if(mysql)await fixture.ExecuteMySqlAsync("CREATE TRIGGER reject_evolution BEFORE UPDATE ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='evolution rollback'");
        else fixture.Sql("CREATE TRIGGER reject_evolution BEFORE UPDATE ON local_item_assets BEGIN SELECT RAISE(ABORT,'evolution rollback'); END;");
        try
        {
            await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),11);
            await Rejection(11);
            await Unchanged();
        }
        finally
        {
            if(mysql)await fixture.ExecuteMySqlAsync("DROP TRIGGER reject_evolution");
            else fixture.Sql("DROP TRIGGER reject_evolution;");
        }

        await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),12);
        await Success(true);
        var assets=owner.Snapshot.Get<LocalAssetsSnapshot>()!;
        Check.Equal(revision+1,assets.Revision);
        Check.Equal(1u,assets.Items.Single(x=>x.InstanceId==stack.InstanceId).Count);
        var evolved=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!.Gameplay.SpecialAssets.Items.Single();
        Check.Equal(Output,evolved.Template.TemplateId);
        Check.Equal(worn.InstanceId,evolved.InstanceId);
        Check.Equal(worn.Pet! with {Name="After",Level=1,Exp=0},evolved.Pet);
        string committedFacts=await fixture.ReadFactsAsync();

        await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),12);
        await Success(false);
        Check.Equal(committedFacts,await fixture.ReadFactsAsync());
        Check.Equal(revision+1,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);

        await LocalEntryTests.Send(socket,opcode,Request(targetList,targetSlot),13);
        await Rejection(13);
        Check.Equal(committedFacts,await fixture.ReadFactsAsync());
        await server.StopAsync();
        await fixture.Reconnect(Guid.NewGuid());
        Check.True(LocalSpecialAssetsRules.Same(evolved,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Single()));
        Check.Equal(1u,fixture.Assets.Items.Single(x=>x.InstanceId==stack.InstanceId).Count);

        byte[] Request(uint list,uint slot)=>native?new PacketWriter(9).U8((byte)list).U16((ushort)slot).U32(Input).U16(stack.Slot).Bytes():new PacketWriter(19).U16(stack.Slot).U8(0).U32(0).U32(0).U32(list).U32(slot).Bytes();
        byte[] Ack(bool success)=>success?[1,(byte)stack.Slot,(byte)(stack.Slot>>8),0,0,0,0,0]
            :[0,0,0,(byte)stack.Slot,(byte)(stack.Slot>>8),0,0,0,0,0];
        async Task Rejection(ushort sequence)
        {
            Check.Bytes(native?[0,22,0]:Ack(false),(await LocalEntryTests.ReadExpected(socket,1,opcode,sequence)).Body);
            if(!native)await LocalEntryTests.ReadExpected(socket,0,LocalServerNoticePackets.Opcode,sequence);
        }
        async Task Unchanged()
        {
            Check.Equal(originalFacts,await fixture.ReadFactsAsync());
            Check.True(LocalItemRules.SameAssets(fixture.Assets,await fixture.AssetsStore.ReadAssetsAsync(fixture.Account,default)));
            Check.Equal(revision,owner.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);
        }
        async Task Success(bool first)
        {
            if(!native)Check.Bytes(Ack(first),(await LocalEntryTests.ReadExpected(socket,1,opcode,12)).Body);
            await Projection();
            if(native)Check.Bytes([1,0,targetList,(byte)targetSlot,0],(await LocalEntryTests.ReadExpected(socket,1,opcode,12)).Body);
        }
        async Task Projection()
        {
            Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,13,12)).Body[0]);
            if(!native)Check.Equal((byte)1,(await LocalEntryTests.ReadExpected(socket,0,2,12)).Body[0]);
            Check.Equal((byte)7,(await LocalEntryTests.ReadExpected(socket,0,13,12)).Body[0]);
            var current=owner.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            if(!native)Check.Bytes(LocalSpecialAssetsModule.PetWornPacket(current),(await LocalEntryTests.ReadExpected(socket,0,14,12)).Body);
            var details=(await LocalEntryTests.ReadExpected(socket,0,105,12)).Body;
            Check.True(details.AsSpan().IndexOf("After"u8)>=0);
            if(!native)Check.Equal((byte)0,(await LocalEntryTests.ReadExpected(socket,0,2,12)).Body[0]);
        }
    }

    private sealed record InitialState(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,bool SharedProjection=false):IModuleOutcome
    {
        public string Status=>"SyntheticOnly";
        public ImmutableArray<IModuleState> StateChanges=>SharedProjection
            ?[Account,Assets,new LocalDungeonState(Account.OwnerGuid,Account.Epoch,Account.Selected!.Id,LocalDungeonPhase.Selecting,1,[],null,0)
                {SharedPartyGeneration=Guid.NewGuid()}]:[Account,Assets];
    }

    private sealed class Bootstrap(LocalPetEvolutionCatalog catalog):ICommandExecutor
    {
        public QuestCinematicTests.Fixture Fixture {get;set;}=null!;
        public bool SharedProjection {get;init;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"PetEvolutionBootstrap"}
                ?ValueTask.FromResult(new CommandEffect("PetEvolutionBootstrap",new InitialState(Fixture.Account,Fixture.Assets,SharedProjection)))
                :new LocalPartyDungeonGuardExecutor(new LocalPetEvolutionExecutor(Fixture.AssetsStore,catalog,new FoundationExecutor())).ExecuteAsync(command,context,token);
    }

    private sealed class UnexpectedFallback:IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
            =>throw new InvalidOperationException("Pet evolution escaped its C507 route");
    }
    private sealed record AccountOnlyBoot(LocalAccountSnapshot Account,LocalAssetsSnapshot? StaleAssets):IModuleOutcome
    {
        public string Status=>"AccountOnlyBoot";
        public ImmutableArray<IModuleState> StateChanges=>StaleAssets is null?[Account]:[Account,StaleAssets];
    }
    private sealed class AccountOnlyBootstrap(LocalPetEvolutionCatalog catalog,QuestCinematicTests.Fixture f):ICommandExecutor
    {
        public LocalAssetsSnapshot? Stale {get;set;}
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
            =>command is ObserveFrameCommand {Name:"AccountOnlyBoot"}
                ?ValueTask.FromResult(new CommandEffect("AccountOnlyBoot",new AccountOnlyBoot(f.Account,Stale)))
                :new LocalPetEvolutionExecutor(f.AssetsStore,catalog,new FoundationExecutor()).ExecuteAsync(command,context,token);
    }
    private static async Task MissingOrStaleSessionSnapshotFallback()
    {
        foreach(bool staleSnapshot in new[]{false,true})
        {
            var catalog=Catalog();
            await using var f=await QuestCinematicTests.Fixture.Create("pet-evo-fallback-"+staleSnapshot);
            var target=catalog.GetTarget(Input)!;
            var character=f.Account.Selected!;
            var initial=LocalSpecialAssetsRules.PlanGrant(character.Gameplay,
                [LocalGiftSpecialRewards.Pet(target.Template,DateTimeOffset.UtcNow,target.Name)]);
            await f.Save(character with {Gameplay=initial});
            var grant=LocalGiftBoxRules.Grant(catalog.GetEvolution(Stone)!.Source,1,DateTimeOffset.UtcNow);
            var next=LocalAssetsRules.PlanGrant(f.Account,f.Assets,grant);
            using(var write=await f.AssetsStore.PrepareGameplayChangeAsync(f.Account,f.Assets,f.Account.Selected!,next,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var stoneRow=f.Assets.Items.Single(x=>x.Template.TemplateId==Stone);
            var bootstrap=new AccountOnlyBootstrap(catalog,f);
            await using var liveSession=new GameSession(8,bootstrap);
            await f.Reconnect(liveSession.Id);
            if(staleSnapshot)bootstrap.Stale=f.Assets with {Items=[]};
            await liveSession.SubmitAsync(new ObserveFrameCommand("AccountOnlyBoot"));
            var handler=LocalPetEvolutionModule.Routes([],catalog,f.AssetsStore).Single(r=>r.Key.Opcode==874).Value;
            var frames=new List<WirePacket>();
            var ctx=new RouteContext(liveSession,(raw,_)=>{frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);
            byte[] body=new PacketWriter(9).U8(7).U16(0).U32(Input).U16(stoneRow.Slot).Bytes();
            var result=await handler.HandleAsync(new(TransportKind.Game,PacketDirection.ClientToServer,1,874,77,false,body,[]),ctx,default);
            Check.Equal("LocalItemTransformationUsed",result.Outcome);
            Check.Bytes([1,0,7,0,0],frames.Last().Body);
            var updated=liveSession.Snapshot.Get<LocalAccountSnapshot>()!.Selected!;
            Check.Equal(Output,updated.Gameplay.SpecialAssets.Items.Single().Template.TemplateId);
        }
    }
}
