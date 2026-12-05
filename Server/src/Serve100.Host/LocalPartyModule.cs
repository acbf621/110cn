using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

// Ordinary town topology has one shared GameSession owner. Player commands
// only authorize identity; no player's executor awaits another player.
public sealed partial class LocalPartyModule(LocalPartyWorld world,LocalPartyDungeonHost? dungeons=null,LocalBlackExileModule? raids=null,
    LocalPartyUdpRelay? udpRelay=null, System.Net.IPAddress? relayAddress=null,bool directEnabled=true,Func<bool>? tcpRelayReady=null,
    LocalPartyDirectPolicy directPolicy=LocalPartyDirectPolicy.SameOperator,Microsoft.Extensions.Logging.ILogger? logger=null,
    Func<RouteContext,CancellationToken,ValueTask>? onPeerRegistered=null,
    Client110BakalRaidModule.Client110BakalRaidCoordinator? bakalRaid=null)
{
    internal LocalPartyPeerRoutes? PeerRoutes {get;}=udpRelay is not null&&relayAddress is not null
        ?new(udpRelay,relayAddress,directEnabled,tcpRelayReady,directPolicy,logger):null;

    // A previously solo player can become a member on another connection's C11.
    // Keep that roster change ordered with selecting the solo or shared C1782 handler.
    private readonly ConditionalWeakTable<GameSession,SemaphoreSlim> _compassAdmissions=new();
    private SemaphoreSlim CompassAdmission(GameSession session)=>_compassAdmissions.GetValue(session,static _=>new(1,1));

    public bool Handles(WirePacket packet)=>packet.Transport==TransportKind.Game&&packet.Class==1
        &&(packet.Opcode is 2 or 14 or LocalPartyPeerPackets.TransferLeaderOpcode||packet.Opcode is 10 or 11&&(packet.Body.Length<3||packet.Body[2]==0)
            ||packet.Opcode==10&&packet.Body.Length>=3&&packet.Body[2]==LocalPartyPeerPackets.NearbyMenuKind
            ||packet.Opcode==LocalPartySearchPackets.Opcode&&(packet.Body.Length<3||packet.Body[2]==1)||raids?.Handles(packet)==true);

    public async ValueTask<RouteResult> HandleAsync(WirePacket packet,IFrameHandler? inner,RouteContext context,CancellationToken token)
    {
        if(packet is not {Transport:TransportKind.Game,Class:1,Opcode:LocalWeiyangPackets.DungeonCommand})
            return await HandleCoreAsync(packet,inner,context,token);
        var admission=CompassAdmission(context.Session);
        await admission.WaitAsync(token);
        try{return await HandleCoreAsync(packet,inner,context,token);}
        finally{admission.Release();}
    }

    private async ValueTask<RouteResult> HandleCoreAsync(WirePacket packet,IFrameHandler? inner,RouteContext context,CancellationToken token)
    {
        bool nativeRaid=context.Session.Snapshot.Get<LocalChannelState>() is {} scene&&LocalRaidLobbyRules.TryGetType(scene.Kind,out _);
        if(nativeRaid)
        {
            if(inner is not null)return await inner.HandleAsync(packet,context,token);
            if(packet is {Transport:TransportKind.Game,Class:1,Opcode:14})
            {
                LocalPartyPeerPackets.ReadKick(packet.Body);
                await Reply(context,14,packet.Sequence,LocalPartyPeerPackets.KickReply(false),token);
                await Notice(context,"攻坚频道中无法使用普通组队踢人，请使用攻坚队界面操作。",token);
                return new("LocalRaidPartyKickRejected","Raid channel does not use ordinary town party kick");
            }
            if(packet is {Transport:TransportKind.Game,Class:1,Opcode:LocalPartyPeerPackets.TransferLeaderOpcode})
            {
                LocalPartyPeerPackets.ReadLeaderSlot(packet.Body);
                await Notice(context,"攻坚频道中无法使用普通组队移交队长。",token);
                return new("LocalRaidPartyTransferRejected","Raid channel does not use ordinary town leader transfer");
            }
        }
        bool client110BakalChannel=context.Client110Bridge&&context.ChannelId==Client110BakalRaidPackets.ChannelId;
        bool isNearbyMenuRequest=packet is {Transport:TransportKind.Game,Class:1,Opcode:10}
            &&packet.Body.Length>=3&&packet.Body[2]==LocalPartyPeerPackets.NearbyMenuKind;
        if(client110BakalChannel&&inner is not null&&packet.Opcode!=2&&!isNearbyMenuRequest)
            return await inner.HandleAsync(packet,context,token);
        if(packet is {Transport:TransportKind.Game,Class:1,Opcode:LocalPartySearchPackets.Opcode}
            &&(packet.Body.Length<3||packet.Body[2]==1))return await SearchAsync(packet,context,token);
        if(packet.Transport==TransportKind.Game&&packet.Class==1&&packet.Opcode==2)return await RegisterPeerAsync(packet,context,token);
        if(raids is not null&&await raids.HandleAsync(packet,context,token) is {} raidResult)return raidResult;
        bool client110LegionDungeonEntry=context.Client110Bridge&&packet.Opcode is 15 or 16
            &&LocalSpecialChannelRules.IsClient110LegionOrPreBakal(context.ChannelId);
        if(dungeons is {} partyDungeons&&!client110LegionDungeonEntry)
        {
            async ValueTask<RouteResult?> HandleSharedDungeonAsync(WirePacket request,RouteContext source,CancellationToken cancellationToken)
            {
                var current=LocalPartyIdentity.CaptureSelection(source.Session,source.ChannelId);
                var peers=request.Opcode is 15 or LocalWeiyangPackets.DungeonCommand&&current is not null&&world.For(current) is {} party
                    ?party.Members.Select(member=>Find(source,member.Identity)).Where(peer=>peer is not null)
                        .Select(peer=>(Context:peer!,Before:peer!.Session.Snapshot)).ToArray():[];
                var result=await partyDungeons.HandleAsync(request,source,cancellationToken,Publish);
                if(result is not null)foreach(var peer in peers)RefreshTownPeers(peer.Before,peer.Context);
                return result;
            }
            if(ShouldDelegateToClient110AdvancedHandler(packet,context)&&inner is not null)
                return await inner.HandleAsync(packet,context with
                {
                    SharedDungeonHandler=HandleSharedDungeonAsync,
                    ScheduleSharedDungeonLoading=partyDungeons.ScheduleCurrentLoading
                },token);
            if(await HandleSharedDungeonAsync(packet,context,token) is {} shared)return shared;
        }
        var snapshot=context.Session.Snapshot;
        bool ordinary=snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Town;
        bool blackExileLobby=snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalBlackExileLobbyRules.Qualified(account,snapshot.Get<LocalChannelState>());
        bool weiyangLobby=context.ChannelId==69&&LocalWeiyangEntryScene.PartyLobby(snapshot.Get<LocalAccountSnapshot>(),snapshot.Get<LocalChannelState>());
        bool client110LegionLobby=context.Client110Bridge&&LocalSpecialChannelRules.IsClient110PartyLobby(snapshot.Get<LocalAccountSnapshot>(),snapshot.Get<LocalChannelState>());
        bool partyScope=ordinary||blackExileLobby||weiyangLobby||client110LegionLobby||context.ChannelId is 54 or 66;
        if(Handles(packet)||partyScope&&packet.Opcode is 12 or 13)
        {
            if(packet.Opcode!=12||ReadCreate(packet.Body,context).SemiRaidType is var semiRaidType
                &&(semiRaidType is 0 or 5 or 7 or 8||((client110LegionLobby||context.Client110Bridge)&&semiRaidType<=21)))
                return await PartyAsync(packet,context,token);
        }
        if(dungeons is null&&packet.Opcode==LocalWeiyangPackets.DungeonCommand&&world.RequiresSharedAdmission(context.Session.Id)
            &&packet.Body.Length==18&&packet.Body[13]==2)
        {
            await Reply(context,packet.Opcode,packet.Sequence,LocalWeiyangPackets.Rejected(),token);
            await Notice(context,"未央组队入场服务不可用，本次未扣除司南或疲劳。",token);
            return new("LocalWeiyangPartyUnavailable");
        }
        // A party cannot be split into independently charged solo runs. This
        // guard remains until shared-run admission has a multi-account transaction.
        if(packet.Opcode is 15 or 16&&!client110LegionDungeonEntry&&world.RequiresSharedAdmission(context.Session.Id))
        {
            // The member may already be Selecting/Fate-authorized, so prove
            // the durable lease without requiring ordinary-town readiness.
            _=await Authorize(context,token);
            byte[] body=context.Client110Bridge
                ?(packet.Opcode==16?Client110DungeonPackets.EnterRejected(4):Client110DungeonPackets.SelectRejected(4))
                :(packet.Opcode==16?LocalDungeonPackets.EntryRejected():LocalEntryPackets.Failure(4));
            await Reply(context,packet.Opcode,packet.Sequence,body,token);
            await Notice(context,"当前队伍尚不能共同进入地下城，请先退出队伍后进行单人挑战。",token);
            return new("LocalPartySharedAdmissionUnavailable");
        }
        if(inner is null)throw new ProtocolException("Missing non-party route");
        var before=context.Session.Snapshot;
        var selection=CaptureScope(context.Session,context.ChannelId,ready:false);
        bool wasReady=ScopeReady(before,context.ChannelId);
        try{return await inner.HandleAsync(packet,context,token);}
        finally
        {
            // Return/exit may already have committed Selected=null when its
            // ACK fails. Keep the old identity and finish shared cleanup.
            try
            {
                // Stable ordinary reads, saves and failures have no topology
                // work. Do not queue them behind another party's admission.
                if(selection is not null&&(!selection.IsCurrent(false)
                    ||wasReady!=ScopeReady(context.Session.Snapshot,context.ChannelId)))
                    Publish(await world.PruneAsync(CancellationToken.None),context);
            }
            finally{RefreshTownPeers(before,context,packet.Opcode);}
        }
    }

    public async Task ClosedAsync(RouteContext context,CancellationToken token)
    {
        _townPeers.Remove(context.Session);
        if(context.Session.Snapshot.Get<LocalChannelState>() is {} scene&&LocalRaidLobbyRules.TryGetType(scene.Kind,out _))return;
        if(raids is not null)await raids.CloseAsync(context,token);
        if(dungeons is not null)await dungeons.CloseAsync(context,token,Publish);
        var closed=await world.CloseAsync(context.Session.Id,token);
        Publish(closed,context);
        await EvictRemovedLegionWaitingMembersAsync(closed,context,CancellationToken.None);
        if(context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is {} character)
            Depart(character.Id,context);
    }

    private async ValueTask<RouteResult> PartyAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        // Parse all fields before authorization or touching the shared owner.
        var invite=packet.Opcode==10
            ?(context.Client110Bridge?Client110PartyPackets.ReadInvite110(packet.Body):LocalPartyPeerPackets.ReadInvite(packet.Body))
            :null;
        if(invite is {Kind:LocalPartyPeerPackets.NearbyMenuKind})
            return await NearbyMenuAsync(packet,context,invite,token);
        var answer=packet.Opcode==11?LocalPartyPeerPackets.ReadAnswer(packet.Body):null;
        var settings=packet.Opcode==12?ReadCreate(packet.Body,context):null;
        uint leave=packet.Opcode==13?LocalPartyPackets.ReadLeave(packet.Body):0;
        byte slot=packet.Opcode==14?LocalPartyPeerPackets.ReadKick(packet.Body):(byte)0;
        bool transfer=packet.Opcode==LocalPartyPeerPackets.TransferLeaderOpcode;
        var roster=transfer&&CaptureScope(context.Session,context.ChannelId) is {} sender?world.For(sender):null;
        byte targetSlot=transfer?LocalPartyPeerPackets.ReadLeaderSlot(packet.Body):(byte)0;
        var member=roster?.Members.FirstOrDefault(m=>m.Slot==targetSlot);
        byte kind=invite?.Kind??answer?.Kind??0;
        var identity=await Authorize(context,token);
        LocalPartyChange change;
        if(identity is null||!context.NativePartyNotices||!context.NativeChannelInformation)
            change=new(false,"Rejected","No current ordinary town character");
        else if(invite is not null)
        {
            var target=FindCharacter(context,invite.Target);
            var other=kind==0&&target is not null?await AuthorizePeer(target,token):null;
            change=other is null||!ReadyPeers(context,identity,other)?new(false,"Rejected","The target or party endpoints are unavailable")
                :await world.InviteAsync(identity,other,invite.Peer,token);
        }
        else if(answer is not null)
        {
            var target=FindCharacter(context,answer.Target);
            var other=kind==0&&answer.Accepted&&target is not null?await AuthorizePeer(target,token):null;
            // Prove the other durable lease again on acceptance. A peer that
            // disappeared is still consumed/rejected by the topology owner.
            if(kind!=0)change=new(false,"Rejected","Unsupported peer kind");
            else if(answer.Accepted&&(other is null||!ReadyPeers(context,identity,other)))
                change=new(false,"Rejected","The inviter or party endpoints are not ready");
            else if(answer.Accepted&&other is not null&&identity is {RaidChannel:0 or 69,SemiRaidType:0,EvildomChallenge:false})
                change=await AcceptPartyAsync(context,identity,other,token);
            else change=await world.AnswerAsync(identity,answer.Target,answer.Accepted,token);
        }
        else if(settings is not null)
            change=await world.SetAsync(identity,new(settings.KindRaw,settings.TitleStyle,settings.TitleBytes.ToImmutableArray(),
                    settings.Capacity,settings.Difficulty,settings.DetailRaw6,settings.DetailRaw8,settings.Dungeon,settings.OptionsRaw)
                    {SemiRaidType=settings.SemiRaidType,SemiRaidMode=settings.SemiRaidMode,EvildomChallenge=identity.EvildomChallenge,
                        AllowClient110OrdinarySemiRaid=context.Client110Bridge},token);
        else if(transfer)
        {
            var peer=roster?.Leader==identity.Session.Id&&member is not null&&member.Identity!=identity?Find(context,member.Identity):null;
            change=peer is not null&&await AuthorizePeer(peer,token)==member!.Identity
                ?await world.TransferLeaderAsync(identity,roster!,member,token)
                :new(false,"Rejected","Leadership transfer requires another current member in the selected slot");
        }
        else if(packet.Opcode==14)change=await world.KickAsync(identity,slot,token);
        else if(leave!=0)change=new(false,"Rejected","Unsupported party leave form");
        else if(world.For(identity) is null)change=new(true,"LeaveReplay",Replayed:true);
        else change=await world.LeaveAsync(identity,token);

        try
        {
            var pruned=await world.PruneAsync(token);
            if(!pruned.Events.IsDefaultOrEmpty)
                change=change with {Events=change.Events.IsDefault?pruned.Events:change.Events.AddRange(pruned.Events)};
            // Never send ACK11(Accepted) when a multi-member roster cannot be delivered via N11+N9;
            // roll back the newly joined member so server and client stay in sync.
            if(answer is {Accepted:true}&&change.Accepted&&!change.Replayed&&identity is not null
                &&world.For(identity) is {Members.Length:>1} joinedRoster&&PeerLists(joinedRoster,context) is null)
            {
                var rollback=await world.LeaveAsync(identity,CancellationToken.None);
                change=new(false,"Rejected","The party endpoints are not ready"){Events=rollback.Events};
            }
            if(change.Accepted&&!change.Replayed&&raids is not null)
                await raids.PartyChangedAsync(change,context,CancellationToken.None);
            byte[]? ack=packet.Opcode switch
            {
                10=>LocalPartyPeerPackets.InviteReply(change.Accepted,kind),
                11=>LocalPartyPeerPackets.AnswerReply(change.Accepted,answer!.Target,kind),
                12=>change.Accepted?LocalOculusPackets.CommandAccepted():LocalOculusPackets.CommandRejected(),
                14=>LocalPartyPeerPackets.KickReply(change.Accepted),
                LocalPartyPeerPackets.TransferLeaderOpcode=>null,
                _=>LocalPartyPackets.LeaveReply(change.Accepted)
            };
            if(ack is not null)await Reply(context,packet.Opcode,packet.Sequence,ack,token);
        }
        finally
        {
            // Topology is already committed. Another member's required delta
            // must survive cancellation or failure of the requester's ACK.
            Publish(change,context);
            if(change.Accepted&&change.Invitation is {} pending&&invite is not null&&!change.Replayed)
                Invite(pending,context);
            if(change.Accepted&&change.Invitation is {} declined&&answer is {Accepted:false})
                Decline(declined,answer.RawValue,context);
            if(change.Accepted&&change.Replayed&&settings is not null&&change.Roster is {} repeated)
                Roster(repeated,context,identity!);
        }
        await EvictRemovedLegionWaitingMembersAsync(change,context,CancellationToken.None);
        if(!change.Accepted&&transfer)
            await Notice(context,"队长可在城镇将队长交给同队的其他在线队员。",token);
        if(!change.Accepted&&(packet.Opcode is 12 or 13 or 14||(context.Client110Bridge&&packet.Opcode is 10 or 11)))
            await Notice(context,PartyFailureMessage(packet.Opcode,change.Reason),token);
        return new("LocalParty"+change.Status,change.Reason);
    }

    /// <summary>110CN 军团/开战准备房间（Area >= 2）内成员离队或被请离时，自动送回该频道大厅（Area = 1）并清除准备房间残影。</summary>
    private async ValueTask EvictRemovedLegionWaitingMembersAsync(LocalPartyChange change,RouteContext source,CancellationToken token)
    {
        if(change.Events.IsDefaultOrEmpty)return;
        foreach(var delta in change.Events)
        {
            if(delta.Before is not {} before)continue;
            foreach(var removed in before.Members)
            {
                if(delta.After?.Members.Any(next=>next.Identity==removed.Identity)==true)continue;
                var recipient=Find(source,removed.Identity);
                if(recipient is null||!recipient.Client110Bridge
                    ||!LocalSpecialChannelRules.IsClient110LegionOrPreBakal(recipient.ChannelId)
                    ||world.For(removed.Identity) is not null)
                    continue;
                var snap=recipient.Session.Snapshot;
                if(!snap.Active)continue;
                var channel=snap.Get<LocalChannelState>();
                var account=snap.Get<LocalAccountSnapshot>();
                var dungeon=snap.Get<LocalDungeonState>();
                if(account?.Selected is not {} selected
                    ||channel is not {Kind:LocalChannelKind.SpecialLobby,Ready:true,Position:{Area:>=2} oldPos}
                    ||dungeon is {Phase:not LocalDungeonPhase.Idle}
                    ||LocalSpecialChannelRules.Find(channel.SpecialChannelId) is not {} def)
                    continue;

                const ushort LobbyX=480;
                const ushort LobbyY=240;
                try
                {
                    await recipient.Session.SubmitAsync(
                        new LocalSpecialLobbyTeleportCommand(def.Town,def.LobbyArea,LobbyX,LobbyY,0),token);
                }
                catch(NotSupportedException)
                {
                    continue;
                }
                catch(OperationCanceledException)
                {
                    continue;
                }

                var updatedAccount=recipient.Session.Snapshot.Get<LocalAccountSnapshot>()??account;
                var updatedSelected=updatedAccount.Selected??selected;
                var movedView=LocalEntryModule.View(updatedSelected) with
                {
                    Town=(byte)def.Town,
                    Area=def.LobbyArea,
                    X=LobbyX,
                    Y=LobbyY,
                    Direction=0,
                    AreaState=0
                };
                var warpFrames=new List<byte[]>
                {
                    Frame(LocalEntryPackets.AreaOpcode,Client110EntryPackets.Area(movedView)),
                    Frame(LocalEntryPackets.TownOpcode,Client110EntryPackets.Town(movedView))
                };

                // 相互移除原准备房间内剩余队友的同屏角色，避免滞留虚影
                if(delta.After is {} remaining)
                {
                    byte[] leaveRemoved=Frame(6,LocalPartyPeerPackets.LeaveActor(updatedSelected.Id));
                    foreach(var peerMember in remaining.Members)
                    {
                        var peer=Find(source,peerMember.Identity);
                        if(peer is null||peer.Session==recipient.Session)continue;
                        var peerSnap=peer.Session.Snapshot;
                        if(peerSnap.Get<LocalChannelState>() is {Kind:LocalChannelKind.SpecialLobby,Position:{} peerPos}
                            &&peerPos.Town==oldPos.Town&&peerPos.Area==oldPos.Area)
                        {
                            peer.TrySendBatch?.Invoke([leaveRemoved],()=>peer.Session.Snapshot.Active);
                            warpFrames.Add(Frame(6,LocalPartyPeerPackets.LeaveActor(peerMember.Identity.Character)));
                        }
                    }
                }

                if(recipient.Session==source.Session)
                {
                    foreach(var frame in warpFrames)
                        await recipient.SendAsync(frame,token);
                }
                else
                {
                    recipient.TrySendBatch?.Invoke(warpFrames,()=>recipient.Session.Snapshot.Active);
                }
            }
        }
    }

    internal static string PartyFailureMessage(ushort opcode,string? reason)=>reason switch
    {
        "Players already belong to parties"=>"双方均已在队伍中，无法邀请或加入。",
        "The party is full"=>"队伍人数已满，无法加入。",
        "The recipient already has a pending invitation"=>"对方正在处理其他组队邀请，请稍后再试。",
        "Only the current leader may recruit members"=>"只有队长可以邀请新队员。",
        "An application must target the current leader"=>"请向目标队伍的队长发送入队申请。",
        "Party invitation cannot cross channels"=>"无法跨频道组队，请先切换至同一频道。",
        "The target or party endpoints are unavailable" or "The inviter or party endpoints are not ready" or "The party members are no longer ready"
            =>"对方当前不在线或组队网络探测尚未完成，请稍后重试。",
        "The pending invitation's identity or deadline expired"=>"该组队邀请已过期或状态已变化。",
        "Party membership changed after the invitation"=>"队伍成员已发生变化，请重新发起组队邀请。",
        "No precisely matching pending invitation"=>"未找到对应的待处理组队邀请。",
        "Party invitation cannot cross gameplay scopes" or "Create the qualified raid mode before recruiting members"
            =>"双方当前所处玩法频道模式不一致，无法组队。",
        "Only the current leader may change party settings"=>"只有队长可以修改队伍设置。",
        "Only the current leader may kick a member"=>"只有队长可以请离队员。",
        "Party capacity cannot exclude existing member slots"=>"队伍人数上限不能小于当前队员槽位。",
        _=>opcode is 10 or 11?"组队邀请或加入未能完成，请确认双方在同频道城镇就绪后再试。"
            :"当前无法执行队伍操作，请确认队长权限、队伍人数和城镇就绪状态。"
    };

    private async ValueTask<RouteResult> NearbyMenuAsync(WirePacket packet,RouteContext context,LocalPartyInviteRequest request,CancellationToken token)
    {
        var viewer=await Authorize(context,token);
        bool validBody=packet.Body.Length==13
            &&(context.Client110Bridge?request is {Peer:0,Raw9:0}:request is {Peer:0,Raw7:0,Raw9:0});
        var peer=viewer is not null&&context.NativePartyNotices&&context.NativeChannelInformation
            &&NearbyScene(context.Session.Snapshot)
            &&viewer.Character!=request.Target&&validBody
            ?FindCharacter(context,request.Target):null;
        var target=peer is null?null:await AuthorizePeer(peer,token);
        bool bakalChannel=context.Client110Bridge&&context.ChannelId==Client110BakalRaidPackets.ChannelId;
        ushort? ResolveTargetPartyId(LocalPartyIdentity candidate)
            =>bakalChannel?bakalRaid?.TryGetActivePartyWireId(candidate.Session.Id):world.For(candidate)?.Id;
        var partyId=target is null?null:ResolveTargetPartyId(target);
        bool Visible()
        {
            if(viewer is null||target is null||target.Character!=request.Target||!viewer.IsCurrent()||!target.IsCurrent())return false;
            var source=viewer.Session.Snapshot;
            var destination=target.Session.Snapshot;
            if(!NearbyScene(source)||!NearbyScene(destination)
                ||source.Get<LocalAccountSnapshot>()?.Selected is not {} a||a.Id!=viewer.Character
                ||destination.Get<LocalAccountSnapshot>()?.Selected is not {} b||b.Id!=request.Target)
                return false;
            var fromPoint=VisiblePoint(source,a);
            var toPoint=VisiblePoint(destination,b);
            if(!LocalTownVisibility.SharedArea(fromPoint,toPoint))return false;
            if(bakalChannel&&bakalRaid is not null&&fromPoint.Area is >=2 and <byte.MaxValue-1)
            {
                uint? viewerRaid=bakalRaid.TryGetRaidId(viewer.Session.Id);
                if(viewerRaid is null||bakalRaid.TryGetRaidId(target.Session.Id)!=viewerRaid)return false;
            }
            return ResolveTargetPartyId(target)==partyId;
        }
        return await SendNearbyMenuAsync(packet,context,request,partyId,Visible,token,viewer?.Character ?? 0);
    }

    internal static async ValueTask<RouteResult> SendNearbyMenuAsync(WirePacket packet,RouteContext context,
        LocalPartyInviteRequest request,ushort? partyId,Func<bool> visible,CancellationToken token,ushort viewerUid=0)
    {
        bool accepted=visible();
        var ack=LocalPartyPeerPackets.InviteReply(accepted,request.Kind);
        if(!accepted)
        {
            await Reply(context,10,packet.Sequence,ack,token);
            return new("LocalNearbyMenuRejected");
        }
        byte[] menuBody=context.Client110Bridge&&viewerUid!=0
            ?Client110PartyPackets.NearbyMenu110(request.Target,partyId,viewerUid)
            :LocalPartyPeerPackets.NearbyMenu(request.Target,partyId);
        var menu=Frame(7,menuBody);
        if(context.TrySendBatch is {} queue)
        {
            byte[] response=PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,10,packet.Sequence,ack);
            return new(queue([response,menu],visible)?"LocalNearbyMenuQueued":"LocalNearbyMenuUnavailable");
        }
        await Reply(context,10,packet.Sequence,ack,token);
        if(!visible())return new("LocalNearbyMenuStale");
        await context.SendAsync(menu,token);
        return new("LocalNearbyMenuQueued");
    }

    private static bool NearbyScene(SessionSnapshot snapshot)
        =>snapshot.Get<LocalChannelState>()?.Kind==LocalChannelKind.Town
            ||snapshot.Get<LocalAccountSnapshot>() is {} account&&LocalBlackExileLobbyRules.Qualified(account,snapshot.Get<LocalChannelState>())
            ||LocalWeiyangEntryScene.PartyLobby(snapshot.Get<LocalAccountSnapshot>(),snapshot.Get<LocalChannelState>())
            ||LocalSpecialChannelRules.IsClient110PartyLobby(snapshot.Get<LocalAccountSnapshot>(),snapshot.Get<LocalChannelState>());

    private static async Task<LocalPartyIdentity?> Authorize(RouteContext context,CancellationToken token)
    {
        var result=await context.Session.SubmitAsync(new LocalPartyAuthorityCommand
            {SemiRaidType=context.ChannelId==54?(byte)5:(byte)0,EvildomChallenge=context.ChannelId==66},token);
        if(result.Outcome is not LocalPartyAuthorityOutcome authority)
            throw new ProtocolException("Party player owner omitted its authorization");
        return authority.Accepted?CaptureScope(context.Session,context.ChannelId):null;
    }

    private static async Task<LocalPartyIdentity?> AuthorizePeer(RouteContext context,CancellationToken token)
    {
        try{return await Authorize(context,token);}
        catch(LocalEntryLeaseException)
        {
            // A peer's stale durable lease is not an error in the requester.
            // Retiring that owner also triggers its ordinary connection cleanup.
            context.Session.Cancel();return null;
        }
        catch(OperationCanceledException) when(!token.IsCancellationRequested&&!context.Session.Snapshot.Active)
        {return null;}
    }

    private static RouteContext? FindCharacter(RouteContext context,ushort uid)
    {
        var matches=(context.OnlinePeers?.Invoke()??[]).Where(peer=>peer.ChannelId==context.ChannelId
            &&CaptureScope(peer.Session,peer.ChannelId)?.Character==uid).Take(2).ToArray();
        return matches.Length==1?matches[0]:null;
    }
    private async Task<LocalPartyChange> AcceptPartyAsync(RouteContext source,LocalPartyIdentity receiver,
        LocalPartyIdentity inviter,CancellationToken token)
    {
        if(receiver.Session==inviter.Session)return new(false,"Rejected","Cannot join your own party");
        bool receiverFirst=receiver.Session.Id.CompareTo(inviter.Session.Id)<0;
        var first=CompassAdmission(receiverFirst?receiver.Session:inviter.Session);
        var second=CompassAdmission(receiverFirst?inviter.Session:receiver.Session);
        await first.WaitAsync(token);
        try
        {
            await second.WaitAsync(token);
            try
            {
                if(!receiver.IsCurrent()||!inviter.IsCurrent()||!ReadyPeers(source,receiver,inviter))
                    return new(false,"Rejected","The party members are no longer ready");
                return await world.AnswerAsync(receiver,inviter.Character,true,token);
            }
            finally{second.Release();}
        }
        finally{first.Release();}
    }
    private bool ReadyPeers(RouteContext source,LocalPartyIdentity first,LocalPartyIdentity second)
    {
        IEnumerable<LocalPartyIdentity> Members(LocalPartyIdentity identity)=>world.For(identity) is {} roster
            ?roster.Members.Select(member=>member.Identity):[identity];
        return Members(first).Concat(Members(second)).Distinct().All(identity=>Find(source,identity) is {NativePeerKey:>0} peer
            &&LocalPartyPeerState.Ready(identity)
            &&peer.Session.Snapshot.Get<LocalPartyPeerState>() is not null
            &&peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected is not null);
    }
    private static RouteContext? Find(RouteContext context,LocalPartyIdentity identity)
        =>context.Session==identity.Session?context:(context.OnlinePeers?.Invoke()??[])
            .FirstOrDefault(peer=>peer.Session==identity.Session&&peer.ChannelId==identity.Channel);
    internal static LocalPartyIdentity? CaptureScope(GameSession session,int channel,bool ready=true)=>channel switch
    {
        54=>LocalPartyIdentity.CaptureEvildom(session,channel,ready),
        66=>LocalPartyIdentity.CaptureEvildomChallenge(session,channel,ready),
        _=>ready?LocalPartyIdentity.Capture(session,channel):LocalPartyIdentity.CaptureSelection(session,channel)
    };
    private static bool ShouldDelegateToClient110AdvancedHandler(WirePacket packet,RouteContext context)
    {
        if(!context.Client110Bridge)
            return false;
        if(context.ChannelId is Client110AdvancedDungeonModule.CodeNameGaeBolgChannelId
                or Client110AdvancedDungeonModule.UnknownForestChannelId
            &&packet.Opcode is 15 or 16 or 42 or 45 or 72 or Client110LegionPreBakalPackets.PartyMovieSkipOpcode
                or Client110BakalRaidPackets.DungeonDirectMoveOpcode)
            return true;
        if(packet.Opcode is 15 or 16&&packet.Body.Length>=4)
        {
            uint targetDungeon=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(packet.Body);
            if(Client110AdvancedDungeonModule.IsM1AdvancedDungeon(targetDungeon))
                return true;
        }
        if(packet.Opcode is 42 or 45 or 72 or Client110LegionPreBakalPackets.PartyMovieSkipOpcode)
        {
            var activeDungeonId=context.Session.Snapshot.Get<LocalDungeonState>()?.Definition?.Id??0u;
            if(Client110AdvancedDungeonModule.IsM1AdvancedDungeon(activeDungeonId))
                return true;
        }
        return false;
    }

    private static LocalPartyCreateRequest ReadCreate(ReadOnlySpan<byte> body,RouteContext context)
        =>context.Client110Bridge?Client110PartyPackets.ReadCreate110(body):LocalPartyCreatePackets.Read(body);
    private static ValueTask Reply(RouteContext context,ushort opcode,ushort sequence,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,opcode,sequence,body),token);
    private static ValueTask Notice(RouteContext context,string text,CancellationToken token)
        =>context.SendAsync(Frame(488,LocalServerNoticePackets.Announcement(text)),token);
    private static byte[] Frame(ushort opcode,byte[] body)=>PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,0,body);
}
