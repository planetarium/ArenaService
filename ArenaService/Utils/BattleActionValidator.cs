using ArenaService.ActionValues;
using Libplanet.Crypto;

namespace ArenaService.Utils;

public enum BattleActionValidationResult
{
    Valid,
    InvalidArenaProvider,
    InvalidSigner,
    MyAvatarMismatch,
    EnemyAvatarMismatch,
}

/// <summary>
/// Checks that an on-chain battle action is the battle a battle token was issued for.
/// The token only names the battle id, and lib9c stores the result under the action's own
/// avatar whoever the enemy is, so the action's avatars and signer have to be compared with
/// the battle here.
/// </summary>
public static class BattleActionValidator
{
    /// <summary>
    /// Checks that the action was sent by the avatar the battle was issued to: the tx is signed
    /// by the agent that owns <paramref name="battleAvatarAddress"/> and the action's own
    /// avatar (<c>maa</c>) is that avatar. The tracker uses this before it links a tx to a
    /// battle, so a token copied into someone else's tx cannot take over the battle.
    /// </summary>
    public static BattleActionValidationResult ValidateOwner(
        BattleActionValue action,
        Address txSigner,
        Address battleAvatarAddress
    )
    {
        if (action.MyAvatarAddress != battleAvatarAddress)
        {
            return BattleActionValidationResult.MyAvatarMismatch;
        }

        if (!AvatarAddressValidator.CheckSignerContainsAvatar(txSigner, battleAvatarAddress))
        {
            return BattleActionValidationResult.InvalidSigner;
        }

        return BattleActionValidationResult.Valid;
    }

    /// <summary>
    /// Checks the arena provider, the owner (<see cref="ValidateOwner"/>) and that the action's
    /// enemy (<c>eaa</c>) is the opponent the battle was issued against. Scores are computed
    /// from the issued opponent's group, so a battle fought against anyone else must not count.
    /// </summary>
    public static BattleActionValidationResult Validate(
        BattleActionValue action,
        Address txSigner,
        Address battleAvatarAddress,
        Address opponentAvatarAddress,
        string arenaProviderName
    )
    {
        if (action.ArenaProvider != arenaProviderName)
        {
            return BattleActionValidationResult.InvalidArenaProvider;
        }

        var owner = ValidateOwner(action, txSigner, battleAvatarAddress);
        if (owner != BattleActionValidationResult.Valid)
        {
            return owner;
        }

        if (action.EnemyAvatarAddress != opponentAvatarAddress)
        {
            return BattleActionValidationResult.EnemyAvatarMismatch;
        }

        return BattleActionValidationResult.Valid;
    }
}
