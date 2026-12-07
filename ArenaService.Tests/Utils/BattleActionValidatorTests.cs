using ArenaService.ActionValues;
using ArenaService.Shared.Extensions;
using ArenaService.Utils;
using Libplanet.Crypto;

namespace ArenaService.Tests.Utils;

public class BattleActionValidatorTests
{
    private const string Provider = "PLANETARIUM";

    private static readonly Address Agent = new PrivateKey().Address;
    private static readonly Address MyAvatar = Agent.Derive("avatar-state-0");
    private static readonly Address Opponent = new PrivateKey().Address.Derive("avatar-state-1");

    private static BattleActionValue Action(
        Address? my = null,
        Address? enemy = null,
        string provider = Provider
    ) =>
        new()
        {
            MyAvatarAddress = my ?? MyAvatar,
            EnemyAvatarAddress = enemy ?? Opponent,
            Memo = "token",
            ArenaProvider = provider,
            Costumes = new List<Guid>(),
            Equipments = new List<Guid>(),
        };

    [Fact]
    public void Validate_TheBattleTheTokenWasIssuedFor_IsValid()
    {
        Assert.Equal(
            BattleActionValidationResult.Valid,
            BattleActionValidator.Validate(Action(), Agent, MyAvatar, Opponent, Provider)
        );
    }

    [Fact]
    public void Validate_AnotherAvatarOfTheSameAgentAsSigner_IsValid()
    {
        var secondSlot = Agent.Derive("avatar-state-2");

        Assert.Equal(
            BattleActionValidationResult.Valid,
            BattleActionValidator.Validate(
                Action(my: secondSlot),
                Agent,
                secondSlot,
                Opponent,
                Provider
            )
        );
    }

    [Fact]
    public void Validate_EnemyOtherThanTheIssuedOpponent_IsRejected()
    {
        var weakAvatar = new PrivateKey().Address.Derive("avatar-state-0");

        Assert.Equal(
            BattleActionValidationResult.EnemyAvatarMismatch,
            BattleActionValidator.Validate(
                Action(enemy: weakAvatar),
                Agent,
                MyAvatar,
                Opponent,
                Provider
            )
        );
    }

    [Fact]
    public void Validate_MyAvatarOtherThanTheBattleOwner_IsRejected()
    {
        var otherAvatar = Agent.Derive("avatar-state-1");

        Assert.Equal(
            BattleActionValidationResult.MyAvatarMismatch,
            BattleActionValidator.Validate(
                Action(my: otherAvatar),
                Agent,
                MyAvatar,
                Opponent,
                Provider
            )
        );
    }

    [Fact]
    public void Validate_TxSignedByAnotherAgent_IsRejected()
    {
        var otherAgent = new PrivateKey().Address;

        Assert.Equal(
            BattleActionValidationResult.InvalidSigner,
            BattleActionValidator.Validate(Action(), otherAgent, MyAvatar, Opponent, Provider)
        );
    }

    [Fact]
    public void Validate_OtherArenaProvider_IsRejected()
    {
        Assert.Equal(
            BattleActionValidationResult.InvalidArenaProvider,
            BattleActionValidator.Validate(
                Action(provider: "OTHER"),
                Agent,
                MyAvatar,
                Opponent,
                Provider
            )
        );
    }

    [Fact]
    public void ValidateOwner_IgnoresTheEnemy()
    {
        var weakAvatar = new PrivateKey().Address.Derive("avatar-state-0");

        Assert.Equal(
            BattleActionValidationResult.Valid,
            BattleActionValidator.ValidateOwner(Action(enemy: weakAvatar), Agent, MyAvatar)
        );
    }

    [Fact]
    public void ValidateOwner_CopiedTokenInSomeoneElsesTx_IsRejected()
    {
        var thief = new PrivateKey().Address;
        var thiefAvatar = thief.Derive("avatar-state-0");

        Assert.Equal(
            BattleActionValidationResult.MyAvatarMismatch,
            BattleActionValidator.ValidateOwner(Action(my: thiefAvatar), thief, MyAvatar)
        );
        Assert.Equal(
            BattleActionValidationResult.InvalidSigner,
            BattleActionValidator.ValidateOwner(Action(), thief, MyAvatar)
        );
    }
}
