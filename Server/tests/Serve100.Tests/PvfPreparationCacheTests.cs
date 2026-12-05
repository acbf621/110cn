using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class PvfPreparationCacheTests
{
    private sealed record Value(string Name,int Number);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("PVF prepared cache reopens exact typed results and invalidates identity and corrupt snapshots",Roundtrip);
        yield return ("PVF prepared cache holds source leases through parsing and rejects changed and closed owners",Lease);
        yield return ("PVF prepared cache bounds admission, preserves failures and does not publish unfinished snapshots",Boundaries);
    }
    private static Task Roundtrip()
    {
        string root=Path.Combine(Program.Work,"prepared-roundtrip");int calls=0;
        var template=new LocalItemTemplate(22,LocalItemKind.Equipment,0,63,13,1,30,10,ushort.MaxValue,new string('A',64))
            {WornSlotIsNative=true,PvfGiftItem=true,RelativeLifetimeSeconds=123,WeeklyDeletionDay=3,InitialSealed=true};
        var candidate=new LocalDungeonDropCandidate(22,10,10,3,25,template.ResourceHash,template)
            {CanRandomUpgrade=true,RequiresMagicSeal=true};
        using(var cache=new PvfPreparationCache(root,"source+parser-A"))
        {
            Check.Equal(candidate,cache.Cached("drop","22",()=>{calls++;return candidate;}));cache.Flush();
        }
        using(var cache=new PvfPreparationCache(root,"source+parser-A"))
        {
            var actual=cache.Cached<LocalDungeonDropCandidate>("drop","22",()=>throw new Exception("Unexpected parse"));
            Check.Equal(JsonSerializer.Serialize(candidate),JsonSerializer.Serialize(actual));Check.Equal(1L,cache.Info.Hits);
        }
        using(var changed=new PvfPreparationCache(root,"source+parser-B"))
        {changed.Cached("drop","22",()=>{calls++;return candidate;});Check.Equal(2,calls);}
        string file=Path.Combine(root,"pvf-prepared-v1.bin");byte[] intact=File.ReadAllBytes(file);
        foreach(bool truncate in new[]{false,true})
        {
            byte[] broken=(byte[])intact.Clone();broken[^1]^=1;File.WriteAllBytes(file,truncate?broken[..^8]:broken);
            using var corrupt=new PvfPreparationCache(root,"source+parser-A");
            corrupt.Cached("drop","22",()=>{calls++;return candidate;});Check.Equal(0L,corrupt.Info.Hits);corrupt.Flush();
        }
        using(var repaired=new PvfPreparationCache(root,"source+parser-A"))
            Check.Equal(candidate,repaired.Cached<LocalDungeonDropCandidate>("drop","22",()=>throw new Exception("Repair missing")));
        return Task.CompletedTask;
    }
    private static async Task Lease()
    {
        string source=ResourceCacheTests.Write("prepared-lease",("synthetic/a.txt",System.Text.Encoding.ASCII.GetBytes("value"),0));
        string sha=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source)));
        var provider=new PvfResourceProvider(source,null,Path.Combine(Program.Work,"prepared-lease-cache"),sha);
        using var entered=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var read=Task.Run(()=>provider.Cached("slow","1",()=>{entered.Set();if(!release.Wait(TimeSpan.FromSeconds(5)))throw new TimeoutException();return new Value("valid",1);}));
        Task? close=null;
        try
        {
            Check.True(entered.Wait(TimeSpan.FromSeconds(5)));
            close=Task.Run(provider.Dispose);await Task.Delay(40);Check.True(!close.IsCompleted);
        }
        finally{release.Set();await read.WaitAsync(TimeSpan.FromSeconds(5));if(close is not null)await close.WaitAsync(TimeSpan.FromSeconds(5));else provider.Dispose();}
        Check.Throws<ObjectDisposedException>(()=>provider.Cached("slow","1",()=>new Value("bad",1)));
        using var changed=new PvfResourceProvider(source,null,Path.Combine(Program.Work,"prepared-changed-cache"),sha);
        changed.Cached("value","1",()=>new Value("valid",1));
        File.SetLastWriteTimeUtc(source,File.GetLastWriteTimeUtc(source).AddSeconds(2));
        Check.Throws<IOException>(()=>changed.Cached("value","1",()=>new Value("bad",1)));
    }
    private static Task Boundaries()
    {
        string root=Path.Combine(Program.Work,"prepared-bounds");int calls=0;
        using(var cache=new PvfPreparationCache(root,"identity",maxEntries:1,maxBytes:512))
        {
            Check.Throws<InvalidDataException>(()=>cache.Cached<Value>("rejected","1",()=>throw new InvalidDataException("original")));
            Check.Equal(0,cache.Info.Entries);
            cache.Cached("accepted","1",()=>new Value("valid",1));
            cache.Cached("oversized","2",()=>new Value(new string('x',1024),2));
            Check.Equal(1,cache.Info.Entries);Check.True(cache.Info.Bytes<=512);
            // No Flush on Dispose: a failed startup cannot replace the last completed preparation.
        }
        Check.True(!File.Exists(Path.Combine(root,"pvf-prepared-v1.bin")));
        using(var cache=new PvfPreparationCache(root,"identity"))
        {
            cache.Cached<Value>("nullable","1",()=>null!);cache.Flush();
        }
        using(var reopened=new PvfPreparationCache(root,"identity"))
        {
            Check.True(reopened.Cached<Value>("nullable","1",()=>{calls++;return new Value("bad",0);}) is null);
            Check.Equal(0,calls);
        }
        var closed=new PvfPreparationCache(root,"identity");closed.Dispose();
        Check.Throws<ObjectDisposedException>(()=>closed.Cached("closed","1",()=>new Value("bad",0)));
        return Task.CompletedTask;
    }
}
