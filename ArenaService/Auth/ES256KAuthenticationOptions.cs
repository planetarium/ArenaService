namespace ArenaService.Auth;

using Microsoft.AspNetCore.Authentication;

/// <summary>
/// Options of <see cref="ES256KAuthenticationHandler"/>, bound from the
/// <c>ES256KAuth</c> configuration section (e.g. <c>ES256KAuth__RequireLifetime=false</c>).
/// </summary>
public class ES256KAuthenticationOptions : AuthenticationSchemeOptions
{
    public const string SectionName = "ES256KAuth";

    /// <summary>
    /// Whether a token must carry <c>iat</c> and <c>exp</c> (Unix seconds) and be used within
    /// them. The game clients put both in every token (60 minutes apart) and make a new token
    /// for each request. Turn this off only to let tokens without a lifetime in again.
    /// </summary>
    public bool RequireLifetime { get; set; } = true;

    /// <summary>
    /// How far the client's clock may be off from the server's: a token is accepted up to
    /// this long after <c>exp</c>, and its <c>iat</c> may be up to this far in the future.
    /// </summary>
    public TimeSpan ClockSkew { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The longest <c>exp - iat</c> accepted.</summary>
    public TimeSpan MaxLifetime { get; set; } = TimeSpan.FromHours(24);
}
