namespace ArenaService.Utils;

/// <summary>
/// Decides which developer-facing pages the service serves.
/// </summary>
public static class ApiExposure
{
    public const string SwaggerEnabledKey = "Swagger:Enabled";

    /// <summary>
    /// Swagger (the UI and the JSON document) is served in Development, and elsewhere only
    /// when <c>Swagger:Enabled</c> (<c>Swagger__Enabled</c>) is true.
    /// </summary>
    public static bool IsSwaggerEnabled(IHostEnvironment env, IConfiguration configuration) =>
        env.IsDevelopment() || configuration.GetValue<bool>(SwaggerEnabledKey);
}
