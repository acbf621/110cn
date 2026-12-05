using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAuraEmblemMoveModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(Action<uint,uint,ImmutableArray<uint>> prepare)
    {yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1647),LocalSessionProjectionGate.Serialize(new Handler(prepare)));}
    private sealed class Handler(Action<uint,uint,ImmutableArray<uint>> prepare):IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAuraEmblemMovePackets.Read(packet.Body);
            try
            {
                var account=context.Session.Snapshot.Get<LocalAccountSnapshot>()??throw new InvalidDataException("Aura transfer has no account");
                var c=account.Selected??throw new InvalidDataException("Aura transfer has no selected character");
                var source=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==dto.SourceSlot)
                    ??throw new InvalidDataException("Aura transfer material is absent");
                var destination=c.Gameplay.SpecialAssets.Items.SingleOrDefault(x=>x.Location==1&&x.Slot==dto.DestinationSlot)
                    ??throw new InvalidDataException("Aura transfer destination is absent");
                var emblems=LocalAuraEmblemMoveRules.Emblems(source,destination);
                await Task.Run(()=>prepare(source.Template.TemplateId,destination.Template.TemplateId,emblems),token);
            }
            catch(InvalidDataException ex)
            {
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1647,packet.Sequence,LocalAuraEmblemMovePackets.Rejected()),token);
                await context.RecordResultAsync("LocalAuraEmblemMoveRejected",ex.Message);return new("LocalAuraEmblemMoveRejected",ex.Message);
            }
            var result=await context.Session.SubmitAsync(new LocalAuraEmblemMoveCommand(packet.Sequence,dto.CouponSlot,dto.CouponReference,dto.SourceSlot,dto.SourceReference,
                dto.DestinationSlot,dto.DestinationReference),token);
            var outcome=result.Outcome as LocalAuraEmblemMoveOutcome??throw new ProtocolException("Aura transfer owner omitted its result");
            if(outcome.Result==LocalAuraEmblemMoveStatus.LeaseLost)throw new ProtocolException("Aura transfer account owner is retired");
            if(outcome.Result==LocalAuraEmblemMoveStatus.Used)
            {
                var assets=outcome.Assets??throw new ProtocolException("Aura transfer omitted its committed inventory");
                var character=outcome.Account.Selected??throw new ProtocolException("Aura transfer omitted its committed character");
                LocalAssetsRules.Validate(assets,outcome.Account);
                // Refresh the native avatar objects before opening the success dialog.
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,
                    LocalSpecialAssetsPackets.AvatarBag(character.Gameplay.SpecialAssets.Items.Where(x=>x.Location==1).Select(LocalSpecialAssetsModule.ItemView).ToArray(),
                        character.Gameplay.SpecialAssets.AvatarExpansion)),token);
                await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,13,packet.Sequence,LocalAssetsModule.BagPacket(assets)),token);
            }
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1647,packet.Sequence,
                outcome.Result==LocalAuraEmblemMoveStatus.Used?LocalAuraEmblemMovePackets.Accepted():LocalAuraEmblemMovePackets.Rejected()),token);
            await context.RecordResultAsync("LocalAuraEmblemMove"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.CouponSlot,dto.SourceSlot,dto.DestinationSlot,outcome.Reason,Revision=outcome.Assets?.Revision,ClientUI="NOT_OBSERVED"}));
            return new("LocalAuraEmblemMove"+outcome.Result,outcome.Reason);
        }
    }
}
