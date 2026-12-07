namespace ArenaService.BackOffice.Options;

public class GoogleAuthOptions
{
    public const string SectionName = "GoogleAuth";
    public string ClientId { get; set; } = string.Empty;
    public string ClientSecret { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Comma-separated Google Workspace domains whose accounts may use the back office
    /// (<c>GoogleAuth__AllowedDomains</c>). An account matches when its email is in one of
    /// them and Google reports the same hosted domain (<c>hd</c>) for it.
    /// </summary>
    public string AllowedDomains { get; set; } = "planetariumhq.com";

    /// <summary>
    /// Comma-separated emails allowed besides <see cref="AllowedDomains"/>
    /// (<c>GoogleAuth__AllowedEmails</c>). Empty by default.
    /// </summary>
    public string AllowedEmails { get; set; } = string.Empty;
}
