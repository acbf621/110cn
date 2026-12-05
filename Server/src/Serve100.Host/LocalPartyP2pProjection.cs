using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed partial class LocalPartyModule
{
    private async ValueTask<RouteResult> RegisterPeerAsync(WirePacket packet,RouteContext context,CancellationToken token)
    {
        var request=LocalPartyP2pPackets.ReadRegister(packet.Body);
        var before=context.Session.Snapshot.Get<LocalPartyPeerState>();
        LocalPartyPeerOutcome? outcome=null;
        try
        {
            var result=await context.Session.SubmitAsync(new LocalPartyPeerRegisterCommand(new(request.InnerAddress,
                request.OuterAddress,request.Port,request.NatType,request.Mtu)),token);
            outcome=result.Outcome as LocalPartyPeerOutcome??throw new ProtocolException("Missing authenticated peer registration result");
            if(outcome is {Accepted:true,Peer:{} registration})context.RecordRelaySource(registration.Endpoint.OuterAddress,registration.Endpoint.Port,registration.Endpoint.NatType);
            if(outcome is {Accepted:true,Changed:true,Peer:{} next}&&before is not null&&before.Endpoint!=next.Endpoint)
                udpRelay?.ResetLearnedPort(context.Session.Id);
            await Reply(context,2,packet.Sequence,LocalPartyP2pPackets.RegisterReply(outcome.Accepted),token);
            return new("LocalPartyPeer"+outcome.Status);
        }
        finally
        {
            var identity=CaptureScope(context.Session,context.ChannelId,false);
            var roster=identity is null?null:world.For(identity);
            if(roster is not null)
            {
                bool ordinary=identity is {RaidChannel:0,SemiRaidType:0,EvildomChallenge:false};
                if((!ordinary||outcome is {Accepted:true})
                    &&(!context.Client110Bridge||!HasAnyOnlineMemberInActiveDungeon(roster,context)))
                    Roster(roster,context,skipInstalled:ordinary&&outcome is {Changed:false});
            }
            if(outcome is {Accepted:true}&&onPeerRegistered is not null)
                await onPeerRegistered(context,token);
        }
    }

    private Dictionary<Guid,(byte[] Frame,Func<bool> Guard)>? PeerLists(LocalPartyRoster roster,RouteContext source)
    {
        var members=new List<(LocalPartyIdentity Identity,LocalPartyPeerState State,RouteContext Context,byte Condition)>();
        foreach(var member in roster.Members)
        {
            var peer=Find(source,member.Identity);
            if(peer is null||peer.NativePeerKey==0||!LocalPartyPeerState.Ready(member.Identity)
                ||peer.Session.Snapshot.Get<LocalPartyPeerState>() is not {} state)return null;
            var character=peer.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            if(character is null)return null;
            members.Add((member.Identity,state,peer,LocalEntryModule.View(character).Stats[84]));
        }
        // N11 writes the same native +43C town-condition cache as Mode0/N7;
        // retain each real value rather than clearing it or inventing ready.
        var actual=members.Select(m=>new LocalPartyP2pPeerView(m.Identity.Character,
            m.State.Endpoint.InnerAddress,m.State.Endpoint.OuterAddress,m.State.Endpoint.Port,m.Context.NativePeerKey,
            m.State.Endpoint.NatType,m.State.Endpoint.Mtu,m.Condition)).ToArray();
        bool Current()=>members.All(m=>LocalPartyPeerState.Ready(m.Identity)&&m.Identity.Session.Snapshot.Get<LocalPartyPeerState>()==m.State);
        var views=members.Select(_=>actual.ToArray()).ToArray();
        bool recipientSpecific=false;
        if(PeerRoutes is {} routes)
        {
            for(int i=0;i<members.Count;i++)
            for(int j=i+1;j<members.Count;j++)
            {
                var a=members[i];var b=members[j];
                bool PairCurrent()=>a.Identity.IsCurrent(false)&&b.Identity.IsCurrent(false)
                    &&world.For(a.Identity) is {} live&&live.Generation==roster.Generation&&live.Members.Any(m=>m.Identity==b.Identity);
                (views[i][j],views[j][i])=routes.Pair(roster.Generation,new(a.Context,a.State.Endpoint,actual[i]),
                    new(b.Context,b.State.Endpoint,actual[j]),PairCurrent);
                recipientSpecific|=views[i][j]!=actual[j]||views[j][i]!=actual[i];
            }
        }
        var packets=new Dictionary<Guid,(byte[] Frame,Func<bool> Guard)>();
        byte[]? common=null;
        for(int i=0;i<members.Count;i++)
        {
            var frame=recipientSpecific?Frame(11,LocalPartyP2pPackets.Peers(views[i])):common??=Frame(11,LocalPartyP2pPackets.Peers(actual));
            packets.Add(members[i].Identity.Session.Id,(frame,Current));
        }
        return packets;
    }
}
