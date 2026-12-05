using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class LocalAncientHeroLuckyBoxHostTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Ancient hero lucky box host committed inventories precede result and failure has notice",Opening);
        yield return("Ancient hero lucky box window C1831 immediately projects the authoritative gauge",WindowGauge);
        yield return("Ancient hero lucky box does not send gauge on town heartbeat and still refreshes when opened",FinishAndHeartbeat);
        yield return("Ancient hero lucky box window drops a queued gauge for a retired selection",WindowSelectionFence);
    }
    private sealed record Seed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState? Run=null):SessionCommand;
    private sealed record Boot(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets,LocalDungeonState? Run):IModuleOutcome
    {public string Status=>"Boot";public ImmutableArray<IModuleState> StateChanges=>Run is null?[Account,Assets]:[Account,Assets,Run];}
    private sealed class Executor:ICommandExecutor
    {
        public LocalAncientHeroLuckyBoxStatus Status=LocalAncientHeroLuckyBoxStatus.Opened;
        public string? Reason;
        public int Opens,Reads;
        public LocalAssetsSnapshot? StoredAssets;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is Seed seed)return ValueTask.FromResult(new CommandEffect("Seed",new Boot(seed.Account,seed.Assets,seed.Run)));
            var account=context.Snapshot.Get<LocalAccountSnapshot>()!;
            if(command is LocalAssetsReadCommand)
            {
                Reads++;
                return ValueTask.FromResult(new CommandEffect("LocalAssets",
                    new LocalAssetsOutcome(LocalAssetsStatus.Projected,account,StoredAssets!,Apply:true)));
            }
            if(command is LocalHeartbeatCommand)
                return ValueTask.FromResult(new CommandEffect("LocalEntry",new LocalEntryOutcome(LocalEntryStatus.Heartbeat,account)));
            if(command is not LocalAncientHeroLuckyBoxOpenCommand)throw new InvalidOperationException("Unexpected host command");
            Opens++;
            return ValueTask.FromResult(new CommandEffect("LocalAncientHeroLuckyBox",new LocalAncientHeroLuckyBoxOutcome(Status,
                account,context.Snapshot.Get<LocalAssetsSnapshot>(),[new(1,1,490709560,2,0,0)],Reason)));
        }
    }
    private static WirePacket Packet(ushort opcode,byte[] body)=>PacketCodec.Decode(
        PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,123,body),TransportKind.Game,PacketDirection.ClientToServer);
    private static RouteContext Context(GameSession owner,List<WirePacket> frames)=>new(owner,(raw,_)=>
    {frames.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},(_,_)=>ValueTask.CompletedTask);

    private static Seed TownSeed(Guid owner,uint gauge)
    {
        var template=new LocalEntryTests.SyntheticTemplates().Get(0)!;
        var character=new LocalCharacter(1,0,"Cinema",0,22,1,1,template.Stats,38,1,200,240,5,0,template.SourceHash);
        var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
        return new(account,new(owner,account.Epoch,character.Id,character.Revision,[]){TreasureGauge=gauge});
    }

    private static async Task Opening()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        await owner.SubmitAsync(TownSeed(owner.Id,990));
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(x=>x.Key.Opcode==1829).Value;
        var request=Packet(1829,Convert.FromHexString("8819D1840000000060C9DC6900006600A79C3F1D00000000"));
        await handler.HandleAsync(request,context,default);
        Check.True(frames.Select(x=>(x.Class,x.Opcode)).SequenceEqual(new (byte,ushort)[]{(0,13),(0,13),(1,1829),(0,1987)}));
        Check.Equal(194,frames[2].Body.Length);Check.Equal((byte)1,frames[2].Body[0]);Check.Bytes([222,3,0,0],frames[3].Body);
        foreach(var (status,reason,text) in new[]{
            (LocalAncientHeroLuckyBoxStatus.Rejected,"Asset destination category is full","物品栏对应分类空间不足，请整理背包后再开启。"),
            (LocalAncientHeroLuckyBoxStatus.PersistenceFailure,"prepare","保存失败，请稍后再试。"),
            (LocalAncientHeroLuckyBoxStatus.PersistenceFailure,"Commit rolled back","保存失败，本次开启已回滚。"),
            (LocalAncientHeroLuckyBoxStatus.Rejected,"untranslated","当前无法开启该箱子。")})
        {
            // Native error 210 is a security-mode popup, never an inventory-capacity error.
            executor.Status=status;executor.Reason=reason;frames.Clear();
            await handler.HandleAsync(request,context,default);
            Check.Bytes([0,0,0],frames.Single(x=>x.Class==1).Body);
            Check.Bytes(LocalServerNoticePackets.Announcement("圣者遗物箱开启失败："+text),frames.Single(x=>x.Opcode==488).Body);
        }
        executor.Status=LocalAncientHeroLuckyBoxStatus.Replay;executor.Reason=null;frames.Clear();
        await handler.HandleAsync(request,context,default);
        Check.True(frames.Select(x=>x.Opcode).SequenceEqual(new ushort[]{13,13,1829,1987}));
        Check.Bytes([0,0,0],frames.Single(x=>x.Class==1).Body);
        executor.Status=LocalAncientHeroLuckyBoxStatus.LeaseLost;frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(async()=>await handler.HandleAsync(request,context,default));Check.Equal(0,frames.Count);
    }

    private static async Task WindowGauge()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,730);await owner.SubmitAsync(seed);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(route=>route.Key.Opcode==1831).Value;
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var body=Convert.FromHexString("FEFFFFFFFFFFFFFFBF030F4501");
        async Task Window(byte[] prefix)=>await handler.HandleAsync(Packet(1831,prefix),context,default);
        await Window(body);await Window(Convert.FromHexString("10DA1400000000009EC5074501"));
        Check.Equal(2,frames.Count);
        foreach(var frame in frames)
        {
            Check.Equal((byte)0,frame.Class);Check.Equal((ushort)1987,frame.Opcode);
            Check.Equal((ushort)123,frame.Sequence);Check.Bytes([218,2,0,0],frame.Body);
        }
        Check.Equal(0,executor.Reads);Check.Equal(0,executor.Opens);
        Check.True(ReferenceEquals(seed.Assets,owner.Snapshot.Get<LocalAssetsSnapshot>()));
        frames.Clear();
        await Check.ThrowsAsync<ProtocolException>(()=>Window(body[..12]));
        await Check.ThrowsAsync<ProtocolException>(()=>Window(new byte[14]));
        Check.Equal(0,frames.Count);
        // The gauge belongs to the account. A current character revision alone is insufficient.
        var account=seed.Account with {AssetRevision=seed.Assets.AccountRevision+1};
        executor.StoredAssets=seed.Assets with {AccountRevision=account.AssetRevision,TreasureGauge=0};
        await owner.SubmitAsync(seed with {Account=account});
        await Window(body);
        Check.Equal(1,executor.Reads);Check.Bytes([0,0,0,0],frames.Single().Body);
        await owner.SubmitAsync(seed with {Account=account with {Phase=LocalEntryPhase.Selected}});
        frames.Clear();await Window(body);Check.Equal(0,frames.Count);Check.Equal(1,executor.Reads);Check.Equal(0,executor.Opens);
    }

    private static async Task WindowSelectionFence()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,730);await owner.SubmitAsync(seed);
        var handler=LocalAncientHeroLuckyBoxModule.Routes([]).Single(route=>route.Key.Opcode==1831).Value;
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        bool checkedAtSend=false;
        var delayed=context with {SendCompletedAsync=async (raw,guard,token)=>
        {
            Check.True(guard is not null&&guard());
            await owner.SubmitAsync(seed with {Account=seed.Account with {Phase=LocalEntryPhase.Selected}},token);
            Check.True(!guard!());
            checkedAtSend=true;
            throw new LocalPlayerProjectionStaleException();
        }};
        var result=await handler.HandleAsync(Packet(1831,new byte[13]),delayed,default);
        Check.True(checkedAtSend);
        Check.Equal("LocalAncientHeroLuckyBoxGaugeUnavailable",result.Outcome);
        Check.Equal(0,frames.Count);
        await owner.SubmitAsync(TownSeed(owner.Id,960));
        await handler.HandleAsync(Packet(1831,new byte[13]),context,default);
        Check.Bytes([192,3,0,0],frames.Single().Body);
    }

    private sealed class Ping:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1715,packet.Sequence,
                LocalEntryPackets.PingAccepted(123)),token);
            return new("LocalPing");
        }
    }
    private static async Task FinishAndHeartbeat()
    {
        var executor=new Executor();await using var owner=new GameSession(8,executor);
        var seed=TownSeed(owner.Id,730);await owner.SubmitAsync(seed);
        var routes=LocalAncientHeroLuckyBoxModule.Routes([new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1715),new Ping())]).ToArray();
        var frames=new List<WirePacket>();var context=Context(owner,frames);
        var finish=routes.Single(x=>x.Key.Opcode==1830).Value;
        await finish.HandleAsync(Packet(1830,Enumerable.Repeat((byte)0xAA,13).ToArray()),context,default);
        Check.Equal(0,executor.Opens);Check.Equal(1,frames.Count);Check.Bytes([1],frames[0].Body);
        var ping=routes.Single(x=>x.Key.Opcode==1715).Value;frames.Clear();
        var window=routes.Single(x=>x.Key.Opcode==1831).Value;
        var run=new LocalDungeonState(owner.Id,seed.Account.Epoch,seed.Account.Selected!.Id,LocalDungeonPhase.Ready,1,[]);
        await owner.SubmitAsync(seed with {Run=run});
        await window.HandleAsync(Packet(1831,new byte[13]),context,default);
        Check.Equal(0,frames.Count);
        await ping.HandleAsync(Packet(1715,[]),context,default);
        Check.Equal((ushort)1715,frames.Single().Opcode);
        frames.Clear();
        await owner.SubmitAsync(seed with {Run=LocalDungeonState.Empty});
        for(int i=0;i<3;i++)await ping.HandleAsync(Packet(1715,[]),context,default);
        Check.True(frames.Select(frame=>frame.Opcode).SequenceEqual(new ushort[]{1715,1715,1715}));
        frames.Clear();
        await window.HandleAsync(Packet(1831,new byte[13]),context,default);
        Check.Equal((ushort)1987,frames.Single().Opcode);
        Check.Bytes([218,2,0,0],frames[0].Body);
        // A selected character has no openable town UI; don't project before town ready.
        await owner.SubmitAsync(seed with {Account=seed.Account with {Phase=LocalEntryPhase.Selected}});
        frames.Clear();await ping.HandleAsync(Packet(1715,[]),context,default);Check.Equal(1,frames.Count);Check.Equal(0,executor.Opens);
    }
}
