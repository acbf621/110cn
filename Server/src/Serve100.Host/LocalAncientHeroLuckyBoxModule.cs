using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public static class LocalAncientHeroLuckyBoxModule
{
    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> inner)
    {
        foreach(var route in inner)
            yield return route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1829),LocalSessionProjectionGate.Serialize(new OpenHandler()));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1830),new FinishHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,1831),LocalSessionProjectionGate.Serialize(new WindowHandler()));
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,LocalAncientHeroLuckyBoxPackets.Client110OpenOpcode),LocalSessionProjectionGate.Serialize(new OpenHandler()));
    }

    private sealed class OpenHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            bool client110Open=packet.Opcode==LocalAncientHeroLuckyBoxPackets.Client110OpenOpcode;
            if(client110Open&&!context.Client110Bridge)
                throw new ProtocolException("C2039 Danjin lucky-box route is restricted to 110CN bridge sessions");
            var request=client110Open
                ?LocalAncientHeroLuckyBoxPackets.ReadClient110Open(packet.Body)
                :LocalAncientHeroLuckyBoxPackets.ReadOpen(packet.Body);
            var beforeAssets=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var effect=await context.Session.SubmitAsync(new LocalAncientHeroLuckyBoxOpenCommand(packet.Sequence,request.Mode,
                request.SourceSlot,request.SourceTemplateId,request.SelectedBoxIndex),token);
            var outcome=effect.Outcome as LocalAncientHeroLuckyBoxOutcome
                ??throw new ProtocolException("Ancient hero lucky-box owner omitted its outcome");
            if(outcome.Result==LocalAncientHeroLuckyBoxStatus.LeaseLost)
                throw new ProtocolException("Ancient hero lucky-box account owner is retired");
            var frames=new List<byte[]>();
            void Add(byte cls,ushort opcode,byte[] body)=>frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,opcode,packet.Sequence,body));
            if(outcome.Assets is {} assets)
            {
                // ACK1829 / ACK2039 reads the source count from inventory while updating the UI.
                // Publish committed inventories first; no local grant is inferred.
                if(context.Client110Bridge)
                {
                    foreach(var bagFrame in Client110AssetsSkillsModule.BuildOrdinaryBagChangePackets110(beforeAssets,assets))
                        Add(0,bagFrame.Opcode,bagFrame.Body);
                    var common=LocalItemRules.All(assets).Where(row=>row.Location==LocalItemRules.CommonInventoryLocation).Select(LocalAssetsModule.ItemView).ToArray();
                    if(common.Length>0)Add(0,13,Client110MallGiftPackets.PublicCargo188(common));
                    if(assets.Items.Any(row=>row.Location==7)&&outcome.Account.Selected is {} selected)
                    {
                        var petItems=selected.Gameplay.SpecialAssets.Items.Where(row=>row.Location==7).Select(LocalSpecialAssetsModule.ItemView).ToArray();
                        var petSupplies=assets.Items.Where(row=>row.Location==7&&row.Template.PetConsumable).Select(LocalAssetsModule.ItemView).ToArray();
                        Add(0,13,Client110MallGiftPackets.PetBag188(petItems,petSupplies));
                    }
                }
                else
                {
                    Add(0,13,LocalAssetsModule.BagPacket(assets));
                    Add(0,13,LocalAssetsModule.CommonInventoryPacket(assets));
                    if(assets.Items.Any(row=>row.Location==7))
                        Add(0,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets));
                }
            }
            bool opened=outcome.Result==LocalAncientHeroLuckyBoxStatus.Opened;
            var wireRewards=opened
                ?outcome.Results.Select(row=>new LocalAncientHeroLuckyBoxReward(
                    row.BoxType,row.ResultGrade,row.TemplateId,row.Count,row.LimitedTemplateId,row.LimitedCount)).ToArray()
                :[];
            if(client110Open)
            {
                Add(1,LocalAncientHeroLuckyBoxPackets.Client110OpenOpcode,
                    opened?LocalAncientHeroLuckyBoxPackets.Client110Opened(request.Mode,wireRewards)
                        :LocalAncientHeroLuckyBoxPackets.Rejected());
            }
            else
            {
                Add(1,1829,opened?LocalAncientHeroLuckyBoxPackets.Opened(request.Mode,request.SelectedBoxIndex,
                    checked((int)outcome.Assets!.TreasureGauge),wireRewards)
                    :LocalAncientHeroLuckyBoxPackets.Rejected());
                if(outcome.Assets is {} projected)
                    Add(0,1987,LocalAncientHeroLuckyBoxPackets.TreasureGauge(checked((int)projected.TreasureGauge)));
            }
            if(outcome.Result is LocalAncientHeroLuckyBoxStatus.Rejected or LocalAncientHeroLuckyBoxStatus.PersistenceFailure)
                Add(0,LocalServerNoticePackets.Opcode,LocalServerNoticePackets.Announcement(
                    Failure(outcome.Result,outcome.Reason,client110Open,outcome.DestinationCapacity)));
            foreach(var frame in frames)await context.SendAsync(frame,token);
            if(opened&&context.Client110Bridge&&outcome.Assets is {} updatedAssets
                &&(beforeAssets is null||beforeAssets.Premium!=updatedAssets.Premium))
            {
                await Client110MallGiftModule.ProjectPremiumContractsAsync(
                    context,packet.Sequence,updatedAssets.Premium,DateTimeOffset.UtcNow,includeZeroCharSlots:false,token);
            }
            await context.RecordResultAsync("LocalAncientHeroLuckyBox"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {packet.Opcode,request.Mode,request.SourceSlot,request.SourceTemplateId,request.SelectedBoxIndex,outcome.Reason,
                outcome.DestinationCapacity,TreasureGauge=outcome.Assets?.TreasureGauge,ClientUI="NOT_OBSERVED"}));
            return new("LocalAncientHeroLuckyBox"+outcome.Result,outcome.Reason);
        }
    }

    private sealed class FinishHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            _=LocalAncientHeroLuckyBoxPackets.ReadFinish(packet.Body);
            //1830 is the client's animation completion, never a second asset transaction.
            var effect=await context.Session.SubmitAsync(new LocalHeartbeatCommand(),token);
            if(effect.Outcome is not LocalEntryOutcome {Status:LocalEntryStatus.Heartbeat})
                throw new ProtocolException("Ancient hero lucky-box finish from retired account");
            await context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,1830,packet.Sequence,
                LocalAncientHeroLuckyBoxPackets.Finished()),token);
            return new("LocalAncientHeroLuckyBoxFinished");
        }
    }

    private sealed class WindowHandler:IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            LocalAncientHeroLuckyBoxPackets.ValidateWindowPrefix(packet.Body);
            bool sent=await ProjectGaugeAsync(context,packet.Sequence,token);
            return new(sent?"LocalAncientHeroLuckyBoxGaugeProjected":"LocalAncientHeroLuckyBoxGaugeUnavailable");
        }
    }

    private static LocalAccountSnapshot? WindowAccount(SessionSnapshot snapshot,Guid sessionId)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();
        var run=snapshot.Get<LocalDungeonState>();
        return snapshot.Active&&account is {Phase:LocalEntryPhase.TownReady,Selected:{}}
            &&LocalEntryRules.Owns(account,sessionId)
            &&!(run?.Current(account)==true&&run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
            ?account:null;
    }

    private static async ValueTask<bool> ProjectGaugeAsync(RouteContext context,ushort sequence,CancellationToken token)
    {
        var session=context.Session;
        var snapshot=session.Snapshot;
        if(WindowAccount(snapshot,session.Id) is not {} account)return false;
        var selection=snapshot.Get<LocalChannelState>()?.SelectionGeneration;
        var assets=snapshot.Get<LocalAssetsSnapshot>();
        if(assets?.Current(account)!=true||assets.AccountRevision!=account.AssetRevision)
        {
            var read=await session.SubmitAsync(new LocalAssetsReadCommand(),token);
            if(read.Outcome is LocalAssetsOutcome {Result:LocalAssetsStatus.LeaseLost})
                throw new ProtocolException("Ancient hero lucky-box window account owner is retired");
            if(read.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} current}
                ||!current.Current(account)||current.AccountRevision!=account.AssetRevision)return false;
            assets=current;
        }
        uint gauge=assets.TreasureGauge;
        bool Current()
        {
            var latest=session.Snapshot;
            return WindowAccount(latest,session.Id) is {} current&&current.Account==account.Account&&current.Epoch==account.Epoch
                &&current.Selected!.Id==account.Selected!.Id&&latest.Get<LocalChannelState>()?.SelectionGeneration==selection
                &&latest.Get<LocalAssetsSnapshot>() is {} actual&&actual.Current(current)
                &&actual.AccountRevision==current.AssetRevision&&current.AssetRevision==assets.AccountRevision&&actual.TreasureGauge==gauge;
        }

        if(!Current())return false;
        byte[] frame=PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,1987,sequence,
            LocalAncientHeroLuckyBoxPackets.TreasureGauge(checked((int)gauge)));
        if(context.SendCompletedAsync is {} send)
        {
            // A delayed response belongs only to the original window request and selection.
            try {await send(frame,Current,token);}
            catch(LocalPlayerProjectionStaleException){return false;}
        }
        else await context.SendAsync(frame,token);
        return true;
    }

    private static string Failure(LocalAncientHeroLuckyBoxStatus status,string? reason,bool danjin,LocalAssetDestinationCapacity? capacity)
    {
        string item=danjin?"土罐的袖珍罐":"圣者遗物箱";
        return item+"开启失败："+
            (status==LocalAncientHeroLuckyBoxStatus.PersistenceFailure&&reason!="Commit rolled back"
                ?"保存失败，请稍后再试。"
                :reason switch
                {
                    "Asset destination category is full" => CapacityNotice(danjin?capacity:null),
                    "Carried inventory weight would exceed the character limit" => "获得奖励后会超过角色负重上限。",
                    "Complete lucky-box resources are unavailable" => item+"奖池或奖励配置尚未准备完整。",
                    "Lucky-box opening requires Seria's resource-backed room" => "请在赛丽亚房间开启。",
                    "Lucky-box source identity, quantity, expiry or qualification is unavailable" => "箱子的数量、期限或使用资格不符合要求。",
                    "Lucky-box source is absent" => "背包中没有对应的"+item+"。",
                    "Lucky-box account gauge exceeds the PVF maximum" => "账号宝物能量超出配置范围，请联系服主处理。",
                    "Lucky-box source, mode or selected index is invalid" => "箱子来源、开启方式或所选位置不正确。",
                    "Commit rolled back" => "保存失败，本次开启已回滚。",
                    "Lucky-box quantity overflow" => "开启数量超出允许范围。",
                    _ => "当前无法开启该箱子。"
                });
    }

    private static string CapacityNotice(LocalAssetDestinationCapacity? capacity)
    {
        string category=capacity switch
        {
            {Location:0,FirstSlot:65,LastSlot:>=96 and <=120} => "消耗品栏",
            {Location:0,FirstSlot:121,LastSlot:>=152 and <=176} => "材料栏",
            _ => "物品栏对应分类"
        };
        return category+"空间不足，请整理背包后再开启。";
    }
}
