using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class UniqueAvatarActionTests
{
    private sealed class Catalog:ILocalUniqueAvatarActionCatalog
    {
        public Dictionary<uint,LocalUniqueAvatarActionPart> Parts=Enumerable.Range(0,8).ToDictionary(i=>(uint)(100+i),
            i=>new LocalUniqueAvatarActionPart((uint)(100+i),new('A',64),5,1005,(byte)i));
        public LocalUniqueAvatarActionPart? Part(uint id)=>Parts.GetValueOrDefault(id);
    }
    private sealed class Towns:ILocalTownRoutes
    {
        public bool IsRoom(ushort t,ushort a)=>false;
        public bool AllowsPosition(ushort t,ushort a,byte l,ushort x,ushort y)=>true;
        public bool AllowsTransition(LocalTownPoint f,LocalTownPoint t,byte l)=>false;
        public LocalTownPoint? RoomExit(ushort t,ushort a,byte l)=>null;
    }
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Unique avatar action native20B opaque prefix and full140 profile retain all existing bytes",Wire);
        yield return("Unique avatar action eight exact worn parts owner expiry mixed sets and cancellation",Rules);
        yield return("Unique avatar action real TCP absolute state replay no writes send failure and cold owner",Tcp);
    }
    public static IEnumerable<(string,Func<Task>)> FullCases()
    {yield return("Actual PVF beast and angel avatar action parts retain native type set hash and clone rejection",Actual);}
    private static byte[] Request(byte action)
    {var body=Enumerable.Repeat((byte)0xAB,20).ToArray();BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(16),action);return body;}
    private static Task Wire()
    {
        foreach(byte action in new byte[]{1,2,3,4})Check.Equal(action,LocalUniqueAvatarActionPackets.Read(Request(action)));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarActionPackets.Read(Request(0)));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarActionPackets.Read(Request(5)));
        Check.Throws<ProtocolException>(()=>LocalUniqueAvatarActionPackets.Read(new byte[19]));
        Check.Bytes([0,19,0],LocalUniqueAvatarActionPackets.Rejected());
        var c=new LocalCharacterView(7,"Actor",0,1,0,0,new byte[92],false);var legacy=LocalEntryPackets.Mode0(c);
        Check.Equal((byte)7,legacy[^20]);
        foreach(byte kind in new byte[]{5,19})foreach(byte action in new byte[]{1,2,3})
        {
            var next=LocalEntryPackets.Mode0(c with {UniqueAvatarAction=new(action,kind)},true);
            Check.Equal((byte)7,next[^20]);
            Check.Equal(legacy.Length+69,next.Length);Check.Bytes(legacy[..76],next[..76]);
            Check.Equal(action,next[5+131]);Check.Equal(kind,next[5+132]);Check.Bytes(legacy[76..],next[145..]);
        }
        Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode0(c with {UniqueAvatarAction=new(2,5)}));
        var normal=LocalEntryPackets.Mode0(c,true);Check.Equal((byte)1,normal[136]);Check.Equal((byte)0,normal[137]);
        return Task.CompletedTask;
    }
    private static async Task<(QuestCinematicTests.Fixture,Catalog)> Create()
    {
        var f=await QuestCinematicTests.Fixture.Create("unique-avatar-action");var catalog=new Catalog();
        var grants=Enumerable.Range(0,8).Select(i=>LocalGiftSpecialRewards.Avatar(new(
            SpecialAssetsTests.Template(LocalSpecialItemKind.Avatar,(ushort)i,(uint)(100+i)),
            new Dictionary<byte,ushort>{{0,ushort.MaxValue}}.ToImmutableDictionary()){Model=3},0,DateTimeOffset.UtcNow,1234567)).ToImmutableArray();
        await f.Save(f.Account.Selected! with {Gameplay=LocalSpecialAssetsRules.PlanGrant(f.Account.Selected.Gameplay,grants)});
        var c=f.Account.Selected!;
        await f.Save(c with {Gameplay=c.Gameplay with {SpecialAssets=c.Gameplay.SpecialAssets with
            {Items=c.Gameplay.SpecialAssets.Items.Select(x=>x with {Location=3,Slot=x.Template.WornSlot}).ToImmutableArray()}}});
        return(f,catalog);
    }
    private static async Task Rules()
    {
        var(f,c)=await Create();long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var state=LocalUniqueAvatarActionRules.Plan(f.Account,2,c,now);Check.True(state.Current(f.Account,now));
        Check.True(!state.Current(f.Account with {Epoch=f.Account.Epoch+1},now));
        var selected=f.Account.Selected!;var first=selected.Gameplay.SpecialAssets.Items[0];
        LocalAccountSnapshot Alter(LocalSpecialAsset row)=>f.Account with {Selected=selected with {Gameplay=selected.Gameplay with
            {SpecialAssets=selected.Gameplay.SpecialAssets with {Items=selected.Gameplay.SpecialAssets.Items.SetItem(0,row)}}}};
        foreach(var row in new[]{first with {Location=1},first with {InstanceId=Guid.Empty},first with {Attributes=first.Attributes with {ExpiresAt=now}},
            first with {Template=first.Template with {ResourceHash=new('B',64)}}})
        {
            Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarActionRules.Plan(Alter(row),2,c,now));Check.True(!state.Current(Alter(row),now));
        }
        c.Parts[100]=c.Parts[100] with {Kind=19,Set=1014};
        Check.Throws<InvalidDataException>(()=>LocalUniqueAvatarActionRules.Plan(f.Account,3,c,now));
        Check.Equal((byte)1,LocalUniqueAvatarActionRules.Plan(Alter(first with {Location=1}),4,c,now).Action);
        Check.Equal((byte)1,LocalUniqueAvatarActionRules.Plan(f.Account,1,c,now).Action);
    }
    private sealed record Boot(QuestCinematicTests.Fixture Fixture):IModuleOutcome
    {public string Status=>"UniqueActionBoot";public ImmutableArray<IModuleState> StateChanges=>[Fixture.Account,Fixture.Assets,new LocalChannelState(LocalChannelKind.Town)];}
    private sealed class Bootstrap(QuestCinematicTests.Fixture f,ICommandExecutor inner):ICommandExecutor
    {public ValueTask<CommandEffect> ExecuteAsync(SessionCommand c,CommandContext context,CancellationToken token)=>c is ObserveFrameCommand {Name:"UniqueActionBoot"}
        ?ValueTask.FromResult(new CommandEffect("UniqueActionBoot",new Boot(f))):inner.ExecuteAsync(c,context,token);}
    private static async Task Tcp()
    {
        var(f,c)=await Create();await using var owner=new GameSession(8,new Bootstrap(f,new LocalUniqueAvatarActionExecutor(f.Store,c,new Towns(),new FoundationExecutor())));
        await f.Reconnect(owner.Id);await owner.SubmitAsync(new ObserveFrameCommand("UniqueActionBoot"));string facts=f.Facts();
        // A write would fail: all accepted cosmetic actions must stay read-only.
        f.Sql("CREATE TRIGGER no_action_write BEFORE UPDATE ON local_entry_characters BEGIN SELECT RAISE(ABORT,'cosmetic write'); END;");
        var registry=new RouteRegistry(LocalUniqueAvatarActionModule.Routes(_=>{}));
        await using var server=new TcpServer(new(){ChannelPort=0,GamePort=0},registry,new MemorySink(),NullLogger.Instance,()=>owner,
            nativeChannelInformation:true,nativeTownProfile140:true);
        await server.StartAsync();using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var socket=new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);using var cancel=deadline.Token.Register(socket.Dispose);
        await socket.ConnectAsync(IPAddress.Loopback,server.GamePort,deadline.Token);
        ushort sequence=90;
        foreach(byte action in new byte[]{2,2,3,1,3,4})
        {
            await LocalEntryTests.Send(socket,1786,Request(action),sequence);
            var body=(await LocalEntryTests.ReadExpected(socket,0,2,sequence++)).Body;
            Check.Equal(action is 1 or 4?(byte)1:action,body[136]);Check.Equal(action is 1 or 4?(byte)0:(byte)5,body[137]);
            Check.Equal((byte)19,body[4]);Check.Equal(facts,f.Facts());
        }
        var handler=LocalUniqueAvatarActionModule.Routes(_=>{}).Single().Value;
        var context=new RouteContext(owner,(_,_)=>throw new IOException("synthetic send failure"),(_,_)=>ValueTask.CompletedTask){NativeTownProfile140=true};
        var packet=PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,1786,99,Request(2)),TransportKind.Game,PacketDirection.ClientToServer);
        await Check.ThrowsAsync<IOException>(async()=>await handler.HandleAsync(packet,context,default));
        Check.Equal((byte)2,owner.Snapshot.Get<LocalUniqueAvatarActionState>()!.Action);Check.Equal(facts,f.Facts());
        WirePacket? rejected=null;
        await handler.HandleAsync(packet,context with {NativeTownProfile140=false,SendAsync=(raw,_)=>
            {rejected=PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient);return ValueTask.CompletedTask;}},default);
        Check.Equal((ushort)1786,rejected!.Opcode);Check.Bytes([0,19,0],rejected.Body);
        Check.Equal((byte)2,owner.Snapshot.Get<LocalUniqueAvatarActionState>()!.Action);Check.Equal(facts,f.Facts());
        var old=owner.Snapshot.Get<LocalUniqueAvatarActionState>()!;await server.StopAsync();
        f.Sql("DROP TRIGGER no_action_write;");
        await f.Reconnect(Guid.NewGuid());Check.True(!old.Current(f.Account,DateTimeOffset.UtcNow.ToUnixTimeSeconds()));Check.Equal(facts,f.Facts());
    }
    private static Task Actual()
    {
        using var provider=new PvfResourceProvider(Path.Combine(Program.ExternalFixtures,"Script.pvf"),Path.Combine(Program.ExternalFixtures,"Client100Profile.json"));
        var catalog=new LocalUniqueAvatarActionCatalog(provider);
        uint[][] sets=[[405550179,405560107,405570076,405500143,405510116,405540115,405520097,405530088],
            [405550209,405560135,405570097,405500174,405510145,405540147,405520129,405530113]];
        for(int i=0;i<sets.Length;i++)
        {
            catalog.Prepare(sets[i]);
            for(byte slot=0;slot<8;slot++){var p=catalog.Part(sets[i][slot])!;Check.Equal(slot,p.Slot);Check.Equal(i==0?(byte)5:(byte)19,p.Kind);Check.Equal(i==0?1005:1014,p.Set);Check.Equal(64,p.Hash.Length);}
        }
        catalog.Prepare([405550180]);Check.True(catalog.Part(405550180) is null);return Task.CompletedTask;
    }
}
