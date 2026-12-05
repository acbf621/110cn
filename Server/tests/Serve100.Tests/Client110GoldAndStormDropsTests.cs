using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110GoldAndStormDropsTests
{
    private static readonly string Hash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN normal dungeons, Storm Castle and Storm's Wrath scale ground and card gold strictly 3x without affecting level 100 or Storm Lane",
            Client110GoldMultiplier3xAsync);
        yield return ("110CN Storm Castle Normal/Adventure drop exact PVF-displayed materials and pet artifacts without 105 epics or Dark Eye Batteries",
            StormCastleDropsMatchDisplayAsync);
        yield return ("110CN Storm's Wrath Weekly/Normal drop PVF-displayed reinforcement/refining/growth materials alongside 105 epics and batteries",
            StormWrathDropsMatchDisplayAsync);
        yield return ("110CN Storm Lane drops both Iolite and Time's Guide Stone while preserving legacy 100 Iolite-only compatibility",
            StormLaneGuideStoneCompatibilityAsync);
        yield return ("110CN real PVF verifies Storm Castle/Wrath clear-reward restoration, 3x gold, 39 pet artifacts and Storm Lane Guide Stone",
            RealPvfEndToEndVerificationAsync);
    }

    private static LocalItemTemplate StackTemplate(uint id, bool gift = false)
        => new(id, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 999_999u, 0, 1, ushort.MaxValue, Hash) { PvfGiftItem = gift };

    private static LocalItemTemplate EpicTemplate(uint id)
        => new(id, LocalItemKind.Equipment, 9, 64, 13, 1u, 35, 105, ushort.MaxValue, Hash);

    private static LocalSpecialTemplate PetArtifactTemplate(uint id, ushort slot = 27)
        => new(id, LocalSpecialItemKind.PetArtifact, slot, 45, 1, ushort.MaxValue, Hash) { InitialSealed = true };

    private static LocalDungeonState MakeRun(uint dungeonId, byte difficulty, LocalDungeonRoom room, bool disableClear = false)
    {
        var def = new LocalDungeonDefinition(dungeonId, 110, 0, 0, 0, room)
        {
            Difficulty = difficulty,
            BasisLevel = 140,
            Rooms = [room],
            HasClient110DropGroups = true,
            DisableClearReward = disableClear,
            ResourceHash = Hash
        };
        return LocalDungeonState.Empty with
        {
            RunId = Guid.NewGuid(),
            Seed = 20261204u,
            Phase = LocalDungeonPhase.Ready,
            Definition = def,
            Room = room,
            ActorFirst = 402
        };
    }

    private static LocalClient110EpicDropCatalog.StormDropTemplates BuildStormTemplates()
        => new(
            DimensionalStormFragment: StackTemplate(LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId, gift: true),
            Beryl: StackTemplate(LocalClient110EpicDropCatalog.BerylTemplateId),
            HarmoniousCrystal: StackTemplate(LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId),
            GoldenBeryl: StackTemplate(LocalClient110EpicDropCatalog.GoldenBerylTemplateId),
            UntradableGoldenBeryl: StackTemplate(LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId),
            CondensedBeryl: StackTemplate(LocalClient110EpicDropCatalog.CondensedBerylTemplateId),
            ShiningHarmoniousCrystal: StackTemplate(LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId),
            CondensedMistCore: StackTemplate(LocalClient110EpicDropCatalog.CondensedMistCoreTemplateId),
            FlawlessMistCore: StackTemplate(LocalClient110EpicDropCatalog.FlawlessMistCoreTemplateId),
            StormCastleRareArtifacts: [PetArtifactTemplate(100950226u, 27), PetArtifactTemplate(100960227u, 28)],
            StormCastleUniqueArtifacts: [PetArtifactTemplate(100950236u, 27), PetArtifactTemplate(400970033u, 29)]);

    private static Task Client110GoldMultiplier3xAsync()
    {
        Check.Equal(3u, LocalClient110GoldRewards.GoldMultiplier);

        var boss = new LocalDungeonMonster(900001u, 110, 3, true);
        var room = new LocalDungeonRoom(0, 0, 100001u, [boss]);

        uint[] boosted =
        [
            100002950u, 100002951u, 100002965u, 100002969u, 100002962u, 400001565u, // 110 白图
            100003306u, 100003311u,                                                 // 神界白图
            400002192u, 400002193u,                                                 // 风暴幽城
            100003221u, 100003220u, 100003294u, 100003295u, 100003296u, 100003297u  // 风暴逆鳞
        ];
        uint[] unaffected = [3u, 100000003u, 100000139u, 100002627u, 100003305u, 100003312u];

        foreach (uint id in boosted)
        {
            Check.True(LocalClient110GoldRewards.Supported(id), $"Expected 110 gold boost for {id}");
            Check.True(!LocalStormLaneRules.Supported(id), $"110 gold boost must be disjoint from Storm Lane for {id}");

            var run = MakeRun(id, 0, room);
            var ground = ImmutableArray.Create(new LocalDungeonDropReward(1234u), new LocalDungeonDropReward(0, StackTemplate(10327281u)));
            var scaledGround = LocalClient110GoldRewards.GoldRewards(run, ground);
            Check.Equal(3702u, scaledGround[0].Gold);
            Check.Equal(0u, scaledGround[1].Gold);

            var free = new LocalDungeonCardRewardPlan(LocalDungeonCardRewardCatalog.Policy, Hash, 10_000u, []);
            var scaledFree = LocalClient110GoldRewards.Apply(run, free)!;
            Check.Equal(30_000u, scaledFree.Gold);
            Check.True(scaledFree.ResourceHash != free.ResourceHash);
            LocalDungeonSettlementRules.ValidateFreePlan(scaledFree);

            var paid = new LocalDungeonPaidCardRewardPlan(LocalDungeonCardRewardCatalog.Policy, Hash, 5_000u, 20_000u, []);
            var scaledPaid = LocalClient110GoldRewards.Apply(run, paid)!;
            Check.Equal(60_000u, scaledPaid.Gold);
            LocalDungeonSettlementRules.ValidatePaidPlan(scaledPaid);
        }

        foreach (uint id in unaffected)
        {
            Check.True(!LocalClient110GoldRewards.Supported(id), $"Unexpected 110 gold boost for {id}");
            var run = MakeRun(id, 0, room);
            var ground = ImmutableArray.Create(new LocalDungeonDropReward(1234u));
            Check.Equal(1234u, LocalClient110GoldRewards.GoldRewards(run, ground)[0].Gold);
            var free = new LocalDungeonCardRewardPlan(LocalDungeonCardRewardCatalog.Policy, Hash, 10_000u, []);
            Check.Equal(10_000u, LocalClient110GoldRewards.Apply(run, free)!.Gold);
        }

        return Task.CompletedTask;
    }

    private static Task StormCastleDropsMatchDisplayAsync()
    {
        var epic = EpicTemplate(100090001u);
        var battery = StackTemplate(LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, gift: true);
        var efficient = StackTemplate(LocalClient110EpicDropCatalog.EfficientDarkEyeBatteryTemplateId, gift: true);
        var mistCore = StackTemplate(LocalClient110EpicDropCatalog.MistCoreTemplateId);
        var catalog = LocalClient110EpicDropCatalog.Parse(
            [epic], [], null, battery, efficient, null, null, null, mistCore, BuildStormTemplates());

        var boss = new LocalDungeonMonster(999901u, 140, 3, true);
        var trash = new LocalDungeonMonster(999902u, 140, 0, true);
        var room = new LocalDungeonRoom(0, 0, 400006949u, [trash, boss]);

        // 1) 普通风暴幽城 (400002192): 仅掉落普通展示材料，不掉 105 史诗/宠物装备/储能器
        var normalAllowed = new HashSet<uint>
        {
            LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId,
            LocalClient110EpicDropCatalog.BerylTemplateId,
            LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId,
            LocalClient110EpicDropCatalog.GoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.FlawlessMistCoreTemplateId,
            LocalClient110EpicDropCatalog.MistCoreTemplateId
        };
        var normalSeen = new HashSet<uint>();
        int trashFragmentHits = 0;
        for (uint seed = 0; seed < 80; seed++)
        {
            var run = MakeRun(400002192u, 0, room) with { Seed = seed + 1 };
            var bossDrops = catalog.Roll(run, 403, boss, false);
            Check.True(!bossDrops.IsEmpty);
            foreach (var r in bossDrops)
            {
                LocalDungeonDropRules.ValidateReward(r);
                Check.True(r.Artifact is null, "Normal Storm Castle must not drop pet artifacts");
                Check.True(r.Template is not null && normalAllowed.Contains(r.Template.TemplateId),
                    $"Unexpected normal Storm Castle item {r.Template?.TemplateId}");
                normalSeen.Add(r.Template!.TemplateId);
            }
            var trashDrops = catalog.Roll(run, 402, trash, false);
            foreach (var r in trashDrops)
            {
                LocalDungeonDropRules.ValidateReward(r);
                Check.Equal(LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId, r.Template!.TemplateId);
                trashFragmentHits++;
            }
        }
        Check.True(normalAllowed.All(normalSeen.Contains), "Normal Storm Castle must drop all PVF-displayed materials");
        Check.True(trashFragmentHits > 0, "Normal Storm Castle monsters must drop Dimensional Storm Fragments");

        // 2) 冒险风暴幽城 (400002193): 仅掉落冒险展示材料 + 稀有/神器宠物装备，不掉 105 史诗/储能器
        var advAllowedMats = new HashSet<uint>
        {
            LocalClient110EpicDropCatalog.DimensionalStormFragmentTemplateId,
            LocalClient110EpicDropCatalog.CondensedBerylTemplateId,
            LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId,
            LocalClient110EpicDropCatalog.GoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId,
            LocalClient110EpicDropCatalog.CondensedMistCoreTemplateId,
            LocalClient110EpicDropCatalog.MistCoreTemplateId
        };
        var advSeenMats = new HashSet<uint>();
        int rareArtifactHits = 0, uniqueArtifactHits = 0;
        for (uint seed = 0; seed < 120; seed++)
        {
            var run = MakeRun(400002193u, 1, room) with { Seed = seed + 100 };
            var bossDrops = catalog.Roll(run, 403, boss, false);
            foreach (var r in bossDrops)
            {
                LocalDungeonDropRules.ValidateReward(r);
                if (r.Artifact is not null)
                {
                    if (r.Artifact.TemplateId is 100950226u or 100960227u) rareArtifactHits++;
                    else if (r.Artifact.TemplateId is 100950236u or 400970033u) uniqueArtifactHits++;
                    else throw new InvalidOperationException($"Unexpected artifact {r.Artifact.TemplateId}");
                }
                else
                {
                    Check.True(r.Template is not null && advAllowedMats.Contains(r.Template.TemplateId),
                        $"Unexpected adventure Storm Castle item {r.Template?.TemplateId}");
                    advSeenMats.Add(r.Template!.TemplateId);
                }
            }
        }
        Check.True(advAllowedMats.All(advSeenMats.Contains), "Adventure Storm Castle must drop all PVF-displayed materials");
        Check.True(rareArtifactHits > 0, "Adventure Storm Castle must drop rare pet artifacts");
        Check.True(uniqueArtifactHits > 0, "Adventure Storm Castle must drop unique pet artifacts");

        return Task.CompletedTask;
    }

    private static Task StormWrathDropsMatchDisplayAsync()
    {
        var epic = EpicTemplate(100090001u);
        var wrathEpic = EpicTemplate(100090798u); // 赤诚卫士之誓胸甲
        var battery = StackTemplate(LocalClient110EpicDropCatalog.DarkEyeBatteryTemplateId, gift: true);
        var efficient = StackTemplate(LocalClient110EpicDropCatalog.EfficientDarkEyeBatteryTemplateId, gift: true);
        var dungeonEpics = new Dictionary<uint, ImmutableArray<LocalItemTemplate>>
        {
            [100003221u] = [wrathEpic],
            [100003220u] = [wrathEpic],
            [100003294u] = [wrathEpic],
            [100003295u] = [wrathEpic],
            [100003296u] = [wrathEpic],
            [100003297u] = [wrathEpic]
        };
        var catalog = LocalClient110EpicDropCatalog.Parse(
            [epic], [], dungeonEpics, battery, efficient, null, null, null, null, BuildStormTemplates());

        var boss = new LocalDungeonMonster(999903u, 140, 3, true);
        var room = new LocalDungeonRoom(0, 0, 400006001u, [boss]);

        // 每周普通 (100003221): 储能器 + 炉岩核(26..32) + 协调结晶体(26..32)
        var wk0 = catalog.Roll(MakeRun(100003221u, 0, room), 402, boss, false);
        foreach (var r in wk0) LocalDungeonDropRules.ValidateReward(r);
        Check.True(wk0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.BerylTemplateId).StackCount is >= 26 and <= 32);
        Check.True(wk0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId).StackCount is >= 26 and <= 32);

        // 每周冒险/勇士 (100003220 / 100003294): 浓缩炉岩核(33..38) + 闪耀的协调结晶体(33..38)
        foreach (uint id in new[] { 100003220u, 100003294u })
        {
            var wk = catalog.Roll(MakeRun(id, 1, room), 402, boss, false);
            foreach (var r in wk) LocalDungeonDropRules.ValidateReward(r);
            Check.True(wk.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.CondensedBerylTemplateId).StackCount is >= 33 and <= 38);
            Check.True(wk.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId).StackCount is >= 33 and <= 38);
        }

        // 普通模式普通 (100003295): 炉岩核(7..13) + 协调结晶体(7..13) + 金绿柱石(2..3)
        var nm0 = catalog.Roll(MakeRun(100003295u, 0, room, disableClear: true), 402, boss, false);
        foreach (var r in nm0) LocalDungeonDropRules.ValidateReward(r);
        Check.True(nm0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.BerylTemplateId).StackCount is >= 7 and <= 13);
        Check.True(nm0.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.HarmoniousCrystalTemplateId).StackCount is >= 7 and <= 13);
        Check.True(nm0.Single(r => r.Template?.TemplateId is LocalClient110EpicDropCatalog.GoldenBerylTemplateId or LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId).StackCount is >= 2 and <= 3);

        // 普通模式冒险/勇士 (100003296 / 100003297): 炉岩核(5..8) + 浓缩炉岩核(5..10) + 闪耀的协调结晶体(5..10) + 金绿柱石(2..3)
        foreach (uint id in new[] { 100003296u, 100003297u })
        {
            var nm = catalog.Roll(MakeRun(id, 1, room, disableClear: true), 402, boss, false);
            foreach (var r in nm) LocalDungeonDropRules.ValidateReward(r);
            Check.True(nm.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.BerylTemplateId).StackCount is >= 5 and <= 8);
            Check.True(nm.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.CondensedBerylTemplateId).StackCount is >= 5 and <= 10);
            Check.True(nm.Single(r => r.Template?.TemplateId == LocalClient110EpicDropCatalog.ShiningHarmoniousCrystalTemplateId).StackCount is >= 5 and <= 10);
            Check.True(nm.Single(r => r.Template?.TemplateId is LocalClient110EpicDropCatalog.GoldenBerylTemplateId or LocalClient110EpicDropCatalog.UntradableGoldenBerylTemplateId).StackCount is >= 2 and <= 3);
        }

        return Task.CompletedTask;
    }

    private static Task StormLaneGuideStoneCompatibilityAsync()
    {
        var iolite = StackTemplate(LocalStormLaneMaterialDropCatalog.Iolite);
        var guideStone = StackTemplate(LocalStormLaneMaterialDropCatalog.GuideStone);
        var boss = new LocalDungeonMonster(109010261u, 135, 3, true);
        var trash = new LocalDungeonMonster(109010262u, 135, 0, true);
        var room = new LocalDungeonRoom(0, 0, 100000218u, [trash, boss]);
        var def = new LocalDungeonDefinition(100000003u, 96, 0, 0, 0, room)
        {
            Rooms = [room],
            Difficulty = 4,
            BasisLevel = 135,
            ResourceHash = Hash
        };
        var run = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 182, [def.Id], def)
        {
            RunId = Guid.NewGuid(),
            Room = room,
            ActorFirst = 402
        };

        // 100 级兼容模式（不传 guideStone）：仍仅掉堇青石
        var legacy = LocalStormLaneMaterialDropCatalog.Parse(iolite, [def]);
        var legacyBoss = legacy.Roll(run, 403, boss);
        Check.Equal(1, legacyBoss.Length);
        Check.Equal(LocalStormLaneMaterialDropCatalog.Iolite, legacyBoss[0].Template!.TemplateId);

        // 110CN 模式（传入 guideStone）：领主同时必掉堇青石 + 时间引导石，小怪二者皆可掉落
        var client110 = LocalStormLaneMaterialDropCatalog.Parse(iolite, [def], guideStone);
        var bossDrops = client110.Roll(run, 403, boss);
        Check.Equal(2, bossDrops.Length);
        Check.True(bossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.Iolite));
        Check.True(bossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.GuideStone));

        int ioliteHits = 0, guideHits = 0;
        for (uint seed = 0; seed < 128; seed++)
        {
            var drops = client110.Roll(run with { Seed = seed + 1 }, 402, trash);
            foreach (var d in drops)
            {
                if (d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.Iolite) ioliteHits++;
                else if (d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.GuideStone) guideHits++;
                else throw new InvalidOperationException($"Unexpected Storm Lane item {d.Template?.TemplateId}");
            }
        }
        Check.True(ioliteHits > 30 && guideHits > 30, "Storm Lane ordinary monsters must drop both Iolite and Guide Stone");

        return Task.CompletedTask;
    }

    private static Task RealPvfEndToEndVerificationAsync()
    {
        string? pvf = Environment.GetEnvironmentVariable("DNF110_PVF_PATH");
        string? profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH");
        if (string.IsNullOrWhiteSpace(pvf) || string.IsNullOrWhiteSpace(profile) || !File.Exists(pvf) || !File.Exists(profile))
            return Task.CompletedTask;

        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var dungeons = new LocalDungeonCatalog(provider, quests);
        var items = new LocalPvfItemTemplates(provider);
        var epicCatalog = LocalClient110EpicDropCatalog.Prepare(provider, items);

        Check.Equal(27, epicCatalog.StormCastleRareArtifactCount);
        Check.Equal(12, epicCatalog.StormCastleUniqueArtifactCount);

        var character = new LocalCharacter(1001, 0, "StormVerify", 0, 110, 1700000000, 1,
            new(ImmutableDictionary<string, long>.Empty), 140, 2, 565, 234, 0, 0, Hash)
        {
            Gameplay = new([], new(0, 50, 0, 1, 156, 156, 20261204, 10000, 8000), LocalQuestState.Empty, Initialized: true)
        };

        // 验证风暴幽城普通/冒险与风暴逆鳞每周恢复 DisableClearReward == false，风暴逆鳞普通保持 true
        var castleNm = dungeons.GetForCharacter(340, 400002192u, character, 0, [], 0, 0)!;
        var castleEx = dungeons.GetForCharacter(340, 400002192u, character, 0, [], 1, 0)!;
        var wrathWk = dungeons.GetForCharacter(340, 100003221u, character, 0, [], 0, 0)!;
        var wrathNm = dungeons.GetForCharacter(340, 100003295u, character, 0, [], 0, 0)!;

        Check.Equal(400002192u, castleNm.Id);
        Check.Equal(400002193u, castleEx.Id);
        Check.True(!castleNm.DisableClearReward, "Storm Castle Normal must allow clear reward cards");
        Check.True(!castleEx.DisableClearReward, "Storm Castle Adventure must allow clear reward cards");
        Check.True(!wrathWk.DisableClearReward, "Storm's Wrath Weekly must allow clear reward cards");
        Check.True(wrathNm.DisableClearReward, "Storm's Wrath Normal keeps PVF [disable clear reward]");

        // 验证真实 PVF 下风暴幽城翻牌金币可通过 LocalDungeonCardRewardCatalog + ×3 放大
        var cardCatalog = new LocalDungeonCardRewardCatalog(provider, items);
        cardCatalog.Prepare();
        var castleRun = LocalDungeonState.Empty with
        {
            RunId = Guid.NewGuid(),
            Seed = 42u,
            Phase = LocalDungeonPhase.Ready,
            DungeonCleared = true,
            Definition = castleEx,
            Room = castleEx.Rooms.Single(r => r.X == castleEx.BossX && r.Y == castleEx.BossY),
            Visited = [.. castleEx.Rooms.Select(r => (r.X, r.Y))]
        };
        var baseCard = cardCatalog.Plan(castleRun, 35u, 4);
        var boostedCard = LocalClient110GoldRewards.Apply(castleRun, baseCard)!;
        Check.True(baseCard.Gold > 0 && boostedCard.Gold == baseCard.Gold * 3u);

        // 验证真实 PVF 下风暴航路同时产出堇青石 + 时间引导石
        var stormLaneRoom = new LocalDungeonRoom(0, 0, 100000218u, [new(109010261u, 135, 3, true)]);
        var stormLaneDef = new LocalDungeonDefinition(100000003u, 96, 0, 0, 0, stormLaneRoom)
        {
            Rooms = [stormLaneRoom],
            Difficulty = 4,
            BasisLevel = 135,
            ResourceHash = Hash
        };
        var stormLaneMaterials = LocalStormLaneMaterialDropCatalog.Prepare(provider, items, [stormLaneDef])!;
        var laneRun = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 182, [stormLaneDef.Id], stormLaneDef)
        {
            RunId = Guid.NewGuid(),
            Room = stormLaneRoom,
            ActorFirst = 402
        };
        var laneBossDrops = stormLaneMaterials.Roll(laneRun, 402, stormLaneRoom.Monsters[0]);
        Check.Equal(2, laneBossDrops.Length);
        Check.True(laneBossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.Iolite));
        Check.True(laneBossDrops.Any(d => d.Template?.TemplateId == LocalStormLaneMaterialDropCatalog.GuideStone));

        return Task.CompletedTask;
    }
}
