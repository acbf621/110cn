using System.Collections.Immutable;

namespace Serve100.Game;

public sealed record LocalCashCargoStage(uint Commodity,uint TemplateId,ushort PreviousCapacity,ushort Capacity);

/// <summary>Native personal-cargo checkout changes capacity immediately and never creates a bag item.</summary>
public static class LocalCashCargoRules
{
    // Native02BF7600 uses the current capacity-table index to select the next SKU and display template.
    // The separate 8->24 offer (100063/50) is absent from this PVF's positive mall SKU rows.
    public static ImmutableArray<LocalCashCargoStage> Stages {get;}=
    [
        new(100064,57,24,40),new(100065,58,40,56),new(100066,59,56,72),
        new(100067,60,72,88),new(100068,61,88,104),new(100069,62,104,120),
        new(101062,2660235,120,136),new(101063,2660236,136,152),
        new(103662,10098631,152,168),new(103663,10098632,168,184),new(103664,10098633,184,200),
        new(104889,10304724,200,216),new(104890,10304725,216,232),
        new(104891,10304726,232,248),new(104892,10304727,248,264)
    ];

    public static ushort Target(uint commodity,uint template)
        =>Stages.FirstOrDefault(stage=>stage.Commodity==commodity && stage.TemplateId==template)?.Capacity??0;

    public static LocalAssetsSnapshot PlanPurchase(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCashOffer offer)
    {
        LocalAssetsRules.Validate(before,account);
        var stage=Stages.FirstOrDefault(row=>row.Commodity==offer.Commodity && row.TemplateId==offer.TemplateId);
        bool stageMatched=stage is not null && (before.PersonalCargoCapacity==stage.PreviousCapacity
            ||(before.PersonalCargoCapacity==8 && stage.Commodity==100064));
        if(stage is null || offer.TargetPersonalCargoCapacity!=stage.Capacity || !stageMatched
            || offer.Count!=1 || offer.Cera is 0 or >int.MaxValue || offer.TargetBagExpansion!=0 || offer.TargetAccountCargoCapacity!=0
            || offer.TargetAvatarExpansion!=0 || offer.NameTag is not null || offer.RevivalCoins
            || offer.PetTemplate is not null || offer.BonusItems.IsDefault || !offer.BonusItems.IsEmpty
            || offer.AccountRestriction!=0 || offer.AccountLimit!=0 || offer.CharacterRestriction!=0 || offer.CharacterDailyLimit!=0)
            throw new InvalidDataException("Personal cargo purchase requires its next matched native stage and complete cash offer");
        if(before.Cera<offer.Cera)throw new InvalidDataException("Insufficient CERA");
        return LocalAssetMutations.PlanChange(account,before,[],[],new(Cera:-(long)offer.Cera))
            with {PersonalCargoCapacity=stage.Capacity};
    }

    public static void ValidateTransition(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next)
    {
        if(next.PersonalCargoCapacity==before.PersonalCargoCapacity)return;
        var previous=account.Selected!;
        bool validStep=Stages.Any(stage=>stage.PreviousCapacity==before.PersonalCargoCapacity && stage.Capacity==next.PersonalCargoCapacity)
            ||(before.PersonalCargoCapacity==8 && next.PersonalCargoCapacity==40);
        if(!validStep
            || next.Cera>=before.Cera
            || !LocalItemRules.SameAssets(before,next with {Cera=before.Cera,PersonalCargoCapacity=before.PersonalCargoCapacity})
            || character.Level!=previous.Level || character.State!=previous.State
            || !character.Stats.Values.OrderBy(pair=>pair.Key).SequenceEqual(previous.Stats.Values.OrderBy(pair=>pair.Key))
            || !LocalItemRules.SameProfile(character.Gameplay,previous.Gameplay))
            throw new InvalidDataException("Personal cargo expansion must purchase exactly its next stage without changing unrelated facts");
    }
}
