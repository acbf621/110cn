namespace Serve100.Game;

public static class LocalWeiyangEntryScene
{
    public static bool ChannelEntrance(LocalTownPoint? point)=>point is {Town:126,Area:2,Direction:<=7};

    public static bool PartyLobby(LocalAccountSnapshot? account,LocalChannelState? channel,bool requirePlacement=true)
        =>channel is {SpecialChannelId:69}&&(!requirePlacement||!channel.PendingPlacement)
            &&LocalSpecialChannelRules.CanProjectAssets(account,channel);

    // Channel69 owns a session-only126/2 position. Its durable character must
    // remain Selected at the ordinary saved town, including throughout a run.
    public static LocalTownPoint? Require(CommandContext context,LocalAccountSnapshot account,ILocalTownRoutes towns)
    {
        var channel=context.Snapshot.Get<LocalChannelState>();
        if(channel?.Kind!=LocalChannelKind.SpecialLobby)
        {LocalNativeItemSceneRules.RequireOrdinaryTown(context,account,towns);return null;}
        var run=context.Snapshot.Get<LocalDungeonState>();
        if(account.Phase!=LocalEntryPhase.Selected||account.Selected is not {} character
            ||channel is not {SpecialChannelId:69,Ready:true,PendingPlacement:false,Position:{} point}
            ||!ChannelEntrance(point)||!LocalSpecialChannelRules.Eligible(LocalSpecialChannelRules.Find(69)!,character,channel.RelaxedClient110Admission)
            ||(!channel.RelaxedClient110Admission&&!towns.AllowsPosition(character,point))
            ||run is not null&&run.Owner==account.OwnerGuid&&run.Epoch==account.Epoch&&run.CharacterId==character.Id
                &&run.Phase is not LocalDungeonPhase.Idle
            ||context.Snapshot.Get<LocalTownRecovery>()?.Current(account)==true
            ||context.Snapshot.Get<LocalFateState>()?.Current(account)==true)
            throw new InvalidDataException("Weiyang channel requires its confirmed native126/2 entrance without an active run or recovery");
        return point;
    }
}
