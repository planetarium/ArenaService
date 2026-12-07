namespace ArenaService.Tests.Auth;

using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using global::ArenaService.Auth;
using global::ArenaService.Shared.Extensions;
using Libplanet.Common;
using Libplanet.Crypto;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Newtonsoft.Json;
using Xunit;

public class ES256KAuthenticationHandlerTests
{
    // iat of the recorded client token in HandleAuthenticateAsync_ValidUserRole_ReturnsSuccess.
    private const long RecordedTokenIssuedAt = 1739254931;

    private const string RecordedClientToken =
        "Bearer eyJhbGciOiJFUzI1NksiLCJ0eXAiOiJKV1QifQ==.eyJpc3MiOiJ1c2VyIiwiYXZ0X2FkciI6IjczNGQ4NzI4NWQ1ODEwOTdFMjQ3MGYzNjQ4MTBkNzYxMkMxRDJlMzgiLCJzdWIiOiIwMjc4NzZhNWVhMzI1OWQ5NGM5NTU0NDU3ZmIxNzliMzBiZmRlY2ZlYjg1Yzk0ZmNhN2NiOGFjNDNiOWFmZjVkNjQiLCJyb2xlIjoiVXNlciIsImlhdCI6MTczOTI1NDkzMSwiZXhwIjoxNzM5MjU4NTMxfQ==.MEQCIDEiTFJdpYRYQ4ksR1EUu2hIWh2AqHc3ZOdEKhJcKZ2NAiBLs2Xp5mQ8DJtAFtXa8Jf8YGq7g6ieHZuVgyClsSs8Vw==";

    private readonly Mock<IOptionsMonitor<ES256KAuthenticationOptions>> _optionsMonitor;
    private readonly Mock<ILoggerFactory> _loggerFactory;
    private readonly Mock<UrlEncoder> _encoder;
    private readonly ES256KAuthenticationOptions _options;

    public ES256KAuthenticationHandlerTests()
    {
        _options = new ES256KAuthenticationOptions
        {
            TimeProvider = new FixedTimeProvider(
                DateTimeOffset.FromUnixTimeSeconds(RecordedTokenIssuedAt + 60)
            ),
        };
        _optionsMonitor = new Mock<IOptionsMonitor<ES256KAuthenticationOptions>>();
        _optionsMonitor.Setup(m => m.Get(It.IsAny<string>())).Returns(_options);
        _optionsMonitor.Setup(m => m.CurrentValue).Returns(_options);
        _loggerFactory = new Mock<ILoggerFactory>();
        var mockLogger = new Mock<ILogger<ES256KAuthenticationHandler>>();
        _loggerFactory.Setup(x => x.CreateLogger(It.IsAny<string>())).Returns(mockLogger.Object);
        _encoder = new Mock<UrlEncoder>();
    }

    private ES256KAuthenticationHandler CreateHandler() =>
        new(_optionsMonitor.Object, _loggerFactory.Object, _encoder.Object);

    private async Task<AuthenticateResult> AuthenticateAsync(string authorization)
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["Authorization"] = authorization;
        var handler = CreateHandler();
        await handler.InitializeAsync(
            new AuthenticationScheme("ES256K", null, typeof(ES256KAuthenticationHandler)),
            context
        );
        return await handler.AuthenticateAsync();
    }

    private void SetNow(DateTimeOffset now) =>
        _options.TimeProvider = new FixedTimeProvider(now);

    /// <summary>
    /// A token as the clients make it (ArenaServiceManager.CreateJwt): the signature covers the
    /// payload bytes only. <paramref name="payload"/> is serialized as is, so fields can be
    /// left out.
    /// </summary>
    private static string CreateToken(PrivateKey privateKey, object payload)
    {
        byte[] payloadBytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(payload));
        string headerJson = JsonConvert.SerializeObject(new { alg = "ES256K", typ = "JWT" });
        return "Bearer "
            + $"{Convert.ToBase64String(Encoding.UTF8.GetBytes(headerJson))}."
            + $"{Convert.ToBase64String(payloadBytes)}."
            + $"{Convert.ToBase64String(privateKey.Sign(payloadBytes))}";
    }

    private static object UserPayload(PrivateKey privateKey, long? iat, long? exp)
    {
        var avatar = privateKey.Address.Derive("avatar-state-0").ToHex();
        var sub = privateKey.PublicKey.ToHex(true);
        return (iat, exp) switch
        {
            ({ } i, { } e) => new { iss = "user", avt_adr = avatar, sub, role = "User", iat = i, exp = e },
            (null, { } e) => new { iss = "user", avt_adr = avatar, sub, role = "User", exp = e },
            ({ } i, null) => new { iss = "user", avt_adr = avatar, sub, role = "User", iat = i },
            _ => new { iss = "user", avt_adr = avatar, sub, role = "User" },
        };
    }

    [Fact]
    public async Task HandleAuthenticateAsync_ValidUserRole_ReturnsSuccess()
    {
        var publicKey = PublicKey.FromHex(
            "027876a5ea3259d94c9554457fb179b30bfdecfeb85c94fca7cb8ac43b9aff5d64"
        );
        var address = publicKey.Address.ToString();

        var context = new DefaultHttpContext();
        context.Request.Headers["Authorization"] = RecordedClientToken;

        var handler = CreateHandler();

        await handler.InitializeAsync(
            new AuthenticationScheme("ES256K", null, typeof(ES256KAuthenticationHandler)),
            context
        );

        var result = await handler.AuthenticateAsync();

        Assert.True(result.Succeeded);
        Assert.NotNull(result.Principal);
        Assert.Equal(publicKey.ToString(), result.Principal.FindFirst("public_key")?.Value);
        Assert.Equal(address, result.Principal.FindFirst("address")?.Value);
        Assert.IsType<string>(result.Principal.FindFirst("avatar_address")?.Value);
    }

    // [Fact]
    // public async Task HandleAuthenticateAsync_ValidAdminRole_ReturnsSuccess()
    // {
    //     var privateKey = new PrivateKey();
    //     var jwt = JwtCreator.CreateJwt(privateKey, role: "Admin");
    //     var publicKey = privateKey.PublicKey;

    //     Environment.SetEnvironmentVariable("ALLOWED_ADMIN_PUBLIC_KEY", publicKey.ToHex(true));

    //     var context = new DefaultHttpContext();
    //     context.Request.Headers["Authorization"] = $"Bearer {jwt}";

    //     var handler = new ES256KAuthenticationHandler(
    //         _optionsMonitor.Object,
    //         _loggerFactory.Object,
    //         _encoder.Object,
    //         _clock.Object
    //     );

    //     await handler.InitializeAsync(
    //         new AuthenticationScheme("ES256K", null, typeof(ES256KAuthenticationHandler)),
    //         context
    //     );

    //     var result = await handler.AuthenticateAsync();

    //     Assert.True(result.Succeeded);
    //     Assert.NotNull(result.Principal);
    //     Assert.Equal(publicKey.ToString(), result.Principal.FindFirst("public_key")?.Value);
    // }

    // [Fact]
    // public async Task HandleAuthenticateAsync_InvalidAdminKey_ReturnsFail()
    // {
    //     var privateKey = new PrivateKey();
    //     var jwt = JwtCreator.CreateJwt(privateKey, role: "Admin");

    //     Environment.SetEnvironmentVariable(
    //         "ALLOWED_ADMIN_PUBLIC_KEY",
    //         new PrivateKey().PublicKey.ToHex(true)
    //     );

    //     var context = new DefaultHttpContext();
    //     context.Request.Headers["Authorization"] = $"Bearer {jwt}";

    //     var handler = new ES256KAuthenticationHandler(
    //         _optionsMonitor.Object,
    //         _loggerFactory.Object,
    //         _encoder.Object,
    //         _clock.Object
    //     );

    //     await handler.InitializeAsync(
    //         new AuthenticationScheme("ES256K", null, typeof(ES256KAuthenticationHandler)),
    //         context
    //     );

    //     var result = await handler.AuthenticateAsync();

    //     Assert.False(result.Succeeded);
    //     Assert.Null(result.Principal);
    // }

    [Fact]
    public async Task HandleAuthenticateAsync_MissingToken_ReturnsFail()
    {
        var context = new DefaultHttpContext();
        var handler = CreateHandler();

        await handler.InitializeAsync(
            new AuthenticationScheme("ES256K", null, typeof(ES256KAuthenticationHandler)),
            context
        );

        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
        Assert.Null(result.Principal);
        Assert.Contains("Missing or invalid Authorization header.", result.Failure.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_InvalidTokenFormat_ReturnsFail()
    {
        var context = new DefaultHttpContext();
        context.Request.Headers["Authorization"] = "Bearer invalid.token.format";

        var handler = CreateHandler();

        await handler.InitializeAsync(
            new AuthenticationScheme("ES256K", null, typeof(ES256KAuthenticationHandler)),
            context
        );

        var result = await handler.AuthenticateAsync();

        Assert.False(result.Succeeded);
        Assert.Null(result.Principal);
        Assert.Contains("Invalid token.", result.Failure.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_FreshClientToken_ReturnsSuccess()
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);

        var result = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    now.ToUnixTimeSeconds(),
                    now.AddMinutes(60).ToUnixTimeSeconds()
                )
            )
        );

        Assert.True(result.Succeeded, result.Failure?.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_ExpiredToken_ReturnsFail()
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);

        var result = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    now.AddHours(-2).ToUnixTimeSeconds(),
                    now.AddHours(-1).ToUnixTimeSeconds()
                )
            )
        );

        Assert.False(result.Succeeded);
        Assert.Null(result.Principal);
        Assert.Equal("Token expired.", result.Failure!.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_ExpiredWithinClockSkew_ReturnsSuccess()
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);
        var expiredAgo = _options.ClockSkew - TimeSpan.FromSeconds(30);

        var result = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    now.AddMinutes(-60).Subtract(expiredAgo).ToUnixTimeSeconds(),
                    now.Subtract(expiredAgo).ToUnixTimeSeconds()
                )
            )
        );

        Assert.True(result.Succeeded, result.Failure?.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_IssuedInTheFuture_ReturnsFail()
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);

        var result = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    now.AddHours(1).ToUnixTimeSeconds(),
                    now.AddHours(2).ToUnixTimeSeconds()
                )
            )
        );

        Assert.False(result.Succeeded);
        Assert.Equal("Token issued in the future.", result.Failure!.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_LifetimeLongerThanAllowed_ReturnsFail()
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);

        var result = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    now.ToUnixTimeSeconds(),
                    now.AddYears(1).ToUnixTimeSeconds()
                )
            )
        );

        Assert.False(result.Succeeded);
        Assert.Equal("Token lifetime too long.", result.Failure!.Message);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task HandleAuthenticateAsync_MissingLifetime_ReturnsFail(bool hasIat, bool hasExp)
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);

        var result = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    hasIat ? now.ToUnixTimeSeconds() : null,
                    hasExp ? now.AddMinutes(60).ToUnixTimeSeconds() : null
                )
            )
        );

        Assert.False(result.Succeeded);
        Assert.Equal("Token lifetime is missing.", result.Failure!.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_LifetimeNotRequired_AcceptsOldTokens()
    {
        var privateKey = new PrivateKey();
        var now = DateTimeOffset.UtcNow;
        SetNow(now);
        _options.RequireLifetime = false;

        var expired = await AuthenticateAsync(
            CreateToken(
                privateKey,
                UserPayload(
                    privateKey,
                    now.AddHours(-2).ToUnixTimeSeconds(),
                    now.AddHours(-1).ToUnixTimeSeconds()
                )
            )
        );
        var withoutLifetime = await AuthenticateAsync(
            CreateToken(privateKey, UserPayload(privateKey, null, null))
        );

        Assert.True(expired.Succeeded, expired.Failure?.Message);
        Assert.True(withoutLifetime.Succeeded, withoutLifetime.Failure?.Message);
    }

    [Fact]
    public async Task HandleAuthenticateAsync_RecordedTokenAfterItExpired_ReturnsFail()
    {
        SetNow(DateTimeOffset.FromUnixTimeSeconds(RecordedTokenIssuedAt).AddDays(1));

        var result = await AuthenticateAsync(RecordedClientToken);

        Assert.False(result.Succeeded);
        Assert.Equal("Token expired.", result.Failure!.Message);
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
