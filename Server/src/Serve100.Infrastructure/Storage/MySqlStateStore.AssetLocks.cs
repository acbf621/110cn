using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private static async Task LockAssetCharactersAsync(MySqlWriteTransaction write,
        ushort sender, ushort? recipient, CancellationToken token)
    {
        using var command = LocalCommand(write, """
            SELECT id FROM local_entry_characters WHERE id=@id FOR UPDATE
            """);
        var id = command.Parameters.Add("@id", MySqlDbType.Int64);
        if (recipient is ushort other && other < sender)
        {
            await LockAsync(other);
            await LockAsync(sender);
        }
        else
        {
            await LockAsync(sender);
            if (recipient is ushort following && following != sender)
                await LockAsync(following);
        }

        async Task LockAsync(ushort character)
        {
            id.Value = (long)character;
            if (await command.ExecuteScalarAsync(token) is null)
                throw new LocalEntryLeaseException();
        }
    }

    private static async Task<(long Stored, long Next)> LockPetSequenceAsync(
        MySqlWriteTransaction write, HashSet<uint> used, CancellationToken token)
    {
        using var sequence = LocalCommand(write, "SELECT `next` FROM local_asset_sequences WHERE name='pet_serial' FOR UPDATE");
        if (await sequence.ExecuteScalarAsync(token) is not long stored)
            throw new InvalidDataException("Native pet serial allocator is absent");
        long minimum = used.Count == 0 ? 1 : (long)used.Max() + 1;
        return (stored, Math.Max(stored, minimum));
    }

    private static async Task AdvancePetSequenceAsync(MySqlWriteTransaction write,
        long previous, long next, CancellationToken token)
    {
        using var command = LocalCommand(write, """
            UPDATE local_asset_sequences SET `next`=@next WHERE name='pet_serial' AND `next`=@previous
            """);
        command.Parameters.AddWithValue("@next", next);
        command.Parameters.AddWithValue("@previous", previous);
        await RequireLocalWriteAsync(command, token);
    }

    private static async Task RegisterAssetUidsAsync(MySqlWriteTransaction write,
        IReadOnlyCollection<Guid> allocated, CancellationToken token)
    {
        if (allocated.Count == 0)
            return;
        using var command = LocalCommand(write, "INSERT INTO local_asset_uid_registry(uid) VALUES (@uid)");
        using var batch = new LocalWriteBatch(write.Connection, write.Transaction);
        var parameter = command.Parameters.Add("@uid", MySqlDbType.Binary);
        foreach (Guid uid in allocated.Order())
        {
            // Match UNHEX of the migrated ASCII key, independent of .NET's mixed-endian layout.
            parameter.Value = uid.ToByteArray(bigEndian: true);
            await batch.AddAsync(command, token);
        }
        await batch.FlushAsync(token);
    }

    private static async Task UpdateAssetPositionsAsync(MySqlWriteTransaction write,
        LocalAssetsSnapshot before, LocalAssetsSnapshot after, CancellationToken token, string accountName)
    {
        var original = SharedPositions(before);
        var final = SharedPositions(after);
        if (original.SetEquals(final))
            return;

        using var command = LocalCommand(write, "");
        using var batch = new LocalWriteBatch(write.Connection, write.Transaction);
        command.Parameters.AddWithValue("@account", accountName);
        var location = command.Parameters.Add("@location", MySqlDbType.Int64);
        var slot = command.Parameters.Add("@slot", MySqlDbType.Int64);
        command.CommandText = """
            DELETE FROM local_asset_position_registry WHERE account=@account AND location=@location AND slot=@slot
            """;
        foreach (var position in original.Except(final).Order())
        {
            location.Value = (long)position.Location;
            slot.Value = (long)position.Slot;
            await batch.AddAsync(command, token);
        }

        command.CommandText = """
            INSERT INTO local_asset_position_registry(account,location,slot) VALUES (@account,@location,@slot)
            """;
        foreach (var position in final.Except(original).Order())
        {
            location.Value = (long)position.Location;
            slot.Value = (long)position.Slot;
            await batch.AddAsync(command, token);
        }
        await batch.FlushAsync(token);
    }

    private static HashSet<(byte Location, ushort Slot)> SharedPositions(LocalAssetsSnapshot assets)
        => LocalItemRules.All(assets).Where(row => LocalItemRules.SharedLocation(row.Location))
            .Select(row => (row.Location, row.Slot)).ToHashSet();
}
