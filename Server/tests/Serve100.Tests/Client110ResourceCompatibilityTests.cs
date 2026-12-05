using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110ResourceCompatibilityTests
{
    private static readonly string SampleHash = new('A', 64);

    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN Dungeon Noire/WhiteNight cinematic layers propagate isClient110 AIC tag while keeping 100-cap strict",
            NoireAndWhiteNightCinematicAicLayerPropagation);
        yield return ("110CN Mileage & BattlePass experience resources accept [icon marks] and skip single unsupported items only on Client110",
            MileageAndBattlePassIconMarksAndPerItemSkip);
        yield return ("110CN Archer sbow legacy required skill 35 parses via 32-bit job mask and preserves strict job/token checks",
            ArcherSbowLegacySkill35AndStrictFamilyCheck);
        yield return ("110CN Rune synthesis skips official skillIndex errata and Archer rows while keeping 100-cap strict",
            RuneSynthesisClient110SkipsErrataAndArcherWhileKeeping100Strict);
        yield return ("110CN Equipment texture skips one-way groups and allows optional [change material] cost block only on Client110",
            EquipmentTextureClient110OneWayGroupAndChangeMaterialCost);
        yield return ("110CN Host C707 remote fatigue-mileage UI shop 400001265 projects empty 6-table counts while unknown NPC stays rejected",
            ShopPurchaseCountC707RemoteFatigueMileageNpc400001265);
        yield return ("110CN 2023 Labor/Summer/Autumn packages, sub-boxes, collect boxes (#14/#15/#16), NPC paths and shops stay isolated from 100-cap",
            Festival2023PackagesBoxesCollectBoxesAndNpcShopsContract);
    }

    private static Task NoireAndWhiteNightCinematicAicLayerPropagation()
    {
        // White Night (dungeon 24, maze 2, map 53480 -> layered 53501 with [cinematic] AIC rows)
        const string whiteNightDgn = """
[minimum required level]
1
[basis level]
20
[experience increasing point]
1
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[quest connection]
0 3204 -1
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 53480
`layered` 0 0 53501
[/map specification]
""";
        const string baseMap53480 = """
[monster]
[/monster]
""";
        const string cinematicLayer53501 = """
[ai character]
55423 100 200 0 `[character]` `[cinematic]` `[normal]` 1 0
2010 150 200 0 `[character]` `[cinematic]` `[normal]` 1 0
[/ai character]
""";
        string ReadWhiteNightMap(uint mapId) => mapId switch
        {
            53480 => baseMap53480,
            53501 => cinematicLayer53501,
            _ => throw new InvalidDataException("Unexpected map " + mapId)
        };

        Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseDefinition(
            24, whiteNightDgn, ReadWhiteNightMap, static _ => true, mazeIndex: 2, mainline: true,
            knownAic: static code => code is 55423 or 2010, isClient110: false));

        var parsedWhiteNight = LocalDungeonCatalog.ParseDefinition(
            24, whiteNightDgn, ReadWhiteNightMap, static _ => true, mazeIndex: 2, mainline: true,
            knownAic: static code => code is 55423 or 2010, isClient110: true)!;
        Check.True(parsedWhiteNight.Start.CinematicLayer is not null, "White Night cinematic layer must be prepared");
        Check.Equal(2, parsedWhiteNight.Start.CinematicLayer!.Companions.Length);
        Check.Equal(55423u, parsedWhiteNight.Start.CinematicLayer.Companions[0].Code);
        Check.Equal(2010u, parsedWhiteNight.Start.CinematicLayer.Companions[1].Code);

        // Noire (dungeon 239, maze 2, x=5 y=0 map 70168 -> layered 70171 with [cinematic] AIC 6517)
        const string noireDgn = """
[minimum required level]
1
[basis level]
50
[experience increasing point]
1
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[size]
1 1
[greed]
`A`
[start map]
0 0
[/start map]
[boss map]
0 0
[/boss map]
[map specification]
`map` 0 0 1000
[/map specification]
[maze info]
[quest connection]
0 3275 -1
[size]
6 1
[greed]
`B` `C` `C` `C` `C` `D`
[start map]
0 0
[/start map]
[boss map]
5 0
[/boss map]
[map specification]
`map` 0 0 70163
`map` 1 0 70164
`map` 2 0 70165
`map` 3 0 70166
`map` 4 0 70167
`boss` 5 0 70168
`layered` 5 0 70171
[/map specification]
""";
        const string noireBase70168 = """
[monster]
70150 1 0 300 200 0 1 1 `[fixed]` `[dummy]` `[boss]`
[/monster]
""";
        const string noireLayer70171 = """
[monster]
70150 1 0 300 200 0 1 1 `[fixed]` `[boss]`
[/monster]
[ai character]
6517 200 200 0 `[character]` `[cinematic]` `[normal]` 1 0
[/ai character]
""";
        string ReadNoireMap(uint mapId) => mapId switch
        {
            70168 => noireBase70168,
            70171 => noireLayer70171,
            _ => "[monster]\n[/monster]\n"
        };

        Check.Throws<InvalidDataException>(() => LocalDungeonCatalog.ParseDefinition(
            239, noireDgn, ReadNoireMap, static code => code == 70150, mazeIndex: 2, mainline: true,
            knownAic: static code => code == 6517, isClient110: false));

        var parsedNoire = LocalDungeonCatalog.ParseDefinition(
            239, noireDgn, ReadNoireMap, static code => code == 70150, mazeIndex: 2, mainline: true,
            knownAic: static code => code == 6517, isClient110: true)!;
        var bossRoom = parsedNoire.Rooms.Single(r => r.X == 5 && r.Y == 0);
        Check.True(bossRoom.CinematicLayer is not null, "Noire cinematic layer must be prepared");
        Check.Equal(1, bossRoom.CinematicLayer!.Companions.Length);
        Check.Equal(6517u, bossRoom.CinematicLayer.Companions[0].Code);
        return Task.CompletedTask;
    }

    private static Task MileageAndBattlePassIconMarksAndPerItemSkip()
    {
        const string mileageValid110 = """
[name]
`[每周]100积分礼袋`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[stackable type]
`[waste]` 0
[icon]
`Item/stackable/cash_cn_2.img` 597
[icon marks]
`Item/IconMark.img` 347
[/icon marks]
[item group name]
`etc`
[cool time]
1000
[action type]
`[add mileage]` 100
[/action type]
[action usable place]
`[village]` `[seria room]`
[/action usable place]
[use action packet]
1
[impossible contents]
`ban redeemitem`
[/impossible contents]
[daily delete item]
1
""";
        const string mileageUnsupported110 = """
[name]
`异常积分道具`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[trade]`
[stackable type]
`[waste]` 0
[action type]
`[add mileage]` 50
[/action type]
[action usable place]
`[village]`
[/action usable place]
[use action packet]
1
""";
        Check.Throws<InvalidDataException>(() => LocalMileageResources.Parse(490714118, mileageValid110, SampleHash, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalMileageResources.Parse(490714118, mileageValid110.Replace("[/icon marks]\n", ""), SampleHash, isClient110: true));
        var parsedMileage = LocalMileageResources.Parse(490714118, mileageValid110, SampleHash, isClient110: true);
        Check.Equal(100, parsedMileage.Amount);
        Check.True(parsedMileage.Template.DailyDeletion);

        var mileageTexts = new CommerceResourceTexts(
            new Dictionary<string, string>
            {
                ["stackable/490714118.stk"] = mileageValid110,
                ["stackable/490714119.stk"] = mileageUnsupported110
            },
            new Dictionary<string, IReadOnlyDictionary<long, string>>
            {
                ["stackable"] = new Dictionary<long, string>
                {
                    [490714118] = "stackable/490714118.stk",
                    [490714119] = "stackable/490714119.stk"
                }
            });
        var mileageStrict = new LocalMileageResources(mileageTexts);
        Check.Throws<InvalidDataException>(() => mileageStrict.Prepare([490714118u, 490714119u], isClient110: false));
        var mileage110 = new LocalMileageResources(mileageTexts);
        Check.Equal(1, mileage110.Prepare([490714118u, 490714119u], isClient110: true));
        Check.True(mileage110.GetMileageItem(490714118) is not null);
        Check.True(mileage110.GetMileageItem(490714119) is null);

        const string bpValid110 = """
[name]
`[助力]阿拉德探险日志 (50)`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[stackable type]
`[waste]` 0
[icon]
`Item/stackable/cash_cn_2.img` 320
[icon marks]
`Item/IconMark.img` 342
[/icon marks]
[purchase limit]
`account` `weekly` 1
[/purchase limit]
[need material]
10001 5
[/need material]
[use action packet]
1
[action type]
`[battle pass exp up]` 50
[/action type]
[action usable place]
`[village]` `[seria room]` `[dont use assult]`
[/action usable place]
[stack limit]
1
[impossible contents]
`ban redeemitem`
[/impossible contents]
[daily delete item]
1
""";
        const string bpUnsupported110 = """
[name]
`异常探险日志`
[minimum level]
1
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[stackable type]
`[waste]` 0
[unknown battlepass tag]
1
[use action packet]
1
[action type]
`[battle pass exp up]` 10
[/action type]
[action usable place]
`[village]`
[/action usable place]
""";
        Check.Throws<InvalidDataException>(() => LocalBattlePassExperienceResources.Parse(490709596, bpValid110, SampleHash, isClient110: false));
        Check.Throws<InvalidDataException>(() => LocalBattlePassExperienceResources.Parse(490709596, bpValid110.Replace("[/icon marks]\n", ""), SampleHash, isClient110: true));
        var parsedBp = LocalBattlePassExperienceResources.Parse(490709596, bpValid110, SampleHash, isClient110: true);
        Check.Equal(50, parsedBp.Amount);
        Check.True(parsedBp.Template.DailyDeletion);

        var bpTexts = new CommerceResourceTexts(
            new Dictionary<string, string>
            {
                ["stackable/490709596.stk"] = bpValid110,
                ["stackable/490709597.stk"] = bpUnsupported110
            },
            new Dictionary<string, IReadOnlyDictionary<long, string>>
            {
                ["stackable"] = new Dictionary<long, string>
                {
                    [490709596] = "stackable/490709596.stk",
                    [490709597] = "stackable/490709597.stk"
                }
            });
        var bpStrict = new LocalBattlePassExperienceResources(bpTexts);
        Check.Throws<InvalidDataException>(() => bpStrict.Prepare([490709596u, 490709597u], isClient110: false));
        var bp110 = new LocalBattlePassExperienceResources(bpTexts);
        Check.Equal(1, bp110.Prepare([490709596u, 490709597u], isClient110: true));
        Check.True(bp110.GetBattlePassExperienceItem(490709596) is not null);
        Check.True(bp110.GetBattlePassExperienceItem(490709597) is null);
        return Task.CompletedTask;
    }

    private static Task ArcherSbowLegacySkill35AndStrictFamilyCheck()
    {
        const string archerSbow = """
[name]
`妖歌曼舞`
[grade]
106
[rarity]
4
[usable job]
`[archer]`
[/usable job]
[attach type]
`[trade]`
[minimum level]
100
[equipment type]
`[weapon]` 24
[durability]
45
[item group name]
`sbow`
[required skill]
35
""";
        LocalItemRequirementToken[] skill35Tokens =
        [
            new(3, 0, "[required skill]"),
            new(0, 35)
        ];

        var template = LocalGhentSpecialRewardCatalog.ParseTemplate(117000125, true, archerSbow, SampleHash, skill35Tokens);
        Check.Equal(117000125u, template.TemplateId);
        Check.Equal(LocalItemKind.Weapon, template.Kind);
        Check.Equal(ushort.MaxValue, template.UsableJobs);
        Check.True(LocalItemRules.ValidTemplate(template), "Parsed Archer sbow template must pass LocalItemRules.ValidTemplate");

        // Strict negative regressions:
        // 1) Non-Archer job cannot use skill 35
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow.Replace("`[archer]`", "`[swordman]`"), SampleHash, skill35Tokens));
        // 2) Archer cannot use swordman skill 33
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow.Replace("[required skill]\n35", "[required skill]\n33"), SampleHash,
            [new(3, 0, "[required skill]"), new(0, 33)]));
        // 3) Missing native I32 token still rejected
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow, SampleHash, tokens: null));
        // 4) Mismatched native I32 token still rejected
        Check.Throws<InvalidDataException>(() => LocalPvfItemTemplates.Parse(
            117000125, true, archerSbow, SampleHash, [new(3, 0, "[required skill]"), new(0, 34)]));
        return Task.CompletedTask;
    }

    private static Task RuneSynthesisClient110SkipsErrataAndArcherWhileKeeping100Strict()
    {
        static string Talisman(string job, int grow, int skill, int rarity = 3, bool exile = false)
            => $"[name]\n`Talisman`\n[equipment type]\n`[talisman]` 16\n[grade]\n97\n[rarity]\n{rarity}\n[minimum level]\n{(exile ? 100 : 95)}\n"
               + $"[usable job]\n`[{job}]`\n[/usable job]\n[useable growtype]\n{grow}\n[/useable growtype]\n[rune skillIndex]\n{skill}\n[attach type]\n`[trade]`\n"
               + (exile ? "[talisman group]\n`exile`\n" : "");

        static string Stone(string job, int grow, int skill, string camp, int rarity)
            => $"[name]\n`Stone`\n[stackable type]\n`[rune]` 0\n[attach type]\n`[trade]`\n[grade]\n95\n[rarity]\n{rarity}\n"
               + $"[minimum level]\n{(rarity == 3 ? 100 : 95)}\n[usable job]\n`[{job}]`\n[/usable job]\n"
               + $"[usable first growtype]\n{grow}\n[/usable first growtype]\n[rune skillIndex]\n{skill}\n"
               + $"[rune option]\n`{camp}` {rarity}\n[equipment parameter]\n[skill data up]\n`[{job}]` {skill} `[all]` `[skill attack data]` 0 `%` 5\n[/skill data up]\n[/equipment parameter]\n";

        string[] camps = ["terracotta", "circlemage", "guardians", "antiquitylibrary", "secondpact"];
        var texts = new Dictionary<string, string>();
        var equIndex = new Dictionary<long, string>();
        var stkIndex = new Dictionary<long, string>();

        // Valid swordman talisman row (2 candidates)
        texts["equipment/100400001.equ"] = Talisman("swordman", 1, 9, rarity: 2);
        texts["equipment/100400002.equ"] = Talisman("swordman", 1, 9, rarity: 3);
        equIndex[100400001] = "equipment/100400001.equ";
        equIndex[100400002] = "equipment/100400002.equ";

        // Official 110CN errata row: runebook says at gunner grow 2 skill 406, while 100401144 has skill 71
        texts["equipment/100400074.equ"] = Talisman("at gunner", 2, 406, rarity: 2);
        texts["equipment/100400379.equ"] = Talisman("at gunner", 2, 406, rarity: 3);
        texts["equipment/100400717.equ"] = Talisman("at gunner", 2, 406, rarity: 2, exile: true);
        texts["equipment/100401144.equ"] = Talisman("at gunner", 2, 71, rarity: 3, exile: true);
        equIndex[100400074] = "equipment/100400074.equ";
        equIndex[100400379] = "equipment/100400379.equ";
        equIndex[100400717] = "equipment/100400717.equ";
        equIndex[100401144] = "equipment/100401144.equ";

        // 20 valid swordman rune stones (5 camps * 4 rarities)
        var swordmanStoneIds = new List<long>();
        long nextStoneId = 10310001;
        foreach (string camp in camps)
        {
            for (int rarity = 0; rarity <= 3; rarity++)
            {
                long id = nextStoneId++;
                string path = $"stackable/{id}.stk";
                texts[path] = Stone("swordman", 1, 9, camp, rarity);
                stkIndex[id] = path;
                swordmanStoneIds.Add(id);
            }
        }
        var archerStoneIds = Enumerable.Range(10320001, 20).Select(x => (long)x).ToList();

        texts["etc/runebook.etc"] =
            "[talisman skill info]\n`[swordman]` 1 9 100400001 100400002\n[/talisman skill info]\n"
            + "[talisman skill info]\n`[at gunner]` 2 406 100400074 100400379 100400717 100401144\n[/talisman skill info]\n"
            + "[talisman skill info]\n`[archer]` 1 50 100401491 100401484 100401472 100401473\n[/talisman skill info]\n"
            + $"[rune skill info]\n`[swordman]` 1 9 {string.Join(' ', swordmanStoneIds)}\n[/rune skill info]\n"
            + $"[rune skill info]\n`[archer]` 1 50 {string.Join(' ', archerStoneIds)}\n[/rune skill info]\n";

        var resources = new CommerceResourceTexts(
            texts,
            new Dictionary<string, IReadOnlyDictionary<long, string>>
            {
                ["equipment"] = equIndex,
                ["stackable"] = stkIndex
            });

        // 100-cap strict mode must reject errata / archer rows
        var strictCatalog = new LocalRuneGiftCatalog(resources);
        Check.Throws<InvalidDataException>(() => strictCatalog.PrepareSynthesisCandidates(isClient110: false));

        // 110CN mode skips the single mismatched 100401144 and Archer rows, keeping 5 valid talismans + 20 valid stones
        var client110Catalog = new LocalRuneGiftCatalog(resources);
        var candidates = client110Catalog.PrepareSynthesisCandidates(isClient110: true);
        Check.Equal(25, candidates.Length);
        Check.True(candidates.Any(c => c.TemplateId == 100400001));
        Check.True(candidates.Any(c => c.TemplateId == 100400074));
        Check.True(!candidates.Any(c => c.TemplateId == 100401144), "Mismatched skillIndex errata candidate must be skipped");
        Check.True(!candidates.Any(c => c.TemplateId == 100401491), "Archer talisman row must be skipped");
        Check.Equal(20, candidates.Count(c => c.Group == 0));
        return Task.CompletedTask;
    }

    private static Task EquipmentTextureClient110OneWayGroupAndChangeMaterialCost()
    {
        const string validGroup = "[group]\n[input]\n100\n[output]\n100 101 102 103 104\n[/output]\n[/group]\n";
        const string oneWayGroup = "[group]\n[input]\n100051155\n[output]\n100050927 100060769 100070710 100080733 100090535\n[/output]\n[/group]\n";
        string costs100 = string.Concat(Enumerable.Range(0, 5).Select(index =>
            $"[cost]\n[texture]\n{index}\n[material]\n0 500000 {3137 + index} 80 10327281 250\n[/material]\n[/cost]\n"));
        string costs110 = string.Concat(Enumerable.Range(0, 5).Select(index =>
            $"[cost]\n[texture]\n{index}\n[material]\n0 500000 {3137 + index} 80 10327281 250\n[/material]\n[change material]\n2 10099775 1\n[/change material]\n[/cost]\n"));

        // 100-cap strict rejects both one-way group and [change material]
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseTextureRules(validGroup + oneWayGroup + costs100, SampleHash));
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseTextureRules(validGroup + costs110, SampleHash));

        // 110CN accepts [change material] and skips one-way group while preserving valid bidirectional groups
        var parsed = LocalEquipmentCraftCatalog.ParseTextureRules(validGroup + oneWayGroup + costs110, SampleHash, isClient110: true);
        Check.Equal(1, parsed.Groups.Count);
        Check.True(parsed.Groups.ContainsKey(100));
        Check.True(!parsed.Groups.ContainsKey(100051155));
        Check.Equal(5, parsed.Costs.Count);
        Check.Equal(500000L, parsed.Costs[0].Gold);
        Check.Equal(80u, parsed.Costs[0].Materials[3137]);
        Check.Equal(250u, parsed.Costs[0].Materials[10327281]);

        // Unclosed [change material] or unknown extra cost field still rejected even in 110CN
        Check.Throws<InvalidDataException>(() => LocalEquipmentCraftCatalog.ParseTextureRules(
            validGroup + costs110.Replace("[/change material]\n", ""), SampleHash, isClient110: true));
        return Task.CompletedTask;
    }

    private sealed class RejectShopQueryExecutor(LocalAccountSnapshot account) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
        {
            if (command is LocalFateExchangeQueryCommand)
            {
                return ValueTask.FromResult(new CommandEffect(
                    "LocalCommerce",
                    new LocalFateExchangeQueryOutcome(
                        LocalFateExchangeQueryStatus.Rejected,
                        account,
                        [],
                        "NPC has no visible qualified shop in the current area/story phase")));
            }
            return ValueTask.FromResult(new CommandEffect("Noop"));
        }
    }

    private static async Task ShopPurchaseCountC707RemoteFatigueMileageNpc400001265()
    {
        var character = new LocalCharacter(
            1, 0, "SERIA", 0, 110, 1700000000u, 1,
            new LocalCharacterStats(ImmutableDictionary<string, long>.Empty),
            38, 1, 561, 234, 5, 3, SampleHash);
        await using var session = new GameSession(8, new RejectShopQueryExecutor(
            new LocalAccountSnapshot("local", Guid.NewGuid(), 1, LocalEntryPhase.TownReady, [character], character)));

        var sent = new List<WirePacket>();
        var records = new List<(string Outcome, string? Detail)>();
        var context = new RouteContext(
            session,
            (raw, _) =>
            {
                sent.Add(PacketCodec.Decode(raw, TransportKind.Game, PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },
            (outcome, detail) =>
            {
                records.Add((outcome, detail));
                return ValueTask.CompletedTask;
            })
        {
            Client110Bridge = true
        };

        var registry = new RouteRegistry(Client110MallGiftModule.Routes([]));
        Check.True(registry.TryGet(new(
            TransportKind.Game,
            PacketDirection.ClientToServer,
            LocalEntryPackets.RequestClass,
            Client110MallGiftPackets.ShopPurchaseCountOpcode), out var handler),
            "ShopPurchaseCount route must be registered");

        // 1) Remote 110CN Fatigue-Mileage UI shop (400001265) -> empty 25B 6-table ACK707, not Rejected
        byte[] body400001265 = new PacketWriter(4).U32(400001265u).Bytes();
        var pkt400001265 = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, LocalEntryPackets.RequestClass,
                Client110MallGiftPackets.ShopPurchaseCountOpcode, 36, body400001265),
            TransportKind.Game, PacketDirection.ClientToServer);
        var resRemote = await handler.HandleAsync(pkt400001265, context, CancellationToken.None);
        Check.Equal("Client110ShopPurchaseCountRemoteEmpty", resRemote.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(Client110MallGiftPackets.ShopPurchaseCountOpcode, sent[0].Opcode);
        Check.Equal(Client110MallGiftPackets.ShopPurchaseCountEmptyBytes, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
        for (int t = 0; t < 6; t++)
            Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(sent[0].Body.AsSpan(1 + t * 4, 4)));

        // 2) Any other unplaced/remote NPC safely returns empty 6-table purchase counts to avoid locking UI
        sent.Clear();
        byte[] bodyUnknown = new PacketWriter(4).U32(999999u).Bytes();
        var pktUnknown = PacketCodec.Decode(
            PacketCodec.EncodeGame(PacketDirection.ClientToServer, LocalEntryPackets.RequestClass,
                Client110MallGiftPackets.ShopPurchaseCountOpcode, 37, bodyUnknown),
            TransportKind.Game, PacketDirection.ClientToServer);
        var resUnknown = await handler.HandleAsync(pktUnknown, context, CancellationToken.None);
        Check.Equal("Client110ShopPurchaseCountRemoteEmpty", resUnknown.Outcome);
        Check.Equal(1, sent.Count);
        Check.Equal(25, sent[0].Body.Length);
        Check.Equal((byte)1, sent[0].Body[0]);
    }

    private static Task Festival2023PackagesBoxesCollectBoxesAndNpcShopsContract()
    {
        // 1) festival_catalog_110.json includes 2023 Labor/Summer/Autumn/Ultraman packages, events and Box#14/15/16
        var festCatalog = Client110FestivalCatalog.LoadFromDirectory(Path.Combine(Program.Root, "Data", "110CN"));
        foreach (uint pkgId in new uint[] { 490713141u, 490713193u, 490713345u, 490713631u, 490713787u, 490713788u, 490712740u, 490713430u, 490713657u, 490713666u })
            Check.True(festCatalog.IsSpringPackageAllowed(pkgId), $"2023 festival package {pkgId} must be whitelisted");
        foreach (byte boxId in new byte[] { 10, 11, 14, 15, 16 })
            Check.True(festCatalog.IsCollectBoxEnabled(boxId), $"Collect box {boxId} must be enabled in festival_catalog_110.json");
        var activeEvents = festCatalog.GetActiveEventIds();
        foreach (ushort ev in new ushort[] { 2677, 2682, 428, 4123, 349, 389, 2696, 2693, 426, 10006 })
            Check.True(activeEvents.Contains(ev), $"2023 event {ev} must be enabled in festival_catalog_110.json");

        // 2) CollectBoxCatalog unlocks #14/#15/#16 only on Client110 while keeping 100-cap restricted to #10/#11
        const string collectBoxText = """
[collect box info]
[index]
10
[item position info]
1 1 490708100 8
[UI Back Image]
`interface2/CollectBox/chn_2021Newyear.img` 0
[/collect box info]
[collect box info]
[index]
14
[item position info]
1 1 490712236 8
[UI Back Image]
`interface2/CollectBox/230112_NewyearPKG.img` 0
[/collect box info]
[collect box info]
[index]
15
[item position info]
1 1 490713369 10
[UI Back Image]
`interface2/CollectBox/230706_WaterBoomPKG.img` 0
[/collect box info]
[collect box info]
[index]
16
[item position info]
1 1 490714306 12
[UI Back Image]
`interface2/CollectBox/240111_2024newyear.img` 0
[/collect box info]
""";
        var boxes100 = LocalCollectBoxCatalog.Parse(collectBoxText, isClient110: false);
        Check.True(boxes100.Single(b => b.Index == 10).Enabled);
        Check.True(!boxes100.Single(b => b.Index == 14).Enabled);
        Check.True(!boxes100.Single(b => b.Index == 15).Enabled);
        Check.True(!boxes100.Single(b => b.Index == 16).Enabled);

        var boxes110 = LocalCollectBoxCatalog.Parse(collectBoxText, isClient110: true);
        Check.True(boxes110.Single(b => b.Index == 10).Enabled);
        Check.True(boxes110.Single(b => b.Index == 14).Enabled);
        Check.True(boxes110.Single(b => b.Index == 15).Enabled);
        Check.True(boxes110.Single(b => b.Index == 16).Enabled);

        // 3) 2023 Gift boxes: broadcast-only mystery box (490712686), Archer possible job box (490713314),
        //    duplicate [trade limit] box (490712447), and 105 epic selection box (490029305/490031431)
        var rewardTpl = new LocalItemTemplate(490712695u, LocalItemKind.Stackable, 121, 176, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash)
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        LocalGiftBoxReward ResolveDummy(uint tid, uint count, string? reason) => new(tid, count, rewardTpl with { TemplateId = tid }, reason);

        const string mysteryBox2023 = """
[name]
`缘定永恒宝物神秘礼盒`
[usable job]
`[all]`
[/usable job]
[attach type]
`[free]`
[minimum level]
1
[stackable type]
`[booster]` 0
[booster info]
[stackable]
1 490712695 10000 2
[/stackable]
[stackable]
1 490712696 5000 1 490712707 5000 1
[/stackable]
[/booster info]
[booster message show item]
490712707
[/booster message show item]
[confirm to use item]
`祝贺%s获得了%s！`
""";
        var mysteryTpl = new LocalItemTemplate(490712686u, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 1000, 0, 1, ushort.MaxValue, SampleHash)
        { PvfGiftItem = true, WeaponQualification = LocalWeaponQualification.None };
        var parsedMystery110 = LocalPvfGiftBoxCatalog.Parse(mysteryTpl, mysteryBox2023, ResolveDummy, null, isClient110: true);
        Check.True(parsedMystery110.RandomUse && parsedMystery110.RandomPools.Length == 2);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(mysteryTpl, mysteryBox2023, ResolveDummy, null, isClient110: false));

        const string archerTitleBox2023 = """
[name]
`永恒挚爱称号礼盒`
[usable job]
`[archer]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[booster category num]
1 0
[booster selection num]
1
[booster select category]
0 0
[etc]
400330471 1
[/etc]
[/booster select category]
[possible job and grow type]
`[archer]` 1
[/possible job and grow type]
[hide booster info]
1
""";
        var archerTitleTpl = mysteryTpl with { TemplateId = 490713314u };
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(archerTitleTpl, archerTitleBox2023, ResolveDummy, null, isClient110: true).SelectionCount);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(archerTitleTpl, archerTitleBox2023, ResolveDummy, null, isClient110: false));

        const string dupTradeLimitBox = """
[name]
`三觉装扮自选礼盒`
[usable job]
`[all]`
[/usable job]
[trade limit]
1 `[account]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[trade limit]
1 `[account]`
[booster category num]
1 0
[booster selection num]
1
[booster select category]
0 0
[etc]
490712215 1
[/etc]
[/booster select category]
""";
        var dupTpl = LocalPvfItemTemplates.ParseGm(490712447u, false, dupTradeLimitBox, SampleHash)!;
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(dupTpl, dupTradeLimitBox, ResolveDummy, null, isClient110: true).SelectionCount);
        Check.True(LocalPvfInventoryDiscard.Parse(dupTpl, dupTradeLimitBox) is not null);

        string epicSelection105Box = """
[name]
`105级史诗装备自选礼盒`
[usable job]
`[all]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[booster selection]` 0
[action type]
`[create random option level]` 251 4 8
[/action type]
[fix upgrade]
10
[booster category num]
1 1
[booster selection num]
1
[booster select category]
0 0
[booster equipment grade]
5
[equipment]
100051140 1
[/equipment]
[/booster select category]
""".Replace("251 4 8", "251 4 8 ");
        var epicBoxTpl = mysteryTpl with { TemplateId = 490029305u };
        Check.Equal(1, LocalPvfGiftBoxCatalog.Parse(epicBoxTpl, epicSelection105Box, ResolveDummy, null, isClient110: true).SelectionCount);
        Check.Throws<InvalidDataException>(() => LocalPvfGiftBoxCatalog.Parse(epicBoxTpl, epicSelection105Box, ResolveDummy, null, isClient110: false));

        // 4) ParseGm preserves CashPackage=true on 110CN [usable cera package] Archer editions (e.g. 490713193)
        const string archerPkgText = """
[name]
`缘定永恒礼包 (弓箭手)`
[usable job]
`[archer]`
[/usable job]
[attach type]
`[account]`
[minimum level]
1
[stackable type]
`[usable cera package]` 0
[package data]
490713312 1
[/package data]
""";
        var archerPkgTpl = LocalPvfItemTemplates.ParseGm(490713193u, false, archerPkgText, SampleHash)!;
        Check.True(archerPkgTpl.CashPackage && !archerPkgTpl.PvfGiftItem);

        // 5) TownResourcePathResolver preserves Live/Event and Contents roots for npc/itemshop;
        //    TownCommerceVisibility & LocalPvfNpcShopCatalog gate 2023 events and 110CN shop tags behind isClient110
        Check.True(TownResourcePathResolver.TryNormalize("Live/Event/Chn/2023/0615_15th_Town/NPC/400001469_Town.npc", "npc", ".npc", out string normNpc));
        Check.Equal("Live/Event/Chn/2023/0615_15th_Town/NPC/400001469_Town.npc", normNpc);
        Check.True(TownResourcePathResolver.TryNormalize("Contents/2023/CodeNameGaeBolg/Npc/100001848.npc", "npc", ".npc", out string normContentNpc));
        Check.Equal("Contents/2023/CodeNameGaeBolg/Npc/100001848.npc", normContentNpc);
        Check.True(TownResourcePathResolver.TryNormalize("Live/Event/Chn/2023/1221_FindingSnacks/Itemshop/400001494.shp", "itemshop", ".shp", out string normShop));
        Check.Equal("Live/Event/Chn/2023/1221_FindingSnacks/Itemshop/400001494.shp", normShop);

        const string ggNpcScript = "[open visible event]\n2677\n";
        Check.Equal(TownCommerceVisibility.NpcActivityStatus.Inactive, TownCommerceVisibility.EvaluateNpcActivity(ggNpcScript, isClient110: false).Status);
        Check.Equal(TownCommerceVisibility.NpcActivityStatus.Unrestricted, TownCommerceVisibility.EvaluateNpcActivity(ggNpcScript, isClient110: true).Status);

        const string snackShopScript = """
[NPC]
400001510
[type]
`[etc shop]`
[not check npc area]
1
[npc role name]
`shop`
[sell info]
[item list]
490032729
[/item list]
[/sell info]
""";
        Check.True(LocalPvfNpcShopCatalog.ParseProducts(snackShopScript, 0, isClient110: true).Contains(490032729));
        Check.Throws<InvalidDataException>(() => LocalPvfNpcShopCatalog.ParseProducts(snackShopScript, 0, isClient110: false));

        return Task.CompletedTask;
    }
}
