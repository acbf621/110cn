using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;
using Serve100.Game;

namespace Serve100.Tests;

public static class Client110MainMissionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases(bool mySql)
    {
        yield return ("110CN Main Mission daily and weekly proof, claim and period rules", ProgressAndClaims);
        yield return ("110CN Main Mission native C1981, N2172, N2173 codec", Wire);
        yield return ("110CN Main Mission counts advanced clears separately from special dungeon clears", AdvancedClearClassification);
        yield return ("110CN Main Mission qualifies rare kills from native monster metadata", RareMonsterClassification);
        yield return ("110CN Main Mission republishes stored progress on claim rejection", ClaimRejectionRefresh);
        if (mySql) yield return ("MySQL C1981 disassembly, claim, rollback, character switch and return 219/220", NativeClaims);
    }

    private static Task RareMonsterClassification()
    {
        using var pvf = OpenMissionPvf();
        const uint rareCode = 109015750;
        string script = "[is named monster]\n1\n";
        if (pvf is not null)
        {
            var index = pvf.ReadIndex("monster", pvf.BudgetPolicy.MaxListBytes);
            script = pvf.ReadText(index.Entries[rareCode], pvf.BudgetPolicy.MaxScriptBytes);
        }
        var metadata = LocalMonsterTemplateDropCatalog.Parse([(rareCode, script)], []);
        var special = new LocalDungeonMonster(rareCode, 110, 0, BlocksRoom: true);
        var regular = special with { Code = 999 };
        var room = new LocalDungeonRoom(0, 0, 1, [special, regular]);
        var definition = new LocalDungeonDefinition(100003306, 110, 0, 0, 0, room);

        Check.True(metadata.IsNamed(rareCode));
        Check.True(!LocalDungeonNamedExperienceRules.IsNamed(definition, special));
        Check.Equal(1, LocalBattlePassCombatProof.MainMissionMonsterType(definition, special, metadata.IsNamed));
        Check.Equal(0, LocalBattlePassCombatProof.MainMissionMonsterType(definition, regular, metadata.IsNamed));
        Check.Equal(2, LocalBattlePassCombatProof.MainMissionMonsterType(definition, special with { Type = 3 }, metadata.IsNamed));
        return Task.CompletedTask;
    }

    private static async Task ClaimRejectionRefresh()
    {
        var mission = new Client110MainMissionDefinition(0, 0, 100, 0, Client110MainMissionGoal.LimitedClaim, 1, [], 50, []);
        var catalog = new Client110MainMissionCatalog([], [mission], [], [], 1, [], "fixture");
        var state = new Client110MainMissionState(1, 1, catalog.ResourceHash, [], [new(0, 0, 1, Claimed: true)])
        {
            WeeklyPoints = 50
        };

        await using var session = new GameSession(16, new SeedExecutor((request, account) =>
            request.Operation == Client110MainMissionOperation.Project
                ? new(true, state, account)
                : new(false, state, account, Reason: "Main mission is incomplete or already claimed")));
        var selected = new LocalCharacter(1, 0, "Mission", 0, 110, 1, 1,
            new(ImmutableDictionary<string, long>.Empty), 38, 1, 500, 200, 0, 0, new string('A', 64));
        var account = new LocalAccountSnapshot("local", session.Id, 1, LocalEntryPhase.TownReady, [selected], selected);
        await session.SubmitAsync(new Seed(account, new LocalAssetsSnapshot(session.Id, 1, selected.Id, selected.Revision, [])));
        var handler = Client110MainMissionModule.Handler(catalog, null);
        var frames = new List<WirePacket>();
        var context = new RouteContext(session, (frame, _) =>
        {
            frames.Add(PacketCodec.Decode(frame, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        for (ushort sequence = 1; sequence <= 2; sequence++)
        {
            frames.Clear();
            var result = await handler.HandleAsync(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1981,
                sequence, false, Request(2, 0), []), context, default);
            Check.Equal("Client110MainMissionRejected", result.Outcome);
            Check.Bytes(Client110MainMissionPackets.Ack(2, 4), frames.Single(frame => frame.Opcode == 1981).Body);
            var weekly = frames.Single(frame => frame.Opcode == Client110MainMissionPackets.WeeklyNotice).Body;
            Check.Equal(50, BinaryPrimitives.ReadInt32LittleEndian(weekly));
            Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(weekly.AsSpan(45)));
        }
    }

    private static Task AdvancedClearClassification()
    {
        using var pvf = OpenMissionPvf();
        var catalog = pvf is not null
            ? Client110MainMissionResources.Load(pvf, new LocalPvfItemTemplates(pvf))
            : new Client110MainMissionCatalog([], [
                new(1, 0, 100, 0, Client110MainMissionGoal.HigherClear, 2, [], 50, []),
                new(2, 1, 100, 0, Client110MainMissionGoal.DungeonClear, 1, [100003305], 50, [])
            ], [], [..LocalDungeonCatalog.Client110MainMissionAdvancedCompletions], 1, [], "fixture");
        var higher = catalog.Weekly.First(row => row.Goal == Client110MainMissionGoal.HigherClear);
        var arbitrator = catalog.Weekly.Single(row => row.Goal == Client110MainMissionGoal.DungeonClear && row.Conditions.Contains(100003305));
        var state = new Client110MainMissionState(1, 1, catalog.ResourceHash, [],
            [new(higher.Slot, higher.Id), new(arbitrator.Slot, arbitrator.Id)]);

        var specialClear = Client110MainMissionRules.Observe(state, catalog, Client110MainMissionGoal.DungeonClear, 100003305);
        Check.Equal(1, specialClear.Weekly.Single(row => row.Id == arbitrator.Id).Progress);
        Check.Equal(0, specialClear.Weekly.Single(row => row.Id == higher.Id).Progress);
        Check.Equal(specialClear, Client110MainMissionRules.Observe(specialClear, catalog, Client110MainMissionGoal.DungeonClear, 100003221));
        Check.Equal(specialClear, Client110MainMissionRules.Observe(specialClear, catalog, Client110MainMissionGoal.DungeonClear, 400001561));

        var advancedClear = Client110MainMissionRules.Observe(specialClear, catalog, Client110MainMissionGoal.DungeonClear, 400001392);
        Check.Equal(1, advancedClear.Weekly.Single(row => row.Id == higher.Id).Progress);
        Check.Equal(1, advancedClear.Weekly.Single(row => row.Id == arbitrator.Id).Progress);
        return Task.CompletedTask;
    }

    private static PvfResourceProvider? OpenMissionPvf()
    {
        string? path = Environment.GetEnvironmentVariable("S9A1_CLIENT110_MAIN_MISSION_PVF");
        return path is null ? null : new PvfResourceProvider(path,
            Environment.GetEnvironmentVariable("S9A1_CLIENT110_MAIN_MISSION_PROFILE"), budgetPolicy: ResourceBudgetPolicy.Client110);
    }

    private static Task ProgressAndClaims()
    {
        var daily = new Client110MainMissionDefinition(168, 0, 100, 0, Client110MainMissionGoal.ProperClear, 2, [], 50, []);
        var weekly = new Client110MainMissionDefinition(40, 0, 100, 0, Client110MainMissionGoal.ProperClear, 1, [], 50, []);
        var catalog = new Client110MainMissionCatalog([daily], [weekly], [100002676], [], 1, [], "fixture");
        long now = new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var state = Client110MainMissionRules.Refresh(null, catalog, 100, 0, now, 12);
        Check.Equal(168, state.Daily.Single().Id);
        Check.Equal(40, state.Weekly.Single().Id);
        Check.Throws<InvalidDataException>(() => Client110MainMissionRules.Claim(state, catalog, false, 0));
        Check.Equal(state, Client110MainMissionRules.Observe(state, catalog, Client110MainMissionGoal.DungeonClear, 100000001));
        state = Client110MainMissionRules.Observe(state, catalog, Client110MainMissionGoal.DungeonClear, 100002676);
        Check.Equal(1, state.Daily.Single().Progress);
        state = Client110MainMissionRules.Claim(state, catalog, true, 0);
        Check.True(state.Weekly.Single().Claimed);
        state = Client110MainMissionRules.Observe(state, catalog, Client110MainMissionGoal.DungeonClear, 100002676);
        state = Client110MainMissionRules.Claim(state, catalog, false, 0);
        Check.True(state.Daily.Single().Claimed);
        Check.Throws<InvalidDataException>(() => Client110MainMissionRules.Claim(state, catalog, false, 0));
        var nextDay = Client110MainMissionRules.Refresh(state, catalog, 100, 0, now + 86400, 13);
        Check.True(!nextDay.Daily.Single().Claimed);
        Check.True(nextDay.Weekly.Single().Claimed);
        Check.Equal(2, nextDay.Rest);
        var limited = daily with { Id = 5008, Slot = 3, Variant = 5000, Count = 1 };
        var alternate = limited with { Id = 5028, Variant = 5020 };
        var dailyCatalog = catalog with { Daily = [daily, limited, alternate] };
        var luckA = Client110MainMissionRules.Refresh(null, dailyCatalog, 100, 0, now, 12);
        var luckB = Client110MainMissionRules.Refresh(null, dailyCatalog, 100, 0, now, 15);
        Check.Equal(luckA.Daily.Single(row => row.Slot == 3).Id, luckB.Daily.Single(row => row.Slot == 3).Id);
        Check.Throws<InvalidDataException>(() => Client110MainMissionRules.Reroll(luckA, dailyCatalog, 3, 100, 0, 8));
        luckA = Client110MainMissionRules.Observe(luckA with { Rest = 12 }, dailyCatalog, Client110MainMissionGoal.DungeonClear, 100002676, 2);
        var limitedClaim = Client110MainMissionRules.Claim(luckA, dailyCatalog, false, 3);
        Check.Equal(12, limitedClaim.Rest);
        var regularClaim = Client110MainMissionRules.Claim(limitedClaim, dailyCatalog, false, 0);
        Check.Equal(9, regularClaim.Rest);
        Check.Equal(100, regularClaim.DailyPoints);
        return Task.CompletedTask;
    }

    private static byte[] Request(int op, int target) => new PacketWriter(24).Raw(new byte[13]).I32(op).I32(target).Raw(new byte[3]).Bytes();

    private static Task Wire()
    {
        Check.Equal(new Client110MainMissionRequest(4, -1), Client110MainMissionPackets.Read(Request(4, -1)));
        var bad = Request(1, 2);
        bad[23] = 1;
        Check.Throws<ProtocolException>(() => Client110MainMissionPackets.Read(bad));
        Check.Bytes(Convert.FromHexString("01010000000000000000000000"), Client110MainMissionPackets.Ack(1, 0));
        var daily = Client110MainMissionPackets.Daily(12, 1, 50, 4, 1, 0, 2, [new(2, 2148, 3, true)]);
        Check.Equal(182, daily.Length);
        Check.Equal(2148, BinaryPrimitives.ReadInt32LittleEndian(daily.AsSpan(102)));
        Check.Equal(3, BinaryPrimitives.ReadInt32LittleEndian(daily.AsSpan(106)));
        Check.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(daily.AsSpan(138)));
        Check.Equal(-1, BinaryPrimitives.ReadInt32LittleEndian(daily.AsSpan(22)));
        var weekly = Client110MainMissionPackets.Weekly(200, 1, true, [new(0, 0, 1, false)]);
        Check.Equal(169, weekly.Length);
        Check.Equal(0, BinaryPrimitives.ReadInt32LittleEndian(weekly.AsSpan(9)));
        Check.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(weekly.AsSpan(13)));
        return Task.CompletedTask;
    }

    private static async Task NativeClaims()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(75));
        var token = deadline.Token;
        await using var fixture = await MySqlTestDatabase.CreateAsync(token);
        await using var lease = await MySqlLocalEntryTests.Activate(fixture);
        var clock = new MainMissionTestClock(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero));
        var store = new MySqlStateStore(lease, clock);
        string hash = new('A', 64);
        LocalAssetGrant Reward(uint id) => new(new(id, LocalItemKind.Stackable, 65, 120, ushort.MaxValue, 999, 0, 1,
            ushort.MaxValue, hash), 1, new(1, 0));
        var daily = new Client110MainMissionDefinition(2148, 2, 100, 0, Client110MainMissionGoal.Disassemble, 1, [], 50, [Reward(10345070)]);
        var weekly = new Client110MainMissionDefinition(20, 1, 100, 500, Client110MainMissionGoal.DailyClaim, 1, [], 200, [Reward(10345069)]) { AccountFame = true };
        var catalog = new Client110MainMissionCatalog([daily, daily with { Id = 2147 }], [weekly], [], [], 1, [1, 1000], "fixture")
        {
            FameResolver = (account, _) => checked((uint)account.Selected!.Stats.Values.GetValueOrDefault("fame")),
            DailyTiers = [new(0, 100, 0, ImmutableSortedDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty.Add(0, [Reward(10345205)]).Add(50, [Reward(10350495)]))],
            WeeklyTiers = [new(0, 100, 0, ImmutableSortedDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty.Add(200, [Reward(10344969)]))]
        };
        var returnCatalog = new Client110ReturnCatalog(2419200,
            new[] { new Client110ReturnMission(219, "daily mission", 100, 1, [], [Reward(490017645)], false),
                new Client110ReturnMission(220, "weekly mission", 100, 1, [], [Reward(490017646)], false),
                new Client110ReturnMission(1, "proper dungeon clear - daily", 110, 3, [], [Reward(490017647)], true) }
                .ToImmutableDictionary(row => row.Id), [], ImmutableDictionary<int, ImmutableArray<LocalAssetGrant>>.Empty);
        store.InitializeClient110MainMission(catalog);

        var itemTemplates = new CommerceIntegrationTests.Items();
        var merchant = CommerceTests.FixtureCatalog(equipment: true, change: (texts, _) =>
            texts["town/local.twn"] = texts["town/local.twn"].Replace("[area]\n0 ", "[area]\n1 ", StringComparison.Ordinal));
        var dispatcher = new Client110MainMissionExecutor(store, store, catalog,
            new Client110ReturnExecutor(store, store, returnCatalog,
                new LocalCommerceExecutor(store, merchant, itemTemplates, new SeedExecutor()), clock),
            () => clock.GetUtcNow().ToUnixTimeSeconds());
        await using var session = new GameSession(64, dispatcher);
        var account = MySqlLocalEntryTests.Commit(await store.PrepareLoginAsync(session.Id, token));
        await store.InitializeClient110ReturnAsync(returnCatalog, cloudEnabled: false, token);
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account, account with { Phase = LocalEntryPhase.CharacterList }, false, token));
        var template = new CommerceIntegrationTests.Characters().Get(0)!;
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "测试日任务", template, 100, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareCreateAsync(account, "测试周任务", template, 100, token));
        ushort secondId = account.Characters[1].Id;
        ushort firstId = account.Characters[0].Id;
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters[1] }, false, token));
        var secondCharacter = account.Selected!;
        var famed = secondCharacter with { Level = 100, Stats = new(secondCharacter.Stats.Values.SetItem("fame", 777)) };
        var secondAssets = await store.ReadAssetsAsync(account, token);
        using (var fameUpdate = await store.PrepareGameplayChangeAsync(account, secondAssets, famed, secondAssets, token))
        {
            fameUpdate.Commit();
            account = fameUpdate.ProposedAccount;
        }
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.TownReady, Selected = account.Characters.Single(row => row.Id == firstId) }, false, token));
        var character = account.Selected! with { Level = 100, Gameplay = account.Selected!.Gameplay with { Initialized = true, Progression = account.Selected.Gameplay.Progression with { Hp = 100 } } };
        var assets = await store.ReadAssetsAsync(account, token);
        var equipment = new LocalAssetGrant(itemTemplates.Get(20)!, 1, new(77, 45));
        var equipped = LocalAssetMutations.PlanChange(account, assets, [], [equipment, equipment, equipment], new(), nextCharacter: character);
        using (var initial = await store.PrepareGameplayChangeAsync(account, assets, character, equipped, token))
        {
            initial.Commit();
            account = initial.ProposedAccount;
            assets = initial.ProposedAssets;
        }
        var endSequence = new Client110MainMissionCommand(ushort.MaxValue, Client110MainMissionOperation.Reroll, 2);
        long now = clock.GetUtcNow().ToUnixTimeSeconds();
        var recent = Client110MainMissionReplay.For(account, null, now).Remember(endSequence, now);
        Check.True(recent.Contains(endSequence));
        Check.True(!recent.Contains(endSequence with { Sequence = 0 }));
        Check.True(!Client110MainMissionReplay.For(account, recent, now + 3).Contains(endSequence));
        await session.SubmitAsync(new Seed(account, assets), token);
        var returnProjected = (Client110ReturnOutcome)(await session.SubmitAsync(new Client110ReturnCommand(1, Client110ReturnOperation.Project, 0), token)).Outcome!;
        Check.True(returnProjected.Accepted, returnProjected.Reason ?? "return projection failed");
        var projected = (Client110MainMissionOutcome)(await session.SubmitAsync(new Client110MainMissionCommand(2, Client110MainMissionOperation.Project, 0), token)).Outcome!;
        Check.True(projected.Accepted, projected.Reason ?? "Main Mission projection failed");
        Check.Equal(777u, projected.State!.AccountFame);

        var captured = new List<WirePacket>();
        var context = new RouteContext(session, (bytes, _) =>
        {
            captured.Add(PacketCodec.Decode(bytes, TransportKind.Game, PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        }, (_, _) => ValueTask.CompletedTask) { Client110Bridge = true };
        var handler = Client110MainMissionModule.Handler(catalog, returnCatalog);
        using var crypto = new Client110PacketCrypto(Enumerable.Range(0, LocalChannelInformationPackets.CodecMaterialLength).Select(i => (byte)((i * 13 + 7) & 0xFF)).ToArray());
        Check.Equal("Client110MainMissionRejected", await Send(1, 2, 3));
        Check.Equal("Client110MainMissionRejected", await Send(4, -1, 3));
        var originalTask = (await store.ReadClient110MainMissionAsync(Current(), token))!.Daily.Single().Id;
        Check.Equal("Client110MainMissionApplied", await Send(5, 2, 30));
        Check.Equal("Client110MainMissionRejected", await Send(5, 2, 30));
        Check.True((await store.ReadClient110MainMissionAsync(Current(), token))!.Daily.Single().Id != originalTask);
        Check.Equal(0, (await ReturnProgress()).GetValueOrDefault(219));

        ushort slot = assets.Weapons.Min(row => row.Slot);
        var disjoint = (LocalCommerceOutcome)(await session.SubmitAsync(new LocalDisassembleCommand(4, 0, ushort.MaxValue, 1, [slot]), token)).Outcome!;
        Check.True(disjoint.Result == LocalCommerceStatus.Disassembled, $"{disjoint.Result}: {disjoint.Reason} (slot={slot})");
        Check.Equal(1, (await store.ReadClient110MainMissionAsync(Current(), token))!.Daily.Single().Progress);
        Check.Equal(0, (await ReturnProgress()).GetValueOrDefault(219));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory,
            "CREATE TRIGGER test_main_claim_rollback BEFORE INSERT ON local_item_assets FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='C1981 reward rollback'", token);
        Check.Equal("Client110MainMissionRejected", await Send(1, 2, 5));
        Check.True(!(await store.ReadClient110MainMissionAsync(Current(), token))!.Daily.Single().Claimed);
        Check.Equal(0, (await ReturnProgress()).GetValueOrDefault(219));
        await MySqlCounterTests.ExecuteAsync(fixture.Factory, "DROP TRIGGER test_main_claim_rollback", token);

        Check.Equal("Client110MainMissionApplied", await Send(1, 2, 6));
        Check.Equal(1, (await ReturnProgress()).GetValueOrDefault(219));
        Check.Equal(0, (await ReturnProgress()).GetValueOrDefault(220));
        Check.Equal("Client110MainMissionRejected", await Send(1, 2, 7));
        Check.Equal("Client110MainMissionApplied", await Send(2, 1, 8));
        Check.Equal(1, (await ReturnProgress()).GetValueOrDefault(220));
        Check.Equal("Client110MainMissionRejected", await Send(2, 1, 9));
        Check.Equal("Client110MainMissionApplied", await Send(3, 1, 10));
        Check.Equal("Client110MainMissionRejected", await Send(3, 1, 11));
        Check.Equal("Client110MainMissionApplied", await Send(4, -1, 12));
        Check.Equal("Client110MainMissionRejected", await Send(4, 1, 13));
        Check.Equal(1u, (await store.ReadAssetsAsync(Current(), token)).Items.Single(row => row.Template.TemplateId == 10345070).Count);
        Check.Equal(1u, (await store.ReadAssetsAsync(Current(), token)).Items.Single(row => row.Template.TemplateId == 10345069).Count);
        Check.True(captured.Any(packet => packet.Opcode == 2173 && packet.Body.Length == 182));
        Check.True(captured.Any(packet => packet.Opcode == 2172 && packet.Body.Length == 169));
        Check.True(captured.Any(packet => packet.Opcode == 1808));

        int oldDay = (await store.ReadClient110MainMissionAsync(Current(), token))!.Day;
        clock.Now = clock.Now.AddDays(1);
        ushort nextDaySlot = (await store.ReadAssetsAsync(Current(), token)).Weapons.Min(row => row.Slot);
        var newDay = (LocalCommerceOutcome)(await session.SubmitAsync(
            new LocalDisassembleCommand(14, 0, ushort.MaxValue, 1, [nextDaySlot]), token)).Outcome!;
        Check.True(newDay.Result == LocalCommerceStatus.Disassembled, newDay.Reason ?? "new-day disassembly failed");
        var progressed = (await store.ReadClient110MainMissionAsync(Current(), token))!;
        Check.Equal(oldDay + 1, progressed.Day);
        Check.Equal(1, progressed.Daily.Single().Progress);
        Check.True(!progressed.Daily.Single().Claimed && progressed.Weekly.Single().Claimed);
        var old = Current();
        var second = old.Characters.Single(row => row.Id == secondId);
        var roster = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(old,
            old with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(roster,
            roster with { Phase = LocalEntryPhase.TownReady, Selected = roster.Characters.Single(row => row.Id == second.Id) }, false, token));
        var oldActor = new Client110MainMissionActor(old.OwnerGuid, old.Epoch, old.Selected!.Id, 0);
        await session.SubmitAsync(new Seed(account, await store.ReadAssetsAsync(account, token)), token);
        var staleChat = (Client110MainMissionOutcome)(await session.SubmitAsync(
            new Client110MainMissionCommand(15, Client110MainMissionOperation.AcceptedNormalChat, 0) { ChatActor = oldActor }, token)).Outcome!;
        Check.True(!staleChat.Accepted);
        Check.Equal("Main Mission chat sender selection changed", staleChat.Reason);
        var split = await store.ReadClient110MainMissionAsync(account, token);
        Check.True(split is not null && split.Daily.IsEmpty && split.Weekly.Single().Claimed);
        Check.Equal(1, (await store.ReadClient110ReturnAsync(account, token)).State!.Progress.GetValueOrDefault(220));
        var cold = new MySqlStateStore(lease, clock);
        Check.True((await cold.ReadClient110MainMissionAsync(account, token))!.Weekly.Single().Claimed);
        roster = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(account,
            account with { Phase = LocalEntryPhase.CharacterList, Selected = null }, false, token));
        account = MySqlLocalEntryTests.Commit(await store.PrepareSaveAsync(roster,
            roster with { Phase = LocalEntryPhase.TownReady, Selected = roster.Characters.Single(row => row.Id == firstId) }, false, token));
        assets = await store.ReadAssetsAsync(account, token);
        ushort newWeekSlot = assets.Weapons.Single().Slot;
        await session.SubmitAsync(new Seed(account, assets), token);
        clock.Now = clock.Now.AddDays(2);
        var newWeek = (LocalCommerceOutcome)(await session.SubmitAsync(
            new LocalDisassembleCommand(16, 0, ushort.MaxValue, 1, [newWeekSlot]), token)).Outcome!;
        Check.True(newWeek.Result == LocalCommerceStatus.Disassembled, newWeek.Reason ?? "new-week disassembly failed");
        var freshWeek = (await store.ReadClient110MainMissionAsync(Current(), token))!;
        Check.Equal(progressed.Week + 7, freshWeek.Week);
        Check.Equal(777u, freshWeek.AccountFame);
        Check.True(!freshWeek.Weekly.Single().Claimed && freshWeek.Daily.Single().Progress == 1);
        return;

        LocalAccountSnapshot Current() => session.Snapshot.Get<LocalAccountSnapshot>()!;
        async Task<ImmutableDictionary<int, int>> ReturnProgress()
            => (await store.ReadClient110ReturnAsync(Current(), token)).State!.Progress;
        async Task<string> Send(int op, int target, ushort seq)
        {
            byte[] encrypted = Client110PacketCodec.EncodeGameC2S(1, 1981, seq, Request(op, target)[..21], crypto);
            var packet = Client110PacketCodec.DecodeGameC2S(encrypted, crypto);
            return (await handler.HandleAsync(packet, context, token)).Outcome;
        }
    }

    private sealed class MainMissionTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Seed(LocalAccountSnapshot Account, LocalAssetsSnapshot Assets) : SessionCommand, IModuleOutcome
    {
        public string Status => "Seed";
        public ImmutableArray<IModuleState> StateChanges => [Account, Assets];
    }

    private sealed class SeedExecutor(Func<Client110MainMissionCommand, LocalAccountSnapshot, Client110MainMissionOutcome>? mission = null) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command, CommandContext context, CancellationToken token)
            => ValueTask.FromResult(command switch
            {
                Seed seed => new CommandEffect("Seed", seed),
                Client110MainMissionCommand request when mission is not null =>
                    new CommandEffect("Client110MainMission", mission(request, context.Snapshot.Get<LocalAccountSnapshot>()!)),
                _ => throw new InvalidOperationException("Unexpected Main Mission fixture command")
            });
    }
}
