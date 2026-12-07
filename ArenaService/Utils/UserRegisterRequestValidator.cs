using ArenaService.Shared.Dtos;
using Libplanet.Crypto;

namespace ArenaService.Utils;

/// <summary>
/// Checks the profile a player registers with. The values are shown to other players and
/// exported to the settlement CSV until the first battle replaces them with chain values,
/// so they must look like what the game client sends.
/// </summary>
public static class UserRegisterRequestValidator
{
    public const string InvalidName = "INVALID_NAME";
    public const string InvalidProfile = "INVALID_PROFILE";

    /// <summary>
    /// Longer than any name the client builds: a nickname of up to 20 characters plus the
    /// rich-text hash suffix of about 50.
    /// </summary>
    public const int MaxNameLength = 128;

    private static readonly char[] FormulaPrefixes = { '=', '+', '-', '@' };
    private static readonly char[] ForbiddenCharacters = { ',', '"' };

    /// <summary>
    /// Returns <see cref="InvalidName"/>, <see cref="InvalidProfile"/> or null when the request
    /// is fine.
    /// <para>
    /// The client sends <c>AvatarState.NameWithHash</c>, which is
    /// <c>{name} &lt;size=80%&gt;&lt;color=#A68F7E&gt;#{first 4 hex of the avatar address}&lt;/color&gt;&lt;/size&gt;</c>.
    /// So the name must carry the avatar's own hash, must not start like a spreadsheet formula,
    /// and must not contain control characters, commas or double quotes.
    /// </para>
    /// </summary>
    public static string? Validate(UserRegisterRequest request, Address avatarAddress)
    {
        var name = request.NameWithHash;
        if (
            string.IsNullOrWhiteSpace(name)
            || name.Length > MaxNameLength
            || Array.IndexOf(FormulaPrefixes, name[0]) >= 0
            || name.IndexOfAny(ForbiddenCharacters) >= 0
            || name.Any(char.IsControl)
            || !name.Contains(
                "#" + avatarAddress.ToHex().Substring(0, 4),
                StringComparison.OrdinalIgnoreCase
            )
        )
        {
            return InvalidName;
        }

        if (request.PortraitId < 0 || request.Cp < 0 || request.Level < 1)
        {
            return InvalidProfile;
        }

        return null;
    }
}
