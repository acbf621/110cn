using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static class Client110QuestClearedProjectionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN N342 town unlocks never mark current quests cleared and preserve explicit channel compatibility", CurrentQuestsRemainAcceptable);
        yield return ("110CN N342 channel compatibility never advances town phases and respects native entry levels", ChannelFlagsRespectProgression);
    }

    public static IEnumerable<(string, Func<Task>)> FullCases()
    {
        yield return ("110CN actual PVF Q3155 observed branch remains acceptable through common and return-town projection", ActualSeriaBranch);
    }

    private static LocalCharacter Actor() => new(3, 0, "QuestProjection", 16, 15, 1, 0,
        new(ImmutableDictionary<string, long>.Empty), 38, 1, 561, 234, 5, 0, "SYNTHETIC")
    {
        Gameplay = LocalGameplayProfile.Empty with
        {
            Initialized = true,
            Progression = LocalGameplayProfile.Empty.Progression with { GrowType = 2, Hp = 21700, Mp = 21200 },
            Quests = LocalQuestState.Empty with
            {
                Cleared = new ushort[] { 3145, 3146, 3147, 3148, 3149, 3150, 3151, 3154, 4873 }
                    .ToImmutableDictionary(id => id, _ => (byte)1)
            }
        }
    };

    private static Task CurrentQuestsRemainAcceptable()
    {
        var previous = Client110QuestsCommerceModule.TownUnlockQuestIdsResolver;
        try
        {
            var catalog = new Catalog([Quest(3155, "epic"), Quest(10100, "side"), Quest(12422, "epic")]);
            var actor = Actor();
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = _ => [3155, 10100, 12422, 7000, 6352, 12312, 21019, 0, 40000];
            var available = Client110QuestsCommerceModule.BuildAvailableQuestIds(actor, catalog);
            Check.True(available.Contains((ushort)3155), "Fixture must expose Q3155 in N21");
            var cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, catalog);
            Check.True(!cleared.Contains(3155u), "N342 falsely completes Q3155: native accept checks the cleared map before sending C31");
            Check.True(!cleared.Contains(10100u), "Side quests must not be falsely completed either");
            Check.True(!cleared.Contains(12422u), "Low-level characters must not receive high-level channel completion flags");
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor with { Level = 110 }, true, catalog).Contains(12422u),
                "Level alone must not hide story NPCs through the Ozma ending");
            Check.True(cleared.Contains(7000u), "Absent legacy town flags retain relaxed compatibility");
            Check.True(!cleared.Contains(21019u), "Known mainline endpoint remains protected with a partial catalog");
            Check.True(cleared.Contains(3154u), "Real completed prerequisite must remain projected");
            Check.True(!cleared.Contains(6352u) && !cleared.Contains(12312u), "A partial catalog must not reintroduce phase flags through town unlocks");
            Check.True(!cleared.Except(Client110QuestPackets.SpecialChannelUnlockQuestIds).Any(id => available.Contains((ushort)id)),
                "Town unlocks cannot contradict the available quest list");
            var noCatalog = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true);
            Check.True(noCatalog.Except(Client110QuestPackets.SpecialChannelUnlockQuestIds)
                .SequenceEqual(Client110QuestsCommerceModule.BuildClearedQuestIds(actor)),
                "Without a catalog there is no evidence that a town unlock flag is obsolete");
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, new Catalog([])).Contains(12422u),
                "A missing special-channel definition must not bypass its level through town unlocks");
            var specialActive = actor with { Level = 110, Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
                { Active = actor.Gameplay.Quests.Active.Add(12422, new("synthetic", [1], [])) } } };
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(specialActive, true, new Catalog([])).Contains(12422u),
                "An active special-channel quest remains uncompleted even with a partial catalog");
            var active = actor with { Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
                { Active = actor.Gameplay.Quests.Active.Add(7000, new("synthetic", [1], [])) } } };
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(active, true, catalog).Contains(7000u));
            var done = LocalQuestsRules.MarkCompleted(actor, catalog.Get(3155)!);
            Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(done, true, catalog).Contains(3155u),
                "Genuine completion must be sent once saved");
            Check.True(!actor.Gameplay.Quests.Cleared.ContainsKey(3155), "Projection must not modify player state");
        }
        finally { Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = previous; }
        return Task.CompletedTask;
    }

    private static Task ChannelFlagsRespectProgression()
    {
        var catalog = new Catalog([Quest(6352, "epic"), Quest(12312, "epic"), Quest(12422, "epic")]);
        foreach (byte level in new byte[] { 15, 85, 90, 95, 100, 110 })
        {
            var actor = Actor() with { Level = level };
            foreach (var source in new ILocalQuestCatalog?[] { catalog, null })
            {
                var flags = Client110QuestsCommerceModule.BuildClearedQuestIds(actor, true, source);
                Check.True(!flags.Contains(6352u) && !flags.Contains(12312u)&&!flags.Contains(12361u)&&!flags.Contains(12422u),
                    "Channel access must not switch story maps or NPCs at any level");
                foreach (var (id, minimum) in new (uint, byte)[]
                    { (12829,85), (2903,90), (8672,95), (8935,95), (12167,100), (21245,110), (21268,110) })
                    Check.Equal(level >= minimum, flags.Contains(id));
            }
            var real = actor with { Gameplay = actor.Gameplay with { Quests = actor.Gameplay.Quests with
                { Cleared = actor.Gameplay.Quests.Cleared.SetItem(6352, 1).SetItem(12312, 1) } } };
            var completed = Client110QuestsCommerceModule.BuildClearedQuestIds(real, true, catalog);
            Check.True(completed.Contains(6352u) && completed.Contains(12312u), "Persisted progression still chooses its native scene");
        }
        return Task.CompletedTask;
    }

    private static Task ActualSeriaBranch()
    {
        string path = Environment.GetEnvironmentVariable("DNF110_PVF_PATH") ?? @"C:\Games\110CN\110CN\Script.pvf";
        string profile = Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")
            ?? @"C:\Games\110CN\analysis-20261123\startup-recovery\resource-material-scan-20261123-192026\Client110Profile.json";
        using var provider = new PvfResourceProvider(path, profile, budgetPolicy: ResourceBudgetPolicy.Client110);
        var quests = new LocalQuestCatalog(provider);
        quests.Prepare();
        var towns = new LocalTownRoutes(provider) { RelaxedClient110QuestGates = true };
        var actor = Actor();
        var assets = new LocalAssetsSnapshot(Guid.NewGuid(), 1, actor.Id, actor.Revision, []) { Gold = 2910 };
        var q = quests.Get(3155)!;
        Check.Equal("C78B41A400B715BBFFA712537BC2995FA4195D40180FBBE39EBFB3BF1A359614", q.Hash);
        Check.True(towns.CollectUnlockQuestIds(15).Contains(3155u), "Actual town configuration must exercise the reported collision");
        Check.True(LocalQuestsRules.AcceptanceIssue(actor, q, quests) is null);
        Check.True(Client110QuestsCommerceModule.BuildAvailableQuestIds(actor, quests, assets).Contains((ushort)3155));
        var previous = Client110QuestsCommerceModule.TownUnlockQuestIdsResolver;
        try
        {
            Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = level => towns.CollectUnlockQuestIds(level);
            foreach (byte level in new byte[] { 14, 15, 17, 50, 99, 100, 110 })
            {
                var candidate = actor with { Level = level };
                var cleared = Client110QuestsCommerceModule.BuildClearedQuestIds(candidate, true, quests);
                foreach (var quest in quests.All.Where(q => !Client110QuestPackets.SpecialChannelUnlockQuestIds.Contains((uint)q.Id)))
                    Check.True(!cleared.Contains((uint)quest.Id) || candidate.Gameplay.Quests.Cleared.GetValueOrDefault(quest.Id) != 0,
                        $"Lv{level}: uncompleted Q{quest.Id} ({quest.Grade}) was forged as cleared");
                var townPacket = Client110DungeonModule.BuildClearedQuestsN342(candidate, true, quests);
                Check.Equal((uint)cleared.Length, BinaryPrimitives.ReadUInt32LittleEndian(townPacket));
                for (int i = 0; i < cleared.Length; i++)
                    Check.Equal(cleared[i], BinaryPrimitives.ReadUInt32LittleEndian(townPacket.AsSpan(4 + 4 * i)));
            }
            var accepted = LocalQuestsRules.Accept(actor, assets, q, quests);
            Check.True(accepted.Gameplay.Quests.Active.ContainsKey(3155));
            Check.Equal(1u, LocalQuestsRules.Remaining(accepted, assets, q, quests));
            Check.True(!Client110QuestsCommerceModule.BuildClearedQuestIds(accepted, true, quests).Contains(3155u));
            var done = LocalQuestsRules.MarkCompleted(accepted, q);
            Check.True(Client110QuestsCommerceModule.BuildClearedQuestIds(done, true, quests).Contains(3155u));
        }
        finally { Client110QuestsCommerceModule.TownUnlockQuestIdsResolver = previous; }
        return Task.CompletedTask;
    }

    private static LocalQuestDefinition Quest(ushort id, string grade) => new(id, LocalQuestKind.MeetNpc, 0, [1],
        new string('A', 64), 1, 255, -1, -1, -1, grade, 0, [], [], [], [], [], [], [], [], null)
        { Client110Verified = true };

    private sealed class Catalog(ImmutableArray<LocalQuestDefinition> definitions) : ILocalQuestCatalog
    {
        public LocalQuestDefinition? Get(ushort id) => definitions.FirstOrDefault(q => q.Id == id);
        public ImmutableArray<LocalQuestDefinition> All => definitions;
        public uint ExperienceReward(LocalQuestDefinition quest, byte level) => 0;
    }
}
