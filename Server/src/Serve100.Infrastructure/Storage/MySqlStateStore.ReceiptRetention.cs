using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private const int ReceiptRetentionMinimumAppends = 64;
    private static long ReceiptArchiveCutoff() => DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeSeconds();

    private sealed record ArchivedReceiptBlock(int AppendNo,byte[] Document);
    private sealed record ReceiptBlockChange(int AppendNo,byte[]? RetainedDocument);
    private static readonly Regex RetiredReceiptReference=new(
        @"dungeon-(?:death|pickup):[0-9a-fA-F]{32}:[0-9]+:[0-9]+:[0-9]+:[0-9]+",
        RegexOptions.CultureInvariant|RegexOptions.Compiled,TimeSpan.FromSeconds(2));

    // The run itself is not restored after login. Only receipts still used by
    // cross-run rules remain on the character's hot read path.
    internal async Task<int> CompactRetiredReceiptHistoryAsync(MySqlConnection db,MySqlTransaction tx,long characterId,
        IEnumerable<string> activeQuestKeys,CancellationToken token,int minimumAppends=ReceiptRetentionMinimumAppends)
    {
        if(minimumAppends<0)throw new ArgumentOutOfRangeException(nameof(minimumAppends));
        using(var expiry=db.CreateCommand())
        {
            expiry.Transaction=tx;
            expiry.CommandText="DELETE FROM local_character_receipt_archives WHERE character_id=@id AND created_at<@cutoff";
            expiry.Parameters.AddWithValue("@id",characterId);
            expiry.Parameters.AddWithValue("@cutoff",ReceiptArchiveCutoff());
            await expiry.ExecuteNonQueryAsync(token);
        }
        using(var count=db.CreateCommand())
        {
            count.Transaction=tx;
            count.CommandText="SELECT COUNT(*) FROM local_character_receipt_appends WHERE character_id=@id";
            count.Parameters.AddWithValue("@id",characterId);
            if(Convert.ToInt64(await count.ExecuteScalarAsync(token))<minimumAppends)return 0;
        }
        _=await ReadReceiptGenerationAsync(db,tx,characterId,true,token);
        var (values,_)=await ReadReceiptJsonAsync(db,tx,characterId,token);
        var removable=SelectRetiredReceiptKeys(values,activeQuestKeys,token);
        if(removable.Count==0)return 0;

        var changes=new List<ReceiptBlockChange>();
        var archived=new List<ArchivedReceiptBlock>();
        var removed=new HashSet<string>(StringComparer.Ordinal);
        int countRows=0;
        using(var source=db.CreateCommand())
        {
            source.Transaction=tx;
            source.CommandText="SELECT append_no,receipts_json FROM local_character_receipt_appends WHERE character_id=@id ORDER BY append_no FOR UPDATE";
            source.Parameters.AddWithValue("@id",characterId);
            await using var rows=await source.ExecuteReaderAsync(token);
            while(await rows.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();
                int appendNo=rows.GetInt32(0);
                if(appendNo!=checked(++countRows))throw new InvalidDataException("Receipt append sequence changed before retention.");
                byte[] raw=rows.GetFieldValue<byte[]>(1);
                using var parsed=JsonDocument.Parse(raw);
                int retained=0,discarded=0;
                foreach(var entry in parsed.RootElement.EnumerateObject())
                {
                    if(removable.Contains(entry.Name)){removed.Add(entry.Name);discarded++;}
                    else retained++;
                }
                if(discarded==0)continue;
                archived.Add(new(appendNo,raw));
                byte[]? retainedDocument=null;
                if(retained>0)
                {
                    using var output=new MemoryStream();
                    using(var writer=new Utf8JsonWriter(output))
                    {
                        writer.WriteStartObject();
                        foreach(var entry in parsed.RootElement.EnumerateObject())
                            if(!removable.Contains(entry.Name))entry.WriteTo(writer);
                        writer.WriteEndObject();
                    }
                    retainedDocument=output.ToArray();
                }
                changes.Add(new(appendNo,retainedDocument));
            }
        }
        if(removed.Count==0)return 0; // Legacy base receipts retain their original bytes.
        var expected=values.RemoveRange(removed);
        long nextArchive=0;
        using(var high=db.CreateCommand())
        {
            high.Transaction=tx;
            high.CommandText="SELECT COALESCE(MAX(archive_no),0) FROM local_character_receipt_archives WHERE character_id=@id";
            high.Parameters.AddWithValue("@id",characterId);
            nextArchive=Convert.ToInt64(await high.ExecuteScalarAsync(token));
        }
        int at=0;
        while(at<archived.Count)
        {
            var batch=new List<ArchivedReceiptBlock>();int bytes=0;
            do
            {
                var block=archived[at++];batch.Add(block);bytes=checked(bytes+block.Document.Length);
            }while(at<archived.Count&&bytes<1024*1024);
            using var body=new MemoryStream();
            using(var gzip=new GZipStream(body,CompressionLevel.Optimal,leaveOpen:true))
                await JsonSerializer.SerializeAsync(gzip,batch,cancellationToken:token);
            byte[] payload=body.ToArray();
            using var insert=db.CreateCommand();
            insert.Transaction=tx;
            insert.CommandText="INSERT INTO local_character_receipt_archives(character_id,archive_no,created_at,block_count,payload_sha256,payload_gzip) VALUES(@id,@no,@created,@count,@digest,@payload)";
            insert.Parameters.AddWithValue("@id",characterId);
            insert.Parameters.AddWithValue("@no",checked(++nextArchive));
            insert.Parameters.AddWithValue("@created",DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            insert.Parameters.AddWithValue("@count",batch.Count);
            insert.Parameters.Add("@digest",MySqlDbType.Binary).Value=SHA256.HashData(payload);
            insert.Parameters.Add("@payload",MySqlDbType.LongBlob).Value=payload;
            if(await insert.ExecuteNonQueryAsync(token)!=1)throw new LocalEntryLeaseException();
            using var verify=db.CreateCommand();
            verify.Transaction=tx;
            verify.CommandText="SELECT payload_gzip,payload_sha256,block_count FROM local_character_receipt_archives WHERE character_id=@id AND archive_no=@no FOR UPDATE";
            verify.Parameters.AddWithValue("@id",characterId);
            verify.Parameters.AddWithValue("@no",nextArchive);
            await using var stored=await verify.ExecuteReaderAsync(token);
            if(!await stored.ReadAsync(token)||!payload.AsSpan().SequenceEqual(stored.GetFieldValue<byte[]>(0))
                ||!SHA256.HashData(payload).AsSpan().SequenceEqual(stored.GetFieldValue<byte[]>(1))||stored.GetInt32(2)!=batch.Count)
                throw new InvalidDataException("Receipt archive differs from its original source blocks.");
        }
        await ApplyReceiptBlockChangesAsync(db,tx,characterId,changes,countRows,token);
        var (actual,_) = await ReadReceiptJsonAsync(db,tx,characterId,token,fingerprintCache:false);
        if(actual.Count!=expected.Count||expected.Any(pair=>!actual.TryGetValue(pair.Key,out var got)
            ||!LocalItemRules.SameReceipt(pair.Value,got)))
            throw new InvalidDataException("Retained receipt history did not round-trip.");
        return removed.Count;
    }

    private static async Task ApplyReceiptBlockChangesAsync(MySqlConnection db,MySqlTransaction tx,long characterId,
        List<ReceiptBlockChange> changes,int countRows,CancellationToken token)
    {
        using var batch=new LocalWriteBatch(db,tx);
        int deleted=0,previous=0;
        async Task WriteRangeAsync(string sql,int first,int last)
        {
            using var command=new MySqlCommand(sql,db,tx);
            command.Parameters.AddWithValue("@id",characterId);
            command.Parameters.AddWithValue("@first",first);
            command.Parameters.AddWithValue("@last",last);
            command.Parameters.AddWithValue("@deleted",deleted);
            await batch.AddAsync(command,token,last-first+1);
        }
        // Lower primary keys are free after the preceding deletes/moves. Ascending
        // update order also avoids collisions within an overlapping moved range.
        Task MoveThroughAsync(int last)=>deleted==0||last<=previous?Task.CompletedTask:WriteRangeAsync(
            "UPDATE local_character_receipt_appends SET append_no=append_no-@deleted WHERE character_id=@id AND append_no BETWEEN @first AND @last ORDER BY append_no ASC",
            previous+1,last);
        for(int i=0;i<changes.Count;i++)
        {
            var change=changes[i];
            int first=change.AppendNo;
            await MoveThroughAsync(first-1);
            previous=first;
            if(change.RetainedDocument is { } document)
            {
                using var command=new MySqlCommand(
                    "UPDATE local_character_receipt_appends SET receipts_json=@json,append_no=@target WHERE character_id=@id AND append_no=@source",db,tx);
                command.Parameters.AddWithValue("@id",characterId);
                command.Parameters.AddWithValue("@source",first);
                command.Parameters.AddWithValue("@target",first-deleted);
                command.Parameters.Add("@json",MySqlDbType.LongBlob).Value=document;
                await batch.AddAsync(command,token);
            }
            else
            {
                while(i+1<changes.Count&&changes[i+1].RetainedDocument is null&&changes[i+1].AppendNo-1==previous)
                    previous=changes[++i].AppendNo;
                await WriteRangeAsync("DELETE FROM local_character_receipt_appends WHERE character_id=@id AND append_no BETWEEN @first AND @last",
                    first,previous);
                deleted+=previous-first+1;
            }
        }
        await MoveThroughAsync(countRows);
        await batch.FlushAsync(token);
    }

    internal static HashSet<string> SelectRetiredReceiptKeys(ImmutableDictionary<string,LocalRewardReceipt> values,
        IEnumerable<string> activeQuestKeys,CancellationToken token)
    {
        var candidates=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pair in values)
        {
            token.ThrowIfCancellationRequested();
            if(IsRetiredPickup(pair.Key)||IsOrdinaryRetiredDeath(pair.Key,pair.Value))candidates.Add(pair.Key);
        }
        var protectedKeys=new HashSet<string>(activeQuestKeys,StringComparer.Ordinal);
        // Town story validation reconstructs prerequisite keys from actor IDs.
        // CleanupBossActor only references its single boss actor; do not pin every unrelated trash monster in the room.
        var protectedRooms=new HashSet<string>(StringComparer.Ordinal);
        foreach(var pair in values)
        {
            token.ThrowIfCancellationRequested();
            if(candidates.Contains(pair.Key)||!HasRunKey(pair.Key,"dungeon-death:"))continue;
            bool protectRoom=false;
            int? cleanupBossActor=null;
            try
            {
                using var document=JsonDocument.Parse(pair.Value.Input);
                var source=document.RootElement;
                if(source.ValueKind!=JsonValueKind.Object
                    ||source.TryGetProperty("ScriptTerminal",out var terminal)&&terminal.ValueKind!=JsonValueKind.Null)
                {
                    protectRoom=true;
                }
                else if(source.TryGetProperty("CleanupBossActor",out var boss)&&boss.ValueKind!=JsonValueKind.Null)
                {
                    if(boss.ValueKind!=JsonValueKind.Number||!boss.TryGetInt32(out var actor)||actor<0)
                        protectRoom=true;
                    else if(actor!=0)
                        cleanupBossActor=actor;
                }
            }
            catch(JsonException){protectRoom=true;}
            string roomPrefix=pair.Key[..(pair.Key.LastIndexOf(':')+1)];
            if(protectRoom)protectedRooms.Add(roomPrefix);
            else if(cleanupBossActor is int bossActor)protectedKeys.Add(roomPrefix+bossActor);
        }
        foreach(string key in candidates)
            if(key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                &&protectedRooms.Contains(key[..(key.LastIndexOf(':')+1)]))protectedKeys.Add(key);
        var pending=new Queue<string>(values.Keys.Where(key=>!candidates.Contains(key)).Concat(protectedKeys));
        var visited=new HashSet<string>(StringComparer.Ordinal);
        while(pending.TryDequeue(out var key))
        {
            token.ThrowIfCancellationRequested();
            if(!visited.Add(key)||!values.TryGetValue(key,out var receipt))continue;
            foreach(Match match in RetiredReceiptReference.Matches(receipt.Input))
                if(protectedKeys.Add(match.Value))pending.Enqueue(match.Value);
            foreach(Match match in RetiredReceiptReference.Matches(receipt.Result))
                if(protectedKeys.Add(match.Value))pending.Enqueue(match.Value);
        }
        candidates.ExceptWith(protectedKeys);
        return candidates;
    }

    private static bool HasRunKey(string key,string prefix)
    {
        if(!key.StartsWith(prefix,StringComparison.Ordinal))return false;
        int begin=prefix.Length;
        return key.Length>begin+32&&key[begin+32]==':'
            &&Guid.TryParseExact(key.Substring(begin,32),"N",out var run)&&run!=Guid.Empty;
    }
    private static bool IsRetiredPickup(string key)=>HasRunKey(key,"dungeon-pickup:");

    private static readonly HashSet<string> DeathReceiptInputProperties=new(
        typeof(LocalDungeonDeathReceiptInput).GetProperties().Select(property=>property.Name),StringComparer.Ordinal);
    private static readonly HashSet<string> DeathReceiptResultProperties=new(
        typeof(LocalDungeonDeathReceiptResult).GetProperties().Select(property=>property.Name),StringComparer.Ordinal);

    private static bool IsOrdinaryRetiredDeath(string key,LocalRewardReceipt receipt)
    {
        if(!HasRunKey(key,"dungeon-death:")||!receipt.Grants.IsEmpty||!receipt.SpecialGrants.IsDefaultOrEmpty)
            return false;
        try
        {
            using var input=JsonDocument.Parse(receipt.Input);
            using var result=JsonDocument.Parse(receipt.Result);
            var source=input.RootElement;var outcome=result.RootElement;
            if(source.ValueKind!=JsonValueKind.Object||outcome.ValueKind!=JsonValueKind.Object
                ||!source.TryGetProperty("Source",out var eventSource)||eventSource.ValueKind!=JsonValueKind.String
                ||eventSource.GetString()!=LocalDungeonCombatRules.Source
                ||!source.TryGetProperty("Version",out var version)||version.ValueKind!=JsonValueKind.String
                ||version.GetString()!=LocalDungeonCombatRules.Version
                ||source.EnumerateObject().Any(field=>!DeathReceiptInputProperties.Contains(field.Name))
                ||outcome.EnumerateObject().Any(field=>!DeathReceiptResultProperties.Contains(field.Name))
                ||!outcome.TryGetProperty("RoomCleared",out var room)||room.ValueKind!=JsonValueKind.False
                ||!outcome.TryGetProperty("DungeonCleared",out var dungeon)||dungeon.ValueKind!=JsonValueKind.False)
                return false;
            if(outcome.TryGetProperty("FirstHunt",out var first)&&first.ValueKind!=JsonValueKind.Null)
            {
                if(first.ValueKind!=JsonValueKind.Object
                    ||!first.TryGetProperty("Kind",out var kind)||kind.ValueKind!=JsonValueKind.Number||kind.GetInt32()!=0)
                    return false;
            }
            foreach(string field in new[]{"OculusBossPolicy","QuestDrop","WatcherGauge","WeiyangStaticChest","ApcIndependentPolicy"})
                if(outcome.TryGetProperty(field,out var value)&&value.ValueKind!=JsonValueKind.Null)return false;
            foreach(string field in new[]{"ScriptTerminal","SummonedActor","EvildomParty","StormCleanup","WeiyangAltar","AiScriptIndex"})
                if(source.TryGetProperty(field,out var value)&&value.ValueKind!=JsonValueKind.Null)return false;
            foreach(string field in new[]{"CleanupBossActor","CompanionActor"})
                if(source.TryGetProperty(field,out var value)&&(value.ValueKind!=JsonValueKind.Number||value.GetInt32()!=0))return false;
            if(source.TryGetProperty("Dummy",out var dummy)&&dummy.ValueKind!=JsonValueKind.False)return false;
            return true;
        }
        catch(Exception error) when(error is JsonException or FormatException or OverflowException){return false;}
    }
}
