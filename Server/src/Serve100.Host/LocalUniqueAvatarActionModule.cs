using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalUniqueAvatarActionModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<IEnumerable<uint>> prepare)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1786),LocalSessionProjectionGate.Serialize(new Handler(prepare)));}
    public static LocalCharacterView Decorate(RouteContext context,LocalCharacterView view)
        =>Decorate(context.Session.Snapshot,context.NativeTownProfile140,view);
    public static LocalCharacterView Decorate(SessionSnapshot subject,bool nativeTownProfile140,LocalCharacterView view)
    {
        var account=subject.Get<LocalAccountSnapshot>();var state=subject.Get<LocalUniqueAvatarActionState>();
        var run=subject.Get<LocalDungeonState>();
        return nativeTownProfile140&&account is not null&&state is {Action:>1}&&state.Character==view.Id
            &&state.Current(account,DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            &&(run is null||!run.Current(account)||run.Phase is LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting)
            ?view with {UniqueAvatarAction=new(state.Action,state.Kind)}:view;
    }
    private sealed class Handler(Action<IEnumerable<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            byte action=LocalUniqueAvatarActionPackets.Read(packet.Body);LocalUniqueAvatarActionOutcome result;
            try
            {
                if(!context.NativeTownProfile140)throw new InvalidDataException("Unique avatar action requires matching native140 launcher/server profiles");
                var character=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected??throw new InvalidDataException("No selected avatar owner");
                if(action is 2 or 3)
                {
                    var ids=character.Gameplay.SpecialAssets.Items.Where(x=>x.Location==3&&x.Slot<8).Select(x=>x.Template.TemplateId).ToArray();
                    await Task.Run(()=>prepare(ids),token);
                }
                var effect=await context.Session.SubmitAsync(new LocalUniqueAvatarActionCommand(action),token);
                result=effect.Outcome as LocalUniqueAvatarActionOutcome??throw new ProtocolException("Unique avatar action omitted its owner outcome");
            }
            catch(InvalidDataException ex){result=new(null,ex.Message);}
            if(result.LeaseLost)throw new ProtocolException("Unique avatar action owner is retired");
            if(result.State is not null)
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()!;
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,2,packet.Sequence,
                    LocalActorProjection.Mode0(context,LocalEntryModule.View(account.Selected!))),token);
            }
            else await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1786,packet.Sequence,LocalUniqueAvatarActionPackets.Rejected()),token);
            await context.RecordResultAsync("LocalUniqueAvatarAction"+result.Status,result.Reason??"Native cosmetic state projected; ClientUI NOT_OBSERVED");
            return new("LocalUniqueAvatarAction"+result.Status,result.Reason);
        }
    }
}
