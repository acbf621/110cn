using System.Collections.Immutable;

namespace Serve100.Game;

internal interface ILocalPreparedGameplayPlan
{
    LocalAccountSnapshot Expected {get;}
    LocalAssetsSnapshot Before {get;}
    LocalCharacter Character {get;}
    LocalAssetsSnapshot Planned {get;}
    LocalPetGrowthPlan? PetGrowth {get;}
}

internal static class LocalPreparedGameplayProof
{
    public static void Validate(IPreparedLocalAssetsWrite write,LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalCharacter character,LocalAssetsSnapshot planned)
    {
        if(write is ILocalPreparedGameplayPlan draft)
        {
            if(!LocalAssetsRules.SameAccountFacts(draft.Expected,account)||!LocalItemRules.SameAssets(draft.Before,before)
                ||!LocalItemRules.SameAssets(draft.Planned,planned)||draft.Character!=character
                ||draft.Before.Owner!=before.Owner||draft.Before.Epoch!=before.Epoch||draft.Before.CharacterId!=before.CharacterId||draft.Before.Revision!=before.Revision)
                throw new InvalidDataException("Shared gameplay capture changed its exact owner, source or complete plan");
            LocalAssetsRules.ValidateGameplayPlan(account,before,
                LocalPetGrowthRules.ValidateAndRestore(account,before,character,draft.PetGrowth),planned);
            var candidate=planned with {Revision=checked(before.Revision+1),Receipts=planned.Receipts.ToImmutableDictionary(pair=>pair.Key,
                pair=>pair.Value.Revision==0?pair.Value with {Revision=checked(before.Revision+1)}:pair.Value)};
            if(!LocalItemRules.SameAssets(candidate,write.ProposedAssets)
                ||!LocalAssetsRules.SameAccountFacts(LocalAssetsRules.ProposedGameplayAccount(account,before,character,candidate),write.ProposedAccount))
                throw new InvalidDataException("Shared gameplay capture differs from its candidate account and assets");
            return;
        }
        planned=LocalBattlePassGameplayProgress.Normalize(write,account,before,character,planned);
        var assets=write.ProposedAssets;var next=write.ProposedAccount;
        LocalAssetsRules.Validate(assets,next);
        if(assets.Revision==before.Revision)
        {
            // A read-only preparation may publish transient run/recovery state,
            // but it must retain every durable fact and the original revision.
            var selected=character with {Revision=before.Revision,Weapon=planned.Equipped,Worn=planned.Worn};
            var unchanged=account with {Selected=selected,
                Characters=account.Characters.Select(c=>c.Id==selected.Id?selected:c).ToImmutableArray()};
            if(planned.Owner!=before.Owner || planned.Epoch!=before.Epoch || planned.CharacterId!=before.CharacterId
                || planned.Revision!=before.Revision && planned.Revision!=checked(before.Revision+1)
                || planned.LastMove!=before.LastMove || assets.LastMove!=before.LastMove
                || !LocalItemRules.SameAssets(before,planned) || !LocalItemRules.SameAssets(before,assets)
                || !LocalAssetsRules.SameAccountFacts(account,unchanged) || !LocalAssetsRules.SameAccountFacts(account,next))
                throw new InvalidDataException("Read-only gameplay preparation changes a durable fact");
            return;
        }
        if(!LocalAssetsRules.MatchesMaterialization(before,planned,assets))throw new InvalidDataException("Prepared gameplay changes its frozen asset plan");
        if(next.Selected is null||!LocalSpecialAssetsRules.MatchesSpecialMaterialization(character.Gameplay,next.Selected.Gameplay))
            throw new InvalidDataException("Prepared gameplay changes its frozen special acquisition plan");
        var materializedCharacter=character with {Gameplay=character.Gameplay with {SpecialAssets=next.Selected.Gameplay.SpecialAssets}};
        var expected=LocalAssetsRules.ProposedGameplayAccount(account,before,materializedCharacter,planned with
            {AccountRevision=assets.AccountRevision,Exchange=assets.Exchange,PendingExchange=null});
        if(!LocalAssetsRules.SameAccountFacts(expected,next))throw new InvalidDataException("Prepared gameplay changes its character or unrelated account facts");
        foreach(var receipt in LocalReceiptChanges.NewReceipts(before,planned).Where(receipt=>!receipt.SpecialGrants.IsDefault))
        {
            var grants=LocalSpecialReceiptRules.Materialize(receipt.SpecialGrants,character.Gameplay,next.Selected!.Gameplay);
            if(!LocalSpecialReceiptRules.Same(grants,assets.Receipts[receipt.Key].SpecialGrants))
                throw new InvalidDataException("Prepared receipt differs from its actual special inventory identities");
        }
    }
}
