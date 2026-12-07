using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110CloudAuditBatch6Tests
{
    private static readonly string SampleHash = new('A', 64);
    private const string Client110PvfPath = @"C:\Games\110CN\110CN\Script.pvf";
    private const string Client110ProfilePath = @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";

    internal static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("P0-1 ContainerCoupon 110CN survives missing stk and parses icon marks + dynamic lookup", ContainerCoupon110Resilience);
        yield return ("P0-2 WhiteSea maze dungeon falls back to top-level warp map condition blocks", WhiteSeaMazeWarpFallback);
        yield return ("P0-3 C34 clear-map quest allows empty-room clear on non-blocking story layer", QuestClearMapNonBlockingLayer);
        yield return ("P0-4 SpecialLobby town scene unlocks AncientHeroLuckyBox and Level100Capsule", SpecialLobbyTownSceneConsumables);
        yield return ("P0-5 C44 potion accepts NativeReference=0 and nonzero Reserved from live 110CN frames", PotionZeroNativeRefAndReserved);
        yield return ("P1-7 C507 communicator Action=236 and 110CN 93-level template compatibility", Communicator110Action236);
        yield return ("P1-8 C36 content guide warp allows AnySourceTown while keeping ordinary warps strict", GuideMoveAnySourceTown);
        yield return ("P1-9a C1934 festival lottery overflows full bag into system mail with ValidatePlan proof", FestivalLotteryFullBagMailFallback);
        yield return ("P1-9b C21 free limited NPC product (0 gold, 0 material, account limit 1) succeeds once then rejects", FreeLimitedNpcPurchase);
        yield return ("P1-9c C22 sale codec allows 110CN emblems and list=7 pet items while preserving 100-cap contract", MultiListSaleAndEmblems);
        yield return ("P1-9d C18 discard encodes non-zero list in ACK18 and removes list=7 SpecialAssets through validation", SpecialListDiscardAndAck18List);
        yield return ("P2-10 C267/C268/C269+N251/N252 item lock lifecycle, C47 (11B) drop, and C338 (9B) limit cube wire & state machine", ItemLockDropAndLimitCubeEndToEnd);
        yield return ("P2-11 Locked/sort-locked stackable materials stack incoming grants and mail while preserving lock state", LockedMaterialAcquisitionStacksAndPreservesLocks);
        yield return ("Real 110CN Script.pvf integration: coupons non-empty, 6 WhiteSea warps non-empty, communicator 10312154 ready", RealClient110PvfVerification);
    }

    private static LocalAccountSnapshot CreateAccount(LocalEntryPhase phase = LocalEntryPhase.TownReady, byte level = 110, LocalSpecialAssetsState? special = null)
    {
        var stats = new LocalCharacterStats(new Dictionary<string, long>
        {
            ["hp_max"] = 10000, ["mp_max"] = 8000, ["strength"] = 500, ["vitality"] = 500,
            ["intelligence"] = 500, ["spirit"] = 500, ["fire_resistance"] = 10, ["water_resistance"] = 10,
            ["dark_resistance"] = 10, ["light_resistance"] = 10, ["inventory_limit"] = 50000,
            ["hp_regen_speed"] = 10, ["mp_regen_speed"] = 10, ["move_speed"] = 1000,
            ["attack_speed"] = 1000, ["cast_speed"] = 1000, ["hit_recovery"] = 500,
            ["jump_power"] = 100, ["weight"] = 1000
        }.ToImmutableDictionary());
        var progression = new LocalProgressionState(0, 50, 0, 1, 156, 156, 20261206, 10000, 8000);
        var profile = new LocalGameplayProfile(
            Skills: [new LocalLearnedSkill(1, 1, 0)],
            Progression: progression,
            Quests: new LocalQuestState(ImmutableDictionary<ushort, LocalActiveQuest>.Empty, ImmutableDictionary<ushort, byte>.Empty),
            Initialized: true)
        {
            SpecialAssets = special ?? LocalSpecialAssetsState.Empty
        };
        var character = new LocalCharacter(
            Id: 1001, StorageSlot: 0, Name: "AuditHero", Job: 0, Level: level,
            Created: 1700000000, Revision: 1, Stats: stats,
            Town: 39, Area: 0, X: 200, Y: 200, Direction: 0, State: 0,
            StoredResourceHash: SampleHash)
        { Gameplay = profile };
        return new LocalAccountSnapshot("audit-acc", Guid.NewGuid(), 1, phase, [character], character)
        {
            AssetRevision = 1
        };
    }

    private static LocalItemTemplate StackableTemplate(uint id, ushort first = 65, ushort last = 120, uint stackLimit = 100, bool common = false, bool petConsumable = false)
        => new(id, LocalItemKind.Stackable, first, last, ushort.MaxValue, stackLimit, 0, 1, ushort.MaxValue, SampleHash)
        {
            PvfGiftItem = true,
            AccountCommonInventory = common,
            PetConsumable = petConsumable
        };

    private static LocalItemAsset StackableAsset(LocalItemTemplate template, byte location, ushort slot, uint count = 1, bool locked = false, long? unlockAt = null)
        => new(Guid.NewGuid(), template, count, location, slot,
            new LocalItemAttributes(0, 0, Locked: locked) { UnlockAt = unlockAt },
            ImmutableArray.CreateRange(new byte[119]), []);

    private static LocalSpecialAsset PetArtifactAsset(uint templateId, ushort slot, bool locked = false, long? unlockAt = null)
    {
        var template = new LocalSpecialTemplate(templateId, LocalSpecialItemKind.PetArtifact, 27, 100, 1, ushort.MaxValue, SampleHash);
        var core = new byte[153];
        core[0] = 1;
        return new LocalSpecialAsset(
            Guid.NewGuid(),
            template,
            7,
            slot,
            new LocalItemAttributes(12345, 100, Locked: locked) { UnlockAt = unlockAt },
            ImmutableArray.CreateRange(core),
            Artifact: new LocalPetArtifactDetail(Guid.NewGuid(), 27));
    }

    private static Task ContainerCoupon110Resilience()
    {
        const string coupon110 = """
            [name]
            `背包扩容券`
            [explain]
            `扩展背包`
            [grade]
            1
            [rarity]
            1
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[account]`
            [minimum level]
            1
            [icon]
            `item/coupon.img` 0
            [icon marks]
            `item/mark.img` 0
            [/icon marks]
            [stackable type]
            `[etc]` 0
            [move wav]
            `PAPER_TOUCH`
            [stack limit]
            100
            [action type]
            `[upgrade inventory]`
            [/action type]
            [action usable place]
            `[village]`
            `[seria room]`
            [/action usable place]
            [110cn extra tag]
            1
            """;

        var parsed = LocalPvfContainerCouponCatalog.Parse(10006055, coupon110, SampleHash, isClient110: true);
        Check.Equal(10006055u, parsed.Template.TemplateId);
        Check.True(!parsed.Cargo);
        Check.True(parsed.Village);
        Check.True(parsed.Seria);

        // 100-cap strict mode must still reject unknown 110cn extra tag
        Check.Throws<InvalidDataException>(() =>
            LocalPvfContainerCouponCatalog.Parse(10006055, coupon110, SampleHash, isClient110: false));

        return Task.CompletedTask;
    }

    private static Task WhiteSeaMazeWarpFallback()
    {
        const string selectedSlice = """
            [size]
            3 1
            [map specification]
            1 1 1
            [start map]
            0 0
            [boss map]
            2 0
            """;
        const string fullDgn = """
            [name]
            `白海测试图`
            [maze info]
            [size]
            3 1
            [map specification]
            1 1 1
            [start map]
            0 0
            [boss map]
            2 0
            [/maze info]
            [warp map condition]
            [source grid pos]
            0 0
            [dest grid pos]
            2 0
            [/warp map condition]
            """;

        var warps = LocalDungeonCatalog.ParseMazeWarpsOrGlobal(selectedSlice, fullDgn, 3, 1);
        Check.Equal(1, warps.Length);
        Check.Equal((byte)0, warps[0].SourceX);
        Check.Equal((byte)0, warps[0].SourceY);
        Check.Equal((byte)2, warps[0].DestinationX);
        Check.Equal((byte)0, warps[0].DestinationY);
        return Task.CompletedTask;
    }

    private static Task QuestClearMapNonBlockingLayer()
    {
        var nonBlockingMonster = new LocalDungeonMonster(90001, 110, 0, BlocksRoom: false);
        var blockingMonster = new LocalDungeonMonster(90002, 110, 0, BlocksRoom: true);
        var storyLayer = new LocalDungeonRoom(0, 0, 50001, [nonBlockingMonster]);
        var combatLayer = new LocalDungeonRoom(1, 0, 50002, [blockingMonster]);
        var room0 = new LocalDungeonRoom(0, 0, 100, []) { CinematicLayer = storyLayer };
        var room1 = new LocalDungeonRoom(1, 0, 101, [blockingMonster]) { CinematicLayer = combatLayer };
        var definition = new LocalDungeonDefinition(
            Id: 100003306, MinimumLevel: 110, MazeIndex: 0, BossX: 1, BossY: 0, Start: room0)
        {
            Rooms = [room0, room1],
            Client110RelaxedStory = true
        };

        // Wisdom story layer with ONLY non-blocking monsters must match ClearMap objective
        Check.True(LocalQuestsRules.MatchesClearMapRoom(definition, room0, 50001));
        // Wisdom story layer with a blocking monster must NOT match via non-blocking shortcut
        Check.True(!LocalQuestsRules.MatchesClearMapRoom(definition, room1, 50002));
        return Task.CompletedTask;
    }

    private static Task SpecialLobbyTownSceneConsumables()
    {
        var account = CreateAccount(phase: LocalEntryPhase.Selected);
        var ch69 = LocalSpecialChannelRules.Find(69)!;
        var lobbyScene = new LocalChannelTownScene(
            account.OwnerGuid, account.Epoch, account.Selected!.Id, new LocalTownPoint(ch69.Town, ch69.LobbyArea, 200, 200, 0))
        {
            Kind = LocalChannelKind.SpecialLobby,
            ChannelId = 69,
            RelaxedClient110Admission = true
        };

        // Must accept SpecialLobby town scene when character phase is Selected
        Check.True(LocalChannelTownScene.ReadyTownOrClient110Lobby(account, lobbyScene));

        // Must reject Selected phase when townScene is absent
        Check.True(!LocalChannelTownScene.ReadyTownOrClient110Lobby(account, null));
        return Task.CompletedTask;
    }

    private static Task PotionZeroNativeRefAndReserved()
    {
        // Live cloud frame 2026-12-06 15:18:26: 0500 00 00000000 54B43F1D 00000000
        byte[] liveZeroRef = Convert.FromHexString("0500000000000054B43F1D00000000");
        var req1 = LocalPotionPackets.Read(liveZeroRef);
        Check.Equal((ushort)5, req1.Slot);
        Check.Equal((byte)0, req1.List);
        Check.Equal(0u, req1.NativeReference);
        Check.Equal(490714196u, req1.TemplateId);
        Check.Equal(0u, req1.Reserved);

        // Nonzero trailing reserved dword (DNF.exe 0x144694dcb)
        byte[] nonZeroReserved = Convert.FromHexString("0500000100000054B43F1D01000000");
        var req2 = LocalPotionPackets.Read(nonZeroReserved);
        Check.Equal(1u, req2.NativeReference);
        Check.Equal(1u, req2.Reserved);
        return Task.CompletedTask;
    }

    private static Task Communicator110Action236()
    {
        const string comm110 = """
            [name]
            `飞艇通信器`
            [grade]
            1
            [rarity]
            2
            [usable job]
            `[all]`
            [/usable job]
            [attach type]
            `[trade delete]`
            [minimum level]
            93
            [stack limit]
            1
            [cool time]
            3000
            [stackable type]
            `[unlimited waste]` 0
            [action type]
            `[move to airship]`
            [use action packet]
            1
            [action usable place]
            `[village]`
            [disable special channel]
            1
            """;

        Check.True(LocalCommunicatorResources.SupportsItem(10312154, comm110, SampleHash, isClient110: true));
        Check.True(!LocalCommunicatorResources.SupportsItem(10312154, comm110, SampleHash, isClient110: false));

        var req236 = new LocalCommunicatorCommand(65, 0, 0, LocalCommunicatorRules.Client110Action, 0, 0);
        Check.True(LocalCommunicatorRules.ValidRequest(req236));
        var req239 = new LocalCommunicatorCommand(65, 0, 0, LocalCommunicatorRules.Action, 0, 0);
        Check.True(LocalCommunicatorRules.ValidRequest(req239));
        return Task.CompletedTask;
    }

    private static Task GuideMoveAnySourceTown()
    {
        var account = CreateAccount();
        var character = account.Selected!;
        ImmutableArray<SeriaWarpCatalog.Warp> warps =
        [
            new SeriaWarpCatalog.Warp(143, 2, 5, 1, null, 549, 298, 0, 0) { SourceTown = 38, SourceArea = 1, AnySourceTown = true },
            new SeriaWarpCatalog.Warp(39, 0, 5, 1, null, 100, 100, 0, 0) { SourceTown = 2, SourceArea = 0, AnySourceTown = false }
        ];

        // AnySourceTown=true allows warping to (143,2) from any town/area (e.g. 11/0 or 39/0)
        Check.True(SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(11, 0, 0, 0, 0), new LocalTownPoint(143, 2, 549, 298, 0), 5));
        Check.True(SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(39, 0, 0, 0, 0), new LocalTownPoint(143, 2, 549, 298, 0), 5));

        // AnySourceTown=false still strictly matches source town/area
        Check.True(SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(2, 0, 0, 0, 0), new LocalTownPoint(39, 0, 100, 100, 0), 5));
        Check.True(!SeriaWarpCatalog.Allows(warps, character, new LocalTownPoint(11, 0, 0, 0, 0), new LocalTownPoint(39, 0, 100, 100, 0), 5));
        return Task.CompletedTask;
    }

    private sealed class StubMidsummerCatalog(LocalMidsummer2021Definition def) : ILocalMidsummer2021Catalog
    {
        public LocalMidsummer2021Definition Get() => def;
    }

    private static Task FestivalLotteryFullBagMailFallback()
    {
        var account = CreateAccount();
        var ticketTpl = StackableTemplate(490715001, 65, 120, 9999, common: true);
        var rewardTpl = StackableTemplate(490715002, 65, 120, 1);
        var fillerTpl = StackableTemplate(490715099, 65, 120, 1);

        // Fill all quick slots (3..8) and all 56 consumable bag slots (65..120) so bag cannot receive rewardTpl
        var items = ImmutableArray.CreateBuilder<LocalItemAsset>();
        items.Add(StackableAsset(ticketTpl, LocalItemRules.CommonInventoryLocation, 0, 5));
        for (ushort s = 3; s <= 8; s++)
            items.Add(StackableAsset(fillerTpl, 0, s, 1));
        for (ushort s = 65; s <= 120; s++)
            items.Add(StackableAsset(fillerTpl, 0, s, 1));

        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = items.ToImmutable(),
            BagExpansion = 24,
            AccountRevision = 1
        };

        var def = new LocalMidsummer2021Definition(
            ResourceHash: SampleHash,
            Ticket: ticketTpl,
            TicketCount: 1,
            OrdinaryWeight: 100,
            SpecialWeight: 0,
            GainChanceType: 0,
            ChanceRewardType: 1,
            ChanceLimit: 5,
            Rewards: [new(1, 0, rewardTpl, 1)],
            CompleteReward: rewardTpl,
            CompleteCount: 1)
        {
            IsClient110Event2024 = true,
            CategoryWeights = ImmutableDictionary<byte, uint>.Empty.Add(0, 100),
            ChancePointGains = ImmutableDictionary<byte, byte>.Empty.Add(0, 1),
            CompleteRewards = [new(rewardTpl, 1)],
            ResetLimit = 1
        };

        var catalog = new StubMidsummerCatalog(def);
        var cmd = new LocalMidsummer2021Command(1, 0);
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var plan = LocalMidsummer2021Rules.Plan(account, before, cmd, catalog, nowMs, _ => 0u);

        Check.True(plan.MailDelivered);
        Check.Equal(1, plan.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(rewardTpl.TemplateId, plan.Character.Gameplay.Mailbox.Mails[0].Attachments[0].Asset.Template.TemplateId);
        // ValidatePlan must succeed identically for the mail fallback proof
        LocalMidsummer2021Rules.ValidatePlan(account, before, plan);
        return Task.CompletedTask;
    }

    private sealed class FreeShopCommerceCatalog(LocalNpcOffer offer) : ILocalCommerceCatalog
    {
        public bool AllowsAccountCargoPurchaseMaterials => true;
        public LocalNpcOffer ResolveNpc(LocalCharacter character, uint npc, uint shop, uint template) => offer;
        public LocalNpcOffer ResolveDungeonNpc(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint npc, uint shop, uint template) => throw new NotImplementedException();
        public LocalNpcOffer ResolveSummonedDelilah(LocalCharacter character, LocalDungeonDefinition dungeon, LocalDungeonRoom room, uint template) => throw new NotImplementedException();
        public void RequireNpc(LocalCharacter character, uint npc) { }
        public void RequireSale(LocalCharacter character, uint npc, uint shop) { }
        public void RequireDisassembly(LocalCharacter character, uint npc) { }
        public uint SalePrice(uint template) => 10;
        public IReadOnlyDictionary<uint, uint> DisassemblyRewards(uint template, Random? random = null) => ImmutableDictionary<uint, uint>.Empty;
        public IReadOnlyDictionary<uint, uint> NpcDisassemblyRewards(uint template) => ImmutableDictionary<uint, uint>.Empty;
        public LocalCashOffer ResolveCash(LocalCharacter character, uint commodity) => throw new NotImplementedException();
        public LocalCashPackageOffer ResolvePackage(uint template) => throw new NotImplementedException();
        public LocalAccountCargoDefinition? AccountCargo => null;
    }

    private static Task FreeLimitedNpcPurchase()
    {
        var account = CreateAccount();
        var product = StackableTemplate(490713188, 65, 120, 10);
        var limit = new LocalNpcPurchaseLimit(Account: true, LocalCashPurchasePeriod.Lifetime, 1);
        var offer = new LocalNpcOffer(490713188, 0, false)
        {
            Purchase = new LocalNpcPurchaseDefinition(product, [], limit, 1)
        };
        var catalog = new FreeShopCommerceCatalog(offer);
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Gold = 0,
            BagExpansion = 24,
            AccountRevision = 1
        };

        var buy = new LocalNpcBuyCommand(1, 490713188, 1, 400001466, 400000259);
        var now = DateTimeOffset.UtcNow;
        var plan = LocalNpcPurchaseRules.Plan(account, before, new LocalNpcPurchaseProof(buy, now, 0), catalog);
        Check.Equal(1u, LocalItemRules.All(plan.Assets).Single(i => i.Template.TemplateId == 490713188).Count);
        Check.Equal(0L, plan.Assets.Gold);

        // Second purchase must be rejected by account accumulate limit 1
        var afterAccount = LocalAssetsRules.ProposedGameplayAccount(account, before, account.Selected!, plan.Assets);
        var afterAssets = plan.Assets with
        {
            Revision = afterAccount.Selected!.Revision,
            Items = plan.Assets.Items.Select(i => i.InstanceId == Guid.Empty ? i with { InstanceId = Guid.NewGuid() } : i).ToImmutableArray()
        };
        Check.Throws<InvalidDataException>(() =>
            LocalNpcPurchaseRules.Plan(afterAccount, afterAssets, new LocalNpcPurchaseProof(buy, now, 0), catalog));
        return Task.CompletedTask;
    }

    private static Task MultiListSaleAndEmblems()
    {
        // Live cloud C22 frame selling pet artifact (list=7, slot=168, count=1, checksum=353)
        byte[] petArtifactSale = Convert.FromHexString("E8030000E80300000107A8000100000061010000");
        // 100-cap default must reject list=7
        Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadSale(petArtifactSale));

        // 110CN mode must accept list=7 pet artifact (160..215)
        var parsed = LocalCommercePackets.ReadSale(petArtifactSale, allowClient110Lists: true);
        Check.Equal(1, parsed.Rows.Length);
        Check.Equal((byte)7, parsed.Rows[0].List);
        Check.Equal((ushort)168, parsed.Rows[0].Slot);
        Check.Equal(1u, parsed.Rows[0].Count);

        // 110CN mode must also accept emblem slots (list=0, slot=350)
        var w = new PacketWriter(20).U32(1000).U32(1000).U8(1).U8(0).U16(350).U32(2).U32((0u + 350u + 2u) * 2u);
        byte[] emblemSale = w.Bytes();
        Check.Throws<ProtocolException>(() => LocalCommercePackets.ReadSale(emblemSale));
        var parsedEmblem = LocalCommercePackets.ReadSale(emblemSale, allowClient110Lists: true);
        Check.Equal((ushort)350, parsedEmblem.Rows[0].Slot);
        return Task.CompletedTask;
    }

    private sealed class EmptyTemplates : ILocalItemTemplates, ILocalInventoryDiscardCatalog
    {
        public LocalItemTemplate? Get(uint template) => null;
        public LocalInventoryDiscardDefinition? GetDiscard(uint template) => null;
    }

    private static Task SpecialListDiscardAndAck18List()
    {
        // ACK18 must encode list=7 (protobuf field 1 = tag 0x08, val 0x07) instead of hardcoded 0
        byte[] ack7 = LocalInventoryDiscardPackets.Accepted([new LocalDiscardRow(1, 162, 5000001, 1)], list: 7);
        Check.Equal((byte)1, ack7[0]);
        Check.Equal((byte)8, ack7[5]);
        Check.Equal((byte)7, ack7[6]);

        byte[] ack0 = LocalInventoryDiscardPackets.Accepted([new LocalDiscardRow(1, 10, 5000001, 1)]);
        Check.Equal((byte)8, ack0[5]);
        Check.Equal((byte)0, ack0[6]);

        // Discard list=7 pet artifact from SpecialAssets and verify ValidateGameplayPlan(allowSpecialRemoval: true)
        var artifact = PetArtifactAsset(5000001, 162);
        var account = CreateAccount(special: new LocalSpecialAssetsState([artifact]));
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            BagExpansion = 24,
            AccountRevision = 1
        };

        var cmd = new LocalInventoryDiscardCommand(1, 7, 0, 0, [new LocalInventoryDiscardLine(1, 162, 5000001, 1)])
        {
            AllowClient110Lists = true
        };
        var next = LocalInventoryDiscardRules.PlanWithCharacter(account, before, cmd, new EmptyTemplates(), out var nextChar);
        Check.Equal(0, nextChar.Gameplay.SpecialAssets.Items.Length);

        // Must pass ValidateGameplayPlan when allowSpecialRemoval=true, and reject when allowSpecialRemoval=false
        LocalAssetsRules.ValidateGameplayPlan(account, before, nextChar, next, allowSpecialRemoval: true);
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(account, before, nextChar, next, allowSpecialRemoval: false));
        return Task.CompletedTask;
    }

    private static Task ItemLockDropAndLimitCubeEndToEnd()
    {
        // 1. Codec Trim verification using live cloud decrypted frames
        byte[] raw47 = Convert.FromHexString("C002680107A200010000000000000000");
        byte[] trimmed47 = Client110PacketCodec.TrimKnownC2SPadding(1, 47, raw47);
        Check.Equal(11, trimmed47.Length);
        var dropReq = Client110ItemLockPackets.ReadDropItem(trimmed47);
        Check.Equal((ushort)0x02C0, dropReq.X);
        Check.Equal((ushort)0x0168, dropReq.Y);
        Check.Equal((byte)7, dropReq.List);
        Check.Equal((ushort)162, dropReq.Slot);
        Check.Equal(1u, dropReq.Count);

        byte[] raw267 = Convert.FromHexString("0031000000000000");
        byte[] trimmed267 = Client110PacketCodec.TrimKnownC2SPadding(1, 267, raw267);
        Check.Equal(3, trimmed267.Length);
        var lockReq = Client110ItemLockPackets.ReadLockRequest(trimmed267);
        Check.Equal((byte)0, lockReq.List);
        Check.Equal((ushort)49, lockReq.Slot);

        byte[] raw338 = Convert.FromHexString("0D00358FDC175F00FF00000000000000");
        byte[] trimmed338 = Client110PacketCodec.TrimKnownC2SPadding(1, 338, raw338);
        Check.Equal(9, trimmed338.Length);
        var cubeReq = Client110ItemLockPackets.ReadUseLimitCube(trimmed338);
        Check.Equal((ushort)13, cubeReq.SourceSlot);
        Check.Equal(400330549u, cubeReq.SourceTemplateId);
        Check.Equal((ushort)95, cubeReq.TargetSlot);
        Check.Equal((byte)0xFF, cubeReq.Flag);

        // 2. Wire layout redlines (ACK267 4B/3B, ACK268 8B/7B asymmetric fail, ACK269 4B/3B, N251, N252, ACK47 8B/3B, ACK338 3B)
        Check.Equal(4, Client110ItemLockPackets.LockAccepted4(0, 49).Length);
        Check.Equal(3, Client110ItemLockPackets.LockRejected3().Length);
        Check.Equal(8, Client110ItemLockPackets.UnlockAccepted8(0, 49, 1796500000).Length);
        Check.Equal(7, Client110ItemLockPackets.UnlockRejected7(0x11, 0).Length);
        Check.Equal(4, Client110ItemLockPackets.UnlockCancelAccepted4(0, 49).Length);
        Check.Equal(3, Client110ItemLockPackets.UnlockCancelRejected3().Length);
        Check.Equal(3, Client110ItemLockPackets.ItemUnlockNotice(0, 49).Length);
        Check.Equal(8, Client110ItemLockPackets.DropItemAccepted8(7, 162, 1).Length);
        Check.Equal(3, Client110ItemLockPackets.DropItemRejected3().Length);
        Check.Equal(3, Client110ItemLockPackets.UseLimitCubeRejected3().Length);

        byte[] n251 = Client110ItemLockPackets.ItemLockListNotice([
            new Client110ItemLockEntry(0, 49, 1),
            new Client110ItemLockEntry(7, 162, 2, 1796500060u)
        ]);
        // 2B count + (1+2+1=4B for state=1) + (1+2+1+4=8B for state=2) = 14B
        Check.Equal(14, n251.Length);
        Check.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(n251.AsSpan(0, 2)));
        Check.Equal(1796500060u, BinaryPrimitives.ReadUInt32LittleEndian(n251.AsSpan(10, 4)));

        // 3. Domain state machine + persistence validation guards (ordinary & special)
        var artifact = PetArtifactAsset(5000001, 162);
        var account = CreateAccount(special: new LocalSpecialAssetsState([artifact]));
        var potionTpl = StackableTemplate(490714196, 65, 120, 100);
        var potion = StackableAsset(potionTpl, 0, 65, 10);
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = [potion],
            BagExpansion = 24,
            AccountRevision = 1
        };

        long t0 = 1796500000;
        // Lock ordinary item
        var (lockedAssets, _, _) = LocalItemLockRules.PlanOrdinary(account, before, new LocalClient110ItemLockCommand(0, 65, LocalItemLockOperation.Lock, t0));
        Check.True(LocalItemRules.All(lockedAssets).Single().Attributes.Locked);
        Check.True(LocalAssetsRules.ConservesMoveQuantities(account, before, lockedAssets));
        LocalAssetsRules.ValidateGameplayPlan(account, before, account.Selected!, lockedAssets);

        // Request unlock -> UnlockAt = t0 + 60
        var acc1 = LocalAssetsRules.ProposedGameplayAccount(account, before, account.Selected!, lockedAssets);
        var (unlockingAssets, unlockAt, immediate) = LocalItemLockRules.PlanOrdinary(acc1, lockedAssets, new LocalClient110ItemLockCommand(0, 65, LocalItemLockOperation.Unlock, t0));
        Check.True(!immediate);
        Check.Equal(t0 + LocalItemLockRules.UnlockDelaySeconds, unlockAt);
        LocalAssetsRules.ValidateGameplayPlan(acc1, lockedAssets, acc1.Selected!, unlockingAssets);

        // Cancel unlock -> still locked, UnlockAt = null
        var acc2 = LocalAssetsRules.ProposedGameplayAccount(acc1, lockedAssets, acc1.Selected!, unlockingAssets);
        var (canceledAssets, cancelAt, _) = LocalItemLockRules.PlanOrdinary(acc2, unlockingAssets, new LocalClient110ItemLockCommand(0, 65, LocalItemLockOperation.CancelUnlock, t0 + 10));
        Check.True(cancelAt is null);
        Check.True(LocalItemRules.All(canceledAssets).Single().Attributes.Locked);
        LocalAssetsRules.ValidateGameplayPlan(acc2, unlockingAssets, acc2.Selected!, canceledAssets);

        // Lock special pet artifact and expire after unlock delay
        var acc3 = LocalAssetsRules.ProposedGameplayAccount(acc2, unlockingAssets, acc2.Selected!, canceledAssets);
        var (lockedSpecialChar, _, _) = LocalItemLockRules.PlanSpecial(acc3, canceledAssets, new LocalClient110ItemLockCommand(7, 162, LocalItemLockOperation.Lock, t0));
        LocalAssetsRules.ValidateGameplayPlan(acc3, canceledAssets, lockedSpecialChar, canceledAssets);

        var acc4 = LocalAssetsRules.ProposedGameplayAccount(acc3, canceledAssets, lockedSpecialChar, canceledAssets);
        var assets4 = canceledAssets with { Revision = acc4.Selected!.Revision };
        var (unlockingSpecialChar, specialUnlockAt, _) = LocalItemLockRules.PlanSpecial(acc4, assets4, new LocalClient110ItemLockCommand(7, 162, LocalItemLockOperation.Unlock, t0));
        Check.Equal(t0 + LocalItemLockRules.UnlockDelaySeconds, specialUnlockAt);
        LocalAssetsRules.ValidateGameplayPlan(acc4, assets4, unlockingSpecialChar, assets4);

        var acc5 = LocalAssetsRules.ProposedGameplayAccount(acc4, assets4, unlockingSpecialChar, assets4);
        var assets5 = assets4 with { Revision = acc5.Selected!.Revision };
        var (expiredChar, expiredAssets, unlockedSlots) = LocalItemLockRules.PlanExpire(acc5, assets5, t0 + LocalItemLockRules.UnlockDelaySeconds + 1);
        Check.Equal(1, unlockedSlots.Length);
        Check.Equal(((byte)7, (ushort)162), unlockedSlots[0]);
        Check.True(!expiredChar.Gameplay.SpecialAssets.Items[0].Attributes.Locked);
        LocalAssetsRules.ValidateGameplayPlan(acc5, assets5, expiredChar, expiredAssets);
        return Task.CompletedTask;
    }

    private static Task LockedMaterialAcquisitionStacksAndPreservesLocks()
    {
        var matTpl = StackableTemplate(10332475, first: 121, last: 176, stackLimit: 100);
        var account = CreateAccount();
        long t0 = 1796500000;

        // 1. 物品安全锁（含解锁倒计时）+ 整理锁双锁材料，再次获取自动堆叠且保留原锁
        var rawSortLocked = new byte[119];
        rawSortLocked[LocalInventorySortRules.Client110BagSortLockOffset] = 1;
        var lockedMat = new LocalItemAsset(
            Guid.NewGuid(),
            matTpl,
            Count: 25,
            Location: 0,
            Slot: 125,
            Attributes: new LocalItemAttributes(0, 0, Locked: true) { UnlockAt = t0 + 60 },
            Raw119: rawSortLocked.ToImmutableArray(),
            Detail: []);
        var before = new LocalAssetsSnapshot(account.OwnerGuid, account.Epoch, account.Selected!.Id, 1, [])
        {
            Items = [lockedMat],
            BagExpansion = 24,
            AccountRevision = 1
        };

        var grant1 = new LocalAssetGrant(matTpl, 30, new LocalItemAttributes(0, 0));
        var after1 = LocalAssetMutations.PlanGrant(account, before, grant1);
        LocalAssetsRules.ValidateGameplayPlan(account, before, account.Selected!, after1);
        var rows1 = LocalItemRules.All(after1);
        Check.Equal(1, rows1.Length);
        Check.Equal(lockedMat.InstanceId, rows1[0].InstanceId);
        Check.Equal((ushort)125, rows1[0].Slot);
        Check.Equal(55u, rows1[0].Count);
        Check.True(rows1[0].Attributes.Locked);
        Check.Equal(t0 + 60, rows1[0].Attributes.UnlockAt);
        Check.Equal((byte)1, rows1[0].Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        // 2. 溢出单格上限时，原锁格补满 100，溢出部分落入新空格且不带锁
        var acc2 = LocalAssetsRules.ProposedGameplayAccount(account, before, account.Selected!, after1);
        var assets2 = after1 with { Revision = acc2.Selected!.Revision };
        var after2 = LocalAssetMutations.PlanGrant(acc2, assets2, new LocalAssetGrant(matTpl, 60, new LocalItemAttributes(0, 0)));
        LocalAssetsRules.ValidateGameplayPlan(acc2, assets2, acc2.Selected!, after2);
        var rows2 = LocalItemRules.All(after2).OrderBy(r => r.Slot).ToArray();
        Check.Equal(2, rows2.Length);
        var origRow = rows2.Single(r => r.InstanceId == lockedMat.InstanceId);
        var spillRow = rows2.Single(r => r.InstanceId != lockedMat.InstanceId);
        Check.Equal(100u, origRow.Count);
        Check.True(origRow.Attributes.Locked);
        Check.Equal((byte)1, origRow.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);
        Check.Equal(15u, spillRow.Count);
        Check.True(!spillRow.Attributes.Locked);
        Check.Equal((byte)0, spillRow.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        // 3. 满包状态下有未满的加锁材料，再次获取不超过余量时可成功堆叠不报满包
        var fillerTpl = StackableTemplate(10332499, first: 121, last: 176, stackLimit: 100);
        var fullItems = new List<LocalItemAsset> { lockedMat };
        for (ushort s = 121; s <= 176; s++)
        {
            if (s == lockedMat.Slot) continue;
            fullItems.Add(StackableAsset(fillerTpl, 0, s, 1));
        }
        var fullBagBefore = before with { Items = fullItems.ToImmutableArray() };
        var fullBagAfter = LocalAssetMutations.PlanGrant(account, fullBagBefore, new LocalAssetGrant(matTpl, 10, new LocalItemAttributes(0, 0)));
        LocalAssetsRules.ValidateGameplayPlan(account, fullBagBefore, account.Selected!, fullBagAfter);
        Check.Equal(35u, LocalItemRules.All(fullBagAfter).Single(r => r.InstanceId == lockedMat.InstanceId).Count);

        // 4. 不同期限的同款材料严格不混叠
        var timedTpl = new LocalItemTemplate(10332476, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 100, 0, 1, ushort.MaxValue, SampleHash)
        {
            PvfGiftItem = true,
            RelativeLifetimeSeconds = 86400
        };
        var rawExp1 = new byte[119];
        BinaryPrimitives.WriteInt32LittleEndian(rawExp1.AsSpan(56, 4), (int)(t0 + 1000));
        var lockedTimed = new LocalItemAsset(
            Guid.NewGuid(), timedTpl, 5, 0, 121,
            new LocalItemAttributes(0, 0, ExpiresAt: (int)(t0 + 1000), Locked: true),
            rawExp1.ToImmutableArray(), []);
        var rawExp2 = new byte[119];
        BinaryPrimitives.WriteInt32LittleEndian(rawExp2.AsSpan(56, 4), (int)(t0 + 5000));
        var timedBefore = before with { Items = [lockedTimed] };
        var timedAfter = LocalAssetMutations.PlanGrant(account, timedBefore,
            new LocalAssetGrant(timedTpl, 3, new LocalItemAttributes(0, 0, ExpiresAt: (int)(t0 + 5000)), rawExp2.ToImmutableArray()));
        LocalAssetsRules.ValidateGameplayPlan(account, timedBefore, account.Selected!, timedAfter);
        Check.Equal(2, LocalItemRules.All(timedAfter).Length);

        // 5. 邮件附件领取：未加锁附件自动堆叠进背包中已加安全锁+整理锁的同款材料并通过完整邮件校验
        var mailAsset = StackableAsset(matTpl, 0, 121, 12);
        var mail = new LocalMail(
            MailId: 9001,
            DeliveryKey: "test-locked-stack-mail:1",
            Fingerprint: SampleHash,
            Sender: "System",
            Title: "Reward",
            Body: "Stack into locked",
            Gold: 0,
            Created: (uint)t0,
            Attachments: [new LocalMailAttachment(ClaimId: 1, Asset: mailAsset, Claimed: false)],
            Read: false,
            Saved: false,
            Deleted: false,
            GoldClaimed: true);
        var mailChar = account.Selected! with
        {
            Gameplay = account.Selected.Gameplay with
            {
                Mailbox = new LocalMailboxState(
                    [mail],
                    ImmutableDictionary<string, LocalMailDeliveryReceipt>.Empty.Add(
                        mail.DeliveryKey, new LocalMailDeliveryReceipt(mail.Fingerprint, mail.MailId)))
            }
        };
        var mailAccount = account with { Characters = [mailChar], Selected = mailChar };
        var (mailAfterAssets, targets) = LocalAssetMutations.PlanMailTransfer(mailAccount, before, mailAsset);
        Check.Equal(1, targets.Length);
        Check.Equal(lockedMat.InstanceId, targets[0].InstanceId);
        Check.Equal(12u, targets[0].Count);
        var claimedMail = mail with { Read = true, Attachments = [mail.Attachments[0] with { Claimed = true }] };
        var claimedChar = mailChar with
        {
            Gameplay = mailChar.Gameplay with
            {
                Mailbox = mailChar.Gameplay.Mailbox with
                {
                    Mails = [claimedMail],
                    ClaimTransfers = ImmutableDictionary<long, LocalMailTransferReceipt>.Empty.Add(
                        1, new LocalMailTransferReceipt(1, mailAsset, targets))
                }
            }
        };
        LocalAssetsRules.ValidateGameplayPlan(mailAccount, before, claimedChar, mailAfterAssets);
        var mergedMailRow = LocalItemRules.All(mailAfterAssets).Single();
        Check.Equal(37u, mergedMailRow.Count);
        Check.True(mergedMailRow.Attributes.Locked);
        Check.Equal((byte)1, mergedMailRow.Raw119[LocalInventorySortRules.Client110BagSortLockOffset]);

        // 6. 特殊保留资产（非 SupportedNew，带 Detail）即使加锁仍严格禁止被增发复制
        var specialLocked = lockedMat with { Detail = [1, 2, 3] };
        var specialBefore = before with { Items = [specialLocked] };
        var forgedAfter = specialBefore with { Items = [specialLocked with { Count = specialLocked.Count + 1 }] };
        Check.Throws<InvalidDataException>(() =>
            LocalAssetsRules.ValidateGameplayPlan(account, specialBefore, account.Selected!, forgedAfter));

        return Task.CompletedTask;
    }

    private static Task RealClient110PvfVerification()
    {
        if (!File.Exists(Client110PvfPath) || !File.Exists(Client110ProfilePath))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(
            Client110PvfPath,
            clientProfilePath: Client110ProfilePath,
            budgetPolicy: ResourceBudgetPolicy.Client110);

        // 1. P0-1: ContainerCouponCatalog must prepare non-empty set despite missing 10007903
        var coupons = new LocalPvfContainerCouponCatalog(provider);
        coupons.Prepare();
        Check.True(coupons.Templates.Any());
        Check.True(coupons.Source(10008055) is not null);

        // 2. P0-2: All 6 White Sea ordinary dungeons (100003306..100003311) must resolve Warps > 0 from top-level blocks
        var dgnIndex = provider.ReadIndex("dungeon", 1024 * 1024).Entries;
        for (uint id = 100003306u; id <= 100003311u; id++)
        {
            Check.True(dgnIndex.TryGetValue(id, out string? relPath));
            string fullText = provider.ReadText(relPath!, 1024 * 1024);
            var warps = LocalDungeonCatalog.ParseMazeWarpsOrGlobal("", fullText, 16, 16);
            Check.True(warps.Length > 0);
        }

        // 3. P1-7: Communicator 10312154 must prepare cleanly in 110CN mode
        var templates = new LocalPvfItemTemplates(provider);
        templates.Prepare([10312154u]);
        var commTemplate = templates.Get(10312154u);
        Check.True(commTemplate is not null);

        return Task.CompletedTask;
    }
}
