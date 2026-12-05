namespace Serve100.Game;

// Replayed against the original, validated gameplay plan before publishing COMMIT.
// This proof cannot authorize a change to the operation itself or unrelated premium facts.
public sealed record LocalBattlePassGameplayProgress(LocalBattlePassDefinition Definition,DateTimeOffset At,
    LocalBattlePassCombatProof? Combat=null,LocalSkillMaterialConsumePlan? SkillMaterial=null)
{
    public LocalAssetsSnapshot Apply(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned)
    {
        if(Definition.Missions.IsEmpty||!Definition.Schedule.Active(At))return planned;
        var state=planned.Premium.BattlePass;
        // Period selection is an explicit owner command. A boundary race must not
        // reject an otherwise valid gameplay operation or reroll tasks in storage.
        if(state.Season!=Definition.ResourceHash||state.MissionState.DailyPeriod!=LocalBattlePassMissionRules.DailyPeriod(At)
            ||state.MissionState.WeeklyPeriod!=LocalBattlePassMissionRules.WeeklyPeriod(At))return planned;
        foreach(var fact in LocalBattlePassGameplayEvents.Events(account,before,character,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        if(Combat is not null)foreach(var fact in Combat.Events(account,before,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        if(SkillMaterial is not null)foreach(var fact in SkillMaterial.Events(account,before,planned))
            state=LocalBattlePassMissionRules.Apply(state,Definition,fact,At);
        return state==planned.Premium.BattlePass?planned:planned with {Premium=planned.Premium with {BattlePass=state}};
    }
    public static LocalAssetsSnapshot Normalize(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,
        LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot planned)
        =>write.BattlePassProgress is {} proof?proof.Apply(account,before,character,planned):planned;
}
