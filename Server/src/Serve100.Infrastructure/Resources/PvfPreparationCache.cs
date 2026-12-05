using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

/// <summary>Provider-owned, bounded memoization of pure resource preparation. Never stores player state.</summary>
internal sealed class PvfPreparationCache : IDisposable
{
    private static readonly byte[] Header="S9A1PREP2"u8.ToArray();
    private const int TrailerBytes=32;
    private static readonly JsonSerializerOptions Json=new() { MaxDepth=128 };
    private readonly object _gate=new();
    private readonly string _path,_identity;
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private readonly Dictionary<string,byte[]> _entries=new(StringComparer.Ordinal);
    private bool _loaded,_dirty,_disposed;
    private long _bytes,_hits,_misses;
    private readonly HashSet<string> _skipped=new(StringComparer.Ordinal);
    internal string Skipped {get{lock(_gate)return string.Join(",",_skipped.Order());}}
    private void Skip(string category,string reason){lock(_gate){if(_skipped.Count<32)_skipped.Add(category+":"+reason);}}
    internal PvfPreparationCache(string directory,string identity,int maxEntries=1048576,long maxBytes=512L*1024*1024)
    {
        if(maxEntries<1||maxBytes<1)throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _path=Path.Combine(directory,"pvf-prepared-v1.bin");_identity=identity;_maxEntries=maxEntries;_maxBytes=maxBytes;
    }
    internal (int Entries,long Bytes,long Hits,long Misses) Info {get{lock(_gate)return(_entries.Count,_bytes,_hits,_misses);}}
    internal T Cached<T>(string category,string key,Func<T> factory) where T:class
    {
        string name=category+"\0"+key;byte[]? payload;
        if(Encoding.UTF8.GetByteCount(name)>1024) return factory();
        lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();_entries.TryGetValue(name,out payload);}
        if(payload is not null)
        {
            try
            {
                T value=JsonSerializer.Deserialize<T>(payload,Json)!;
                lock(_gate)_hits++;
                return value;
            }
            catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException)
            {lock(_gate){if(_entries.Remove(name))_bytes-=Cost(name,payload);_dirty=true;}}
        }
        lock(_gate)_misses++;
        // The factory owns rejection and must finish before anything is published.
        T result=factory();
        try{payload=JsonSerializer.SerializeToUtf8Bytes(result,Json);}
        catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException){Skip(category,error.GetType().Name);return result;}
        long cost=Cost(name,payload);
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            if(!_entries.ContainsKey(name)&&_entries.Count<_maxEntries&&payload.Length<=128*1024*1024&&cost<=_maxBytes-_bytes)
            {_entries.Add(name,payload);_bytes+=cost;_dirty=true;}
            else if(!_entries.ContainsKey(name))Skip(category,"admission-"+payload.Length);
        }
        return result;
    }
    private static long Cost(string key,byte[] bytes)=>Encoding.UTF8.GetByteCount(key)+bytes.Length+40L;
    internal void WarmUp(){lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();}}
    private void Load()
    {
        if(_loaded)return;_loaded=true;
        try
        {
            using var stream=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,65536,FileOptions.SequentialScan);
            long fileLength=stream.Length;
            if(fileLength<Header.Length+TrailerBytes+8||fileLength>_maxBytes+4096||fileLength>int.MaxValue)return;
            byte[] raw=GC.AllocateUninitializedArray<byte>((int)fileLength);
            stream.ReadExactly(raw);
            int bodyLength=raw.Length-TrailerBytes;
            if(!raw.AsSpan(0,Header.Length).SequenceEqual(Header))return;
            Span<byte> digest=stackalloc byte[TrailerBytes];
            SHA256.HashData(raw.AsSpan(0,bodyLength),digest);
            if(!digest.SequenceEqual(raw.AsSpan(bodyLength,TrailerBytes)))throw new InvalidDataException();
            int offset=Header.Length;
            int idLength=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset,4));offset+=4;
            if(idLength<0||idLength>bodyLength-offset-4)throw new InvalidDataException();
            string storedIdentity=Encoding.UTF8.GetString(raw,offset,idLength);offset+=idLength;
            if(storedIdentity!=_identity)return;
            int count=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset,4));offset+=4;
            if(count<0||count>_maxEntries)return;
            _entries.EnsureCapacity(count);
            for(int i=0;i<count;i++)
            {
                if(bodyLength-offset<8)throw new InvalidDataException();
                int keyLength=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset,4));offset+=4;
                if(keyLength<1||keyLength>1024||keyLength>bodyLength-offset-4)throw new InvalidDataException();
                string key=Encoding.UTF8.GetString(raw,offset,keyLength);offset+=keyLength;
                int length=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(offset,4));offset+=4;
                if(length<0||length>128*1024*1024||length>bodyLength-offset)throw new InvalidDataException();
                byte[] payload=GC.AllocateUninitializedArray<byte>(length);
                Buffer.BlockCopy(raw,offset,payload,0,length);offset+=length;
                long cost=Cost(key,payload);if(cost>_maxBytes-_bytes||!_entries.TryAdd(key,payload))throw new InvalidDataException();
                _bytes+=cost;
            }
            if(offset!=bodyLength)throw new InvalidDataException();
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException)
        {_entries.Clear();_bytes=0;}
    }
    // Only successful complete startup invokes Flush. A fixed pending name bounds disk use;
    // FileShare.None prevents another provider from writing/deleting our pending snapshot.
    internal void Flush()
    {
        lock(_gate)
        {
            if(_disposed||!_dirty)return;
            string pending=_path+".pending";bool owned=false;FileStream? guard=null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                guard=new FileStream(_path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                using(var stream=new FileStream(pending,FileMode.Create,FileAccess.Write,FileShare.None,65536,FileOptions.SequentialScan))
                {
                    owned=true;
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    static void WriteRaw(FileStream target,IncrementalHash digest,ReadOnlySpan<byte> data){digest.AppendData(data);target.Write(data);}
                    static void WriteInt(FileStream target,IncrementalHash digest,int value)
                    {
                        Span<byte> buf=stackalloc byte[4];
                        BinaryPrimitives.WriteInt32LittleEndian(buf,value);
                        WriteRaw(target,digest,buf);
                    }
                    WriteRaw(stream,hash,Header);
                    byte[] idBytes=Encoding.UTF8.GetBytes(_identity);
                    WriteInt(stream,hash,idBytes.Length);WriteRaw(stream,hash,idBytes);
                    WriteInt(stream,hash,_entries.Count);
                    foreach(var row in _entries)
                    {
                        byte[] key=Encoding.UTF8.GetBytes(row.Key);
                        WriteInt(stream,hash,key.Length);WriteRaw(stream,hash,key);
                        WriteInt(stream,hash,row.Value.Length);WriteRaw(stream,hash,row.Value);
                    }
                    Span<byte> trailer=stackalloc byte[TrailerBytes];
                    hash.GetHashAndReset(trailer);
                    stream.Write(trailer);
                    stream.Flush(true);
                }
                File.Move(pending,_path,true);owned=false;_dirty=false;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){ }
            finally{if(owned){try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}}guard?.Dispose();}
        }
    }
    public void Dispose(){lock(_gate){_disposed=true;_entries.Clear();_bytes=0;}}
}
