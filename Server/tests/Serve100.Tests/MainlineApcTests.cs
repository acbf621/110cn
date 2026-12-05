using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class MainlineApcTests
{
    private const string Dungeon="[basis level]\n30\n[minimum required level]\n20\n[maze info]\n[size]\n1 1\n[greed]\n`A`\n[start map]\n0 0\n[/start map]\n[boss map]\n0 0\n[/boss map]\n[map specification]\n`boss` 0 0 101\n[/map specification]\n";
    private const string Ordinary="[monster]\n77 1 0 1 2 0 0 0 `[fixed]` `[normal]`\n[/monster]\n";
    private const string Aics="[ai character]\n900 1 2 0 `[character]` `[normal]` 0 0\n901 -3 4 0 `[monster]` `[normal]` 5 0\n902 5 -6 0 `[character]` `[normal]` 255 1\n903 7 8 0 `[monster]` `[boss]` 2 0\n[/ai character]\n";
    private static LocalDungeonDefinition Parse(string rows=Aics,Func<uint,bool>? known=null)=>
        LocalDungeonCatalog.ParseDefinition(14,Dungeon,_=>Ordinary+rows,code=>code==77,mainline:true,knownAic:known??(code=>code is >=900 and <=903))!;
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("Mainline APC mixed enemy friend rows retain AIC indices and combat blocker ownership",Mixed);
        yield return ("Mainline APC native category5 and8 rows keep actor keys distinct from script indices",Wire);
        yield return ("Mainline APC rejects unknown templates tags invalid byte fields and ambiguous identities",Rejected);
    }
    private static Task Mixed()
    {
        var d=Parse();var room=d.Start;
        Check.Equal(3,room.Monsters.Length);Check.Equal(2,room.Companions.Length);
        Check.True(room.Monsters[0].AiScriptIndex is null);
        Check.Equal((byte?)1,room.Monsters[1].AiScriptIndex);Check.Equal((byte)0,room.Monsters[1].Type);
        Check.Equal((byte?)3,room.Monsters[2].AiScriptIndex);Check.Equal((byte)3,room.Monsters[2].Type);
        Check.True(room.Monsters.All(m=>m.BlocksRoom&&m.Level==30));
        Check.True(room.Companions.Select(c=>c.ScriptIndex).SequenceEqual(new byte[]{0,2}));
        Check.True(room.Companions.All(c=>c.CreditsPlayerKills&&c.Type==5));
        var owner=Guid.NewGuid();var allocation=new LocalDungeonActorSpace(owner).Reserve(owner,d);
        Check.Equal((ushort)402,allocation.First);Check.Equal(407,allocation.Next.NextActor);
        var run=new LocalDungeonState(owner,1,7,LocalDungeonPhase.Ready,20,[14],d)
            {Room=room,RunId=Guid.NewGuid(),InitializedRooms=[(0,0)],DeadActors=[402,403]};
        Check.True(!LocalDungeonCombatRules.RoomCleared(run,room));
        Check.True(LocalDungeonCombatRules.RoomCleared(run with {DeadActors=run.DeadActors.Add(404)},room));
        // Only generated friendly companions can claim participation. An enemy APC
        // with identical native category5 remains outside that trusted set.
        byte[] report=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(report,404);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(4),ushort.MaxValue);report[30]=1;
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(31),0xF111);
        BinaryPrimitives.WriteUInt64LittleEndian(report.AsSpan(35),1);BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(43),1);
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(33),403);
        Check.Equal((ushort)0,LocalDungeonCombatRules.ReportedCompanion(run,new(404,ushort.MaxValue,report.ToImmutableArray())));
        BinaryPrimitives.WriteUInt16LittleEndian(report.AsSpan(33),405);
        Check.Equal((ushort)405,LocalDungeonCombatRules.ReportedCompanion(run,new(404,ushort.MaxValue,report.ToImmutableArray())));
        var conflictRoom=room with {PassiveObjectCodes=[405]};
        var conflictRun=run with {Room=conflictRoom,Definition=d with {Start=conflictRoom,Rooms=[conflictRoom]}};
        Check.True(!LocalDungeonCombatRules.UniquePassive(conflictRun,conflictRoom,405),"Friendly APC identities cannot mint passive-object facts");
        return Task.CompletedTask;
    }
    private static Task Wire()
    {
        var run=new LocalDungeonWireRun(14,0,0,0,0,0,101,42,[new(77,30,0),new(901,30,0){AiScriptIndex=1},new(903,30,3){AiScriptIndex=3}])
            {Companions=[new(900,30,5,0),new(902,30,5,2)]};
        byte[] body=LocalDungeonPackets.Start(run);
        Check.Equal(128,body.Length);Check.Equal((byte)5,body[18]);
        uint[] indices=[0,1,3,0,2],codes=[77,901,903,900,902];byte[] kinds=[0,5,8,5,5];
        for(int i=0;i<5;i++)
        {
            int at=19+21*i;Check.Equal(indices[i],BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+2)));
            Check.Equal((ushort)(402+i),BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(at+6)));
            Check.Equal(codes[i],BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at+8)));Check.Equal(kinds[i],body[at+13]);
        }
        Check.Bytes(Convert.FromHexString("0000002A0000000200010000000000FF"),LocalDungeonPackets.Start(run with {CreateRoom=false}));
        return Task.CompletedTask;
    }
    private static Task Rejected()
    {
        foreach(string rows in new[]{Aics.Replace("[monster]","[neutral]",StringComparison.Ordinal),
            Aics.Replace("5 0\n","256 0\n",StringComparison.Ordinal),Aics.Replace("2 0\n","2 -1\n",StringComparison.Ordinal),
            Aics.Replace("[boss]","[champion]",StringComparison.Ordinal),Aics+Aics})
            Check.Throws<InvalidDataException>(()=>Parse(rows));
        Check.Throws<InvalidDataException>(()=>Parse(known:code=>code!=903));
        Check.Throws<InvalidDataException>(()=>LocalDungeonCatalog.ParseDefinition(14,Dungeon,_=>Ordinary+Aics,_=>true,mainline:true));
        var d=Parse();var duplicate=d.Start with {Companions=[new(900,30,5,1)]};
        Check.Throws<InvalidDataException>(()=>LocalDungeonNavigation.OrderedRooms(d with {Start=duplicate,Rooms=[duplicate]}));
        foreach(var actor in new LocalDungeonWireMonster[]{new(901,30,5),new(901,30,1){AiScriptIndex=1},new(901,30,3){AiScriptIndex=64}})
            Check.Throws<ProtocolException>(()=>LocalDungeonPackets.Start(new(14,0,0,0,0,0,101,42,[actor])));
        return Task.CompletedTask;
    }
}

internal static partial class DungeonCombatTests
{
    internal static IEnumerable<(string,Func<Task>)> MainlineApcCases()
    {
        yield return ("Mainline APC boss death commits category2 quest clear and receipt once with rollback",()=>DeathTransaction(1,enemyAic:true));
        yield return ("Mainline APC ordinary death retains kind2 attribution without advancing identical ordinary monster code",()=>DeathTransaction(1,boss:false,enemyAic:true));
    }
}
