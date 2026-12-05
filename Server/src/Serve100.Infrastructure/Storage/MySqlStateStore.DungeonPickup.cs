using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MySqlConnector;
using Serve100.Game;

namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    private enum PickupReadScope { Full, Gold, Bag, GoldAndBag, Containers }

    [Flags]
    private enum ScopedContainers
    {
        None = 0,
        Bag = 1,
        PersonalCargo = 2,
        AccountCargo = 4,
        Worn = 8,
        Medal = 16
    }

    private readonly record struct ScopedAssetRead(
        PickupReadScope Mode,
        ScopedContainers Containers = ScopedContainers.None,
        bool RequireTownPoint = false)
    {
        public static readonly ScopedAssetRead Full = new(PickupReadScope.Full);
        public bool IsScoped => Mode != PickupReadScope.Full;
        public bool WritesGold => Mode is PickupReadScope.Gold or PickupReadScope.GoldAndBag;
    }

    private sealed record GameplayBlobDigest(string Sha256Hex, bool RowMailbox, bool NoUnknownRootFields = false);
    private readonly record struct ResolvedProfileDigest(string GameplaySha256Hex, string StatsSha256Hex, bool RowMailbox, string? MailVersion);
    private readonly ConditionalWeakTable<LocalGameplayProfile, GameplayBlobDigest> _gameplayBlobDigests = new();
    private readonly ConditionalWeakTable<LocalCharacterStats, string> _statsBlobDigests = new();

    private void RememberGameplayBlobDigest(LocalGameplayProfile profile, string sha256Hex, bool rowMailbox, bool noUnknownRootFields = false)
    {
        if (ReferenceEquals(profile, LocalGameplayProfile.Empty) || sha256Hex.Length != 64)
            return;
        _gameplayBlobDigests.AddOrUpdate(profile, new(sha256Hex, rowMailbox, noUnknownRootFields));
    }

    private void CarryGameplayBlobDigest(LocalGameplayProfile from, LocalGameplayProfile to, bool? rowMailbox = null)
    {
        if (ReferenceEquals(from, to) || ReferenceEquals(to, LocalGameplayProfile.Empty))
            return;
        if (_gameplayBlobDigests.TryGetValue(from, out var existing))
            _gameplayBlobDigests.AddOrUpdate(to, rowMailbox is { } rm ? existing with { RowMailbox = rm } : existing);
    }

    private void RememberStatsBlobDigest(LocalCharacterStats stats, byte[] utf8)
    {
        _statsBlobDigests.AddOrUpdate(stats, Convert.ToHexStringLower(SHA256.HashData(utf8)));
    }

    private void CarryStatsBlobDigest(LocalCharacterStats from, LocalCharacterStats to)
    {
        if (ReferenceEquals(from, to))
            return;
        if (_statsBlobDigests.TryGetValue(from, out var existing))
            _statsBlobDigests.AddOrUpdate(to, existing);
    }

    private bool TryResolveProfileDigest(LocalCharacter character, out ResolvedProfileDigest digest)
    {
        digest = default;
        if (!_gameplayBlobDigests.TryGetValue(character.Gameplay, out var gp)
            || !_statsBlobDigests.TryGetValue(character.Stats, out var st))
            return false;
        if (!gp.RowMailbox)
        {
            digest = new(gp.Sha256Hex, st, false, null);
            return true;
        }
        if (!_mailVersions.TryGetValue(character.Gameplay.Mailbox, out var mail) || mail.Character != character.Id)
            return false;
        digest = new(gp.Sha256Hex, st, true, mail.Value);
        return true;
    }

    public ValueTask<IPreparedLocalAssetsWrite> PrepareDungeonPickupAsync(LocalAccountSnapshot expected,
        LocalAssetsSnapshot before, LocalCharacter character, LocalAssetsSnapshot next, CancellationToken token)
        => PrepareGameplayChangeCore(expected, before, character, next, null, token,
            pickupScope: PickupScope(expected, before, character, next));

    // Only an additive ordinary pickup can narrow its transaction. Special/profile,
    // shared-container or coupled progression changes retain the general writer.
    private static ScopedAssetRead PickupScope(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalCharacter character, LocalAssetsSnapshot next)
    {
        var receipts = LocalReceiptChanges.NewReceipts(before, next);
        if (account.Selected is not { } previous
            || (character != previous && ((character with { Gameplay = previous.Gameplay }) != previous
                || (character.Gameplay with { DungeonCheckpoint = previous.Gameplay.DungeonCheckpoint }) != previous.Gameplay))
            || receipts.IsEmpty
            || receipts.Any(receipt => !receipt.Key.StartsWith("dungeon-pickup:", StringComparison.Ordinal))
            || !LocalItemRules.SameAssets(before with { Gold = next.Gold, Weapons = next.Weapons, Items = next.Items, Receipts = next.Receipts }, next))
            return ScopedAssetRead.Full;
        if (before.Weapons == next.Weapons && before.Items == next.Items)
            return next.Gold > before.Gold ? new(PickupReadScope.Gold) : ScopedAssetRead.Full;
        if (next.Gold < before.Gold) return ScopedAssetRead.Full;
        var final = LocalItemRules.All(next);
        var byInstance = new Dictionary<Guid, LocalItemAsset>(final.Length);
        foreach (var row in final)
        {
            if (row.InstanceId == Guid.Empty)
            {
                // The writer assigns IDs to new stacks, including multiple pending stacks.
                if (row.Location != 0 || LocalSharedMaterialRules.IsShared(row)) return ScopedAssetRead.Full;
            }
            else if (!byInstance.TryAdd(row.InstanceId, row)) return ScopedAssetRead.Full;
        }
        foreach (var row in LocalItemRules.All(before))
        {
            if (!byInstance.Remove(row.InstanceId, out var saved)) return ScopedAssetRead.Full;
            bool bag = row.Location == 0 && !LocalSharedMaterialRules.IsShared(row);
            if (saved.Count < row.Count || !LocalItemRules.Same(row, bag ? saved with { Count = row.Count } : saved))
                return ScopedAssetRead.Full;
        }
        if (byInstance.Values.Any(row => row.Location != 0 || LocalSharedMaterialRules.IsShared(row))) return ScopedAssetRead.Full;
        return next.Gold > before.Gold
            ? new(PickupReadScope.GoldAndBag, ScopedContainers.Bag)
            : new(PickupReadScope.Bag, ScopedContainers.Bag);
    }

    private ScopedAssetRead OrdinaryMoveScope(LocalAccountSnapshot account, LocalAssetsSnapshot before,
        LocalCharacter character, LocalAssetsSnapshot next, bool requireTownPoint = false)
    {
        if (account.Selected is not { } previous
            || (character with { Weapon = previous.Weapon, Worn = previous.Worn }) != previous
            || (before.Weapons == next.Weapons && before.Items == next.Items)
            || !LocalItemRules.SameAssets(before with { Weapons = next.Weapons, Items = next.Items }, next))
            return ScopedAssetRead.Full;

        static bool TryContainer(LocalItemAsset row, out ScopedContainers container)
        {
            container = ScopedContainers.None;
            if (LocalSharedMaterialRules.IsShared(row)) return false;
            container = row.Location switch
            {
                0 => ScopedContainers.Bag,
                2 => ScopedContainers.PersonalCargo,
                12 => ScopedContainers.AccountCargo,
                3 => ScopedContainers.Worn,
                LocalMedalInventory.Location => ScopedContainers.Medal,
                _ => ScopedContainers.None
            };
            return container != ScopedContainers.None;
        }

        var oldAll = LocalItemRules.All(before);
        var newAll = LocalItemRules.All(next);
        var oldById = new Dictionary<Guid, LocalItemAsset>(oldAll.Length);
        foreach (var row in oldAll)
            if (!oldById.TryAdd(row.InstanceId, row)) return ScopedAssetRead.Full;

        var containers = ScopedContainers.None;
        foreach (var row in newAll)
        {
            if (row.InstanceId == Guid.Empty)
            {
                if (!TryContainer(row, out var added)) return ScopedAssetRead.Full;
                containers |= added;
                continue;
            }
            if (!oldById.Remove(row.InstanceId, out var prior))
            {
                if (!TryContainer(row, out var added)) return ScopedAssetRead.Full;
                containers |= added;
                continue;
            }
            if (!LocalItemRules.Same(prior, row))
            {
                if (!TryContainer(prior, out var from) || !TryContainer(row, out var to))
                    return ScopedAssetRead.Full;
                containers |= from | to;
            }
        }
        foreach (var removed in oldById.Values)
        {
            if (!TryContainer(removed, out var from)) return ScopedAssetRead.Full;
            containers |= from;
        }
        if (containers == ScopedContainers.None) return ScopedAssetRead.Full;
        if (!containers.HasFlag(ScopedContainers.Worn) && character != previous)
            return ScopedAssetRead.Full;
        if (containers == ScopedContainers.Bag && !requireTownPoint)
            return new(PickupReadScope.Bag, ScopedContainers.Bag);
        // Extended container moves (cargo/worn/medal/special-channel) require a verified
        // profile+stats digest so the scoped read proves gameplay_json and stats_json untouched.
        return TryResolveProfileDigest(previous, out _)
            ? new(PickupReadScope.Containers, containers, requireTownPoint)
            : ScopedAssetRead.Full;
    }

    private const string ScopedWeaponColumns = """
        SELECT instance_id,template_id,quality_seed,durability,maximum_durability,minimum_level,usable_jobs,
            resource_hash,location,slot,raw119,attributes_json,detail,weapon_qualification_json
        """;

    private const string ScopedItemColumns = """
        SELECT instance_id,template_json,`count`,location,slot,attributes_json,raw119,detail
        """;

    private string BuildPickupProjectionSql(MySqlCommand command, LocalAccountSnapshot expected,
        ScopedAssetRead scope, bool checkpointChanged, out bool usesDigest)
    {
        var character = expected.Selected ?? throw new LocalEntryLeaseException();
        ResolvedProfileDigest digest = default;
        usesDigest = !checkpointChanged && TryResolveProfileDigest(character, out digest);
        if (scope.Mode == PickupReadScope.Containers && !usesDigest)
            throw new InvalidOperationException("Container scoped read requires a verified profile digest.");

        var sql = new StringBuilder();
        if (usesDigest)
        {
            command.Parameters.AddWithValue("@expectedGameplaySha", digest.GameplaySha256Hex);
            command.Parameters.AddWithValue("@expectedStatsSha", digest.StatsSha256Hex);
            string mailCheck;
            if (digest.RowMailbox)
            {
                command.Parameters.AddWithValue("@expectedMailVersion", Encoding.ASCII.GetBytes(digest.MailVersion!));
                mailCheck = "mh.payload=@expectedMailVersion";
            }
            else
            {
                mailCheck = "mh.payload IS NULL";
            }
            sql.Append($"""
                SELECT a.owner,a.epoch,a.phase,a.selected_id,a.asset_revision,c.revision,c.level,c.state,c.job,
                    c.bag_expansion,c.gold,c.coin,c.personal_capacity_100,a.cargo_capacity,
                    c.town,c.area,c.x,c.y,c.direction,
                    SHA2(c.gameplay_json,256)=@expectedGameplaySha,
                    SHA2(c.stats_json,256)=@expectedStatsSha,
                    {mailCheck}
                FROM local_entry_accounts a JOIN local_entry_characters c ON c.account=a.account {MailHeaderJoin}
                WHERE a.account=@account AND c.id=@id
                """);
        }
        else
        {
            // Single JSON_TABLE parse avoids scanning and parsing gameplay_json multiple times.
            sql.Append($"""
                SELECT a.owner,a.epoch,a.phase,a.selected_id,a.asset_revision,c.revision,c.level,c.state,c.job,
                    c.bag_expansion,c.gold,c.coin,c.personal_capacity_100,a.cargo_capacity,
                    c.town,c.area,c.x,c.y,c.direction,
                    COALESCE(JSON_UNQUOTE(gp.initialized),'false'),
                    COALESCE(CAST(gp.hp AS UNSIGNED),0),
                    COALESCE(CAST(gp.gold_expansion AS SIGNED),0),
                    COALESCE(CAST(JSON_EXTRACT(CONVERT(c.stats_json USING utf8mb4),'$.Values.inventory_limit') AS SIGNED),0)
                    {(checkpointChanged ? ",gp.checkpoint" : "")}
                FROM local_entry_accounts a
                JOIN local_entry_characters c ON c.account=a.account
                JOIN JSON_TABLE(CAST(CONVERT(c.gameplay_json USING utf8mb4) AS JSON),'$' COLUMNS(
                    initialized JSON PATH '$.Initialized',
                    hp JSON PATH '$.Progression.Hp',
                    gold_expansion JSON PATH '$.GoldExpansion'
                    {(checkpointChanged ? ",checkpoint JSON PATH '$.DungeonCheckpoint'" : "")}
                )) gp
                WHERE a.account=@account AND c.id=@id
                """);
        }

        var containers = scope.Containers;
        if (containers.HasFlag(ScopedContainers.Bag))
        {
            sql.Append(";\n").Append(ScopedWeaponColumns)
                .Append(" FROM local_weapon_assets WHERE account=@account AND character_id=@id AND location=0");
            sql.Append(";\n").Append(ScopedItemColumns)
                .Append(" FROM local_item_assets WHERE account=@account AND character_id=@id AND location=0");
            sql.Append(";\nSELECT instance_id,template_json,`count`,0,slot,attributes_json,raw119,detail FROM local_shared_material_assets WHERE account=@account");
        }
        if (containers.HasFlag(ScopedContainers.PersonalCargo))
        {
            sql.Append(";\n").Append(ScopedWeaponColumns)
                .Append(" FROM local_weapon_assets WHERE account=@account AND character_id=@id AND location=2");
            sql.Append(";\n").Append(ScopedItemColumns)
                .Append(" FROM local_item_assets WHERE account=@account AND character_id=@id AND location=2");
        }
        if (containers.HasFlag(ScopedContainers.AccountCargo))
        {
            sql.Append(";\n").Append(ScopedWeaponColumns)
                .Append(" FROM local_weapon_assets WHERE account=@account AND location=12");
            sql.Append(";\n").Append(ScopedItemColumns)
                .Append(" FROM local_item_assets WHERE account=@account AND location=12");
        }
        if (containers.HasFlag(ScopedContainers.Worn))
        {
            sql.Append(";\n").Append(ScopedWeaponColumns)
                .Append(",account=@account AS account_matches FROM local_weapon_assets WHERE character_id=@id AND location=3");
            sql.Append(";\n").Append(ScopedItemColumns)
                .Append(",account=@account AS account_matches FROM local_item_assets WHERE character_id=@id AND location=3");
            sql.Append(";\nSELECT premium_type,expires_at FROM local_account_premium WHERE account=@account");
        }
        if (containers.HasFlag(ScopedContainers.Medal))
        {
            sql.Append(";\n").Append(ScopedItemColumns)
                .Append(" FROM local_item_assets WHERE account=@account AND character_id=@id AND location=38");
        }
        return sql.ToString();
    }

    private static bool IsScopedLocation(ScopedContainers containers, byte location) => location switch
    {
        0 => containers.HasFlag(ScopedContainers.Bag),
        2 => containers.HasFlag(ScopedContainers.PersonalCargo),
        12 => containers.HasFlag(ScopedContainers.AccountCargo),
        3 => containers.HasFlag(ScopedContainers.Worn),
        LocalMedalInventory.Location => containers.HasFlag(ScopedContainers.Medal),
        _ => false
    };

    private async Task<(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets, bool DigestMismatch)> ReadPickupProjectionResults(
        MySqlDataReader reader, LocalAccountSnapshot account, LocalAssetsSnapshot assets,
        ScopedAssetRead scope, bool checkpointChanged, bool usesDigest, bool fenceBeforeAssets, CancellationToken token)
    {
        var character = account.Selected ?? throw new LocalEntryLeaseException();
        if (!await reader.ReadAsync(token) || reader.IsDBNull(0) || reader.IsDBNull(3)
            || Guid.ParseExact(ReadLocalUtf8(reader, 0), "N") != account.OwnerGuid
            || reader.GetInt64(1) != account.Epoch || reader.GetInt32(2) != (int)account.Phase
            || reader.GetInt64(3) != character.Id || reader.GetInt64(4) != account.AssetRevision
            || reader.GetInt64(5) != character.Revision || reader.GetInt64(6) != character.Level
            || reader.GetInt64(7) != character.State || reader.GetInt64(8) != character.Job)
            throw new LocalEntryLeaseException();

        var containers = scope.Containers;
        if (reader.GetInt64(10) != assets.Gold)
            throw new LocalEntryLeaseException();
        if (scope.Mode != PickupReadScope.Gold
            && (reader.GetInt64(9) != assets.BagExpansion || reader.GetInt64(11) != assets.Coin))
            throw new LocalEntryLeaseException();
        if (containers.HasFlag(ScopedContainers.PersonalCargo) && reader.GetInt64(12) != assets.PersonalCargoCapacity)
            throw new LocalEntryLeaseException();
        if (containers.HasFlag(ScopedContainers.AccountCargo) && reader.GetInt64(13) != assets.AccountCargoCapacity)
            throw new LocalEntryLeaseException();
        if (scope.RequireTownPoint
            && (reader.GetInt64(14) != character.Town || reader.GetInt64(15) != character.Area
                || reader.GetInt64(16) != character.X || reader.GetInt64(17) != character.Y
                || reader.GetInt64(18) != character.Direction))
            throw new LocalEntryLeaseException();

        if (usesDigest)
        {
            // A digest miss can reflect either an authoritative mutation or a
            // semantically equivalent JSON byte change (e.g., preserved unknown
            // root fields or JSON_SET reformatting). Fall back to the full read
            // so complete typed validation decides without false positives.
            if (reader.IsDBNull(19) || !reader.GetBoolean(19)
                || reader.IsDBNull(20) || !reader.GetBoolean(20)
                || reader.IsDBNull(21) || !reader.GetBoolean(21))
                return (account, assets, true);
        }
        else
        {
            if (reader.GetString(19) != (character.Gameplay.Initialized ? "true" : "false")
                || reader.GetUInt64(20) != character.Gameplay.Progression.Hp)
                throw new LocalEntryLeaseException();
            if (scope.Mode is PickupReadScope.Gold or PickupReadScope.GoldAndBag
                && reader.GetInt64(21) != character.Gameplay.GoldExpansion)
                throw new LocalEntryLeaseException();
            if (scope.Mode != PickupReadScope.Gold
                && reader.GetInt64(22) != character.Stats.Values.GetValueOrDefault("inventory_limit"))
                throw new LocalEntryLeaseException();
            if (checkpointChanged)
            {
                try
                {
                    var checkpoint = reader.IsDBNull(23) ? null
                        : JsonSerializer.Deserialize<LocalDungeonCheckpoint>(reader.GetString(23));
                    if (checkpoint != character.Gameplay.DungeonCheckpoint) throw new LocalEntryLeaseException();
                }
                catch (JsonException error) { throw new InvalidDataException("Stored pickup checkpoint is invalid", error); }
            }
        }
        if (await reader.ReadAsync(token))
            throw new InvalidDataException("Pickup owner projection is not unique");
        if (containers == ScopedContainers.None)
            return (account, assets, false);

        // Preserve untouched owner-published containers without rereading them.
        // Scoped writes never modify untouched containers or profile documents.
        var weapons = assets.Weapons.Where(row => !IsScopedLocation(containers, row.Location)).ToImmutableArray().ToBuilder();
        var items = assets.Items.Where(row => !IsScopedLocation(containers, row.Location)).ToImmutableArray().ToBuilder();

        if (containers.HasFlag(ScopedContainers.Bag))
        {
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Pickup bag weapon projection is absent");
            while (await reader.ReadAsync(token)) weapons.Add(ReadLocalWeaponAsset(reader, 0));
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Pickup bag item projection is absent");
            while (await reader.ReadAsync(token)) items.Add(ReadLocalItemAsset(reader, 0));
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Pickup shared material projection is absent");
            while (await reader.ReadAsync(token)) items.Add(ReadLocalItemAsset(reader, 0));
        }
        if (containers.HasFlag(ScopedContainers.PersonalCargo))
        {
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped personal cargo weapon projection is absent");
            while (await reader.ReadAsync(token)) weapons.Add(ReadLocalWeaponAsset(reader, 0));
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped personal cargo item projection is absent");
            while (await reader.ReadAsync(token)) items.Add(ReadLocalItemAsset(reader, 0));
        }
        if (containers.HasFlag(ScopedContainers.AccountCargo))
        {
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped account cargo weapon projection is absent");
            while (await reader.ReadAsync(token)) weapons.Add(ReadLocalWeaponAsset(reader, 0));
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped account cargo item projection is absent");
            while (await reader.ReadAsync(token)) items.Add(ReadLocalItemAsset(reader, 0));
        }
        if (containers.HasFlag(ScopedContainers.Worn))
        {
            var selected = character with { Weapon = null, Worn = [] };
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped worn weapon projection is absent");
            while (await reader.ReadAsync(token))
            {
                RequireMatchingAssetAccount(reader, 14);
                var weapon = ReadLocalWeaponAsset(reader, 0);
                weapons.Add(weapon);
                selected = WithWornWeapon(selected, weapon);
            }
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped worn item projection is absent");
            while (await reader.ReadAsync(token))
            {
                RequireMatchingAssetAccount(reader, 8);
                var item = ReadLocalItemAsset(reader, 0);
                items.Add(item);
                selected = WithWornItem(selected, item);
            }
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped account premium projection is absent");
            long conqueror = 0, skillMaster = 0, crystal = 0, growth = 0;
            while (await reader.ReadAsync(token))
            {
                switch (reader.GetInt64(0))
                {
                    case LocalPremiumRules.Conqueror: conqueror = reader.GetInt64(1); break;
                    case LocalPremiumRules.SkillMaster: skillMaster = reader.GetInt64(1); break;
                    case LocalPremiumRules.Crystal: crystal = reader.GetInt64(1); break;
                    case LocalPremiumRules.Growth: growth = reader.GetInt64(1); break;
                    default: throw new InvalidDataException("Unimplemented saved account premium type");
                }
            }
            if (conqueror != account.Premium.ConquerorExpiresAt
                || skillMaster != account.Premium.SkillMasterExpiresAt
                || crystal != account.Premium.CrystalExpiresAt
                || growth != account.Premium.GrowthExpiresAt)
                throw new LocalEntryLeaseException();
            if (fenceBeforeAssets && selected.Weapon != character.Weapon)
                throw new LocalEntryLeaseException();
            selected = selected with { Worn = selected.Worn.OrderBy(r => r.Slot).ToImmutableArray() };
            account = account with
            {
                Selected = selected,
                Characters = account.Characters.Select(row => row.Id == selected.Id ? selected : row).ToImmutableArray()
            };
        }
        if (containers.HasFlag(ScopedContainers.Medal))
        {
            if (!await reader.NextResultAsync(token)) throw new InvalidDataException("Scoped medal item projection is absent");
            while (await reader.ReadAsync(token)) items.Add(ReadLocalItemAsset(reader, 0));
        }

        weapons.Sort(static (left, right) =>
        {
            int cmp = left.Location.CompareTo(right.Location);
            return cmp != 0 ? cmp : left.Slot.CompareTo(right.Slot);
        });
        items.Sort(static (left, right) =>
        {
            int cmp = left.Location.CompareTo(right.Location);
            return cmp != 0 ? cmp : left.Slot.CompareTo(right.Slot);
        });
        return (account, assets with { Weapons = weapons.ToImmutable(), Items = items.ToImmutable() }, false);
    }

    private LocalAssetsSnapshot BindPickupCarrySnapshot(LocalAccountSnapshot account, LocalAssetsSnapshot assets, ScopedAssetRead scope)
    {
        if (scope.Mode != PickupReadScope.Gold) return BindCarrySnapshot(account, assets);
        var policy = Volatile.Read(ref _assetCarryPolicy);
        // Gold does not reread inventory, but its published snapshot must retain
        // prepared jade rules for the following item's weight calculation.
        return policy is null ? assets : assets with
        {
            CarryLimits = new(policy, assets.CarryLimits?.MaximumWeight ?? 0, Volatile.Read(ref _weiyangAttributeCatalog))
        };
    }
}
