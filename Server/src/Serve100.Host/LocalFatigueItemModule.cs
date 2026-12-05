using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalFatigueItemModule
{
    internal static async ValueTask<LocalEntryOutcome> HeartbeatAsync(RouteContext context,ushort? character,CancellationToken token)
    {
        var effect=await context.Session.SubmitAsync(new LocalHeartbeatCommand{FatigueCharacter=character},token);
        return effect.Outcome is LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat} heartbeat
            ?heartbeat:throw new ProtocolException("Fatigue heartbeat could not confirm the current account");
    }

    internal static async ValueTask ProjectRefreshAsync(LocalEntryOutcome heartbeat,RouteContext context,ushort sequence,CancellationToken token)
    {
        if(heartbeat.RefreshedFatigueAssets is null)return;
        var character=heartbeat.State.Selected!;
        await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,36,sequence,
            LocalEntryPackets.Fatigue(LocalEntryModule.View(character))),token);
    }

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:507}
                ?new(route.Key,LocalItemActionModule.Register(route.Value,LocalItemActionOwner.FatigueItem,new Handler())):route;
    }
    private sealed class Handler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            // Action58 uses the same nineteen-byte source/action envelope.
            // Native039EA3D0 has no action58-specific success tail.
            var use=LocalItemActionModule.Request(context);
            if(use.List!=0)throw new ProtocolException("Fatigue item inventory selector is not an ordinary bag");
            var result=await context.Session.SubmitAsync(new LocalFatigueItemCommand(packet.Sequence,use.Slot,use.List,
                use.Reserved,use.Action,use.Argument0,use.Argument1),token);
            var outcome=result.Outcome as LocalFatigueItemOutcome??throw new ProtocolException("Fatigue item owner omitted its result");
            if(outcome.Result==LocalFatigueItemStatus.LeaseLost)throw new ProtocolException("Fatigue item account owner is retired");
            var bodies=new List<(byte Class,ushort Opcode,byte[] Body)>
                {(1,507,outcome.Result==LocalFatigueItemStatus.Used?LocalQuestTicketPackets.Accepted(use):LocalQuestTicketPackets.Rejected(use))};
            if(outcome.Result is LocalFatigueItemStatus.Used or LocalFatigueItemStatus.Replay)
            {
                if(outcome.Account.Selected is not {} character||outcome.Assets is not {} assets)
                    throw new ProtocolException("Fatigue item omitted its committed character or inventory");
                LocalAssetsRules.Validate(assets,outcome.Account);
                bodies.Add((0,36,LocalEntryPackets.Fatigue(LocalEntryModule.View(character))));
                bodies.Add((0,14,LocalAssetsModule.ConsumableSlotPacket(assets,use.Slot)));
            }
            // A successful ACK consumes the old native source; send authoritative
            // fatigue and replacement inventory afterwards. Replay never repeats
            // that success callback. Freeze every frame before the first send.
            var frames=bodies.Select(p=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,p.Class,p.Opcode,
                packet.Sequence,p.Body)).ToArray();
            foreach(var frame in frames)await context.SendAsync(frame,token);
            var reported=outcome.Account.Selected;
            if(outcome.RefreshDayOnRejection)
            {
                var refreshed=await HeartbeatAsync(context,reported!.Id,token);
                await ProjectRefreshAsync(refreshed,context,packet.Sequence,token);
                reported=refreshed.State.Selected;
            }
            await context.RecordResultAsync("LocalFatigueItem"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {use.Slot,outcome.Reason,Fatigue=reported?.Gameplay.Progression.Fatigue,
                    Revision=reported?.Revision,ClientUI="NOT_OBSERVED",
                    Diagnostic=outcome.Diagnostic is {} diagnostic?new
                        {diagnostic.ItemKeyId,diagnostic.Action,diagnostic.DefinitionPresent,Code=diagnostic.Code.ToString()}:null}));
            return new("LocalFatigueItem"+outcome.Result,outcome.Reason);
        }
    }
}
