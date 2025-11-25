using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Google.Apis.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using StackExchange.Redis;

// This is shared TyR API logic. We include the date of latest
// revision here to make sure it is the latest.
// 2025-11-19

#pragma warning disable IDE0130 // Wrong namespace
namespace Tyr.Framework;

internal static class TyrHost
{
    public static async Task RunTyrApp(string appNamespace, bool? isDebug = null)
    {
#if DEBUG
        isDebug ??= true;
#else
        isDebug ??= false;
#endif

        var builder = CreateBuilder();
        builder.Configuration["isDebug"] = isDebug.Value.ToString().ToLowerInvariant();
        var config = builder.CreateTyrConfiguration(appNamespace);
        await builder.ConfigureTyrApplicationBuilderAsync(config)
            .ConfigureAwait(false);

        var app = builder.Build();
        app.ConfigureTyrApplication(config);
        await app.RunAsync()
            .ConfigureAwait(false);
    }

    public static WebApplicationBuilder CreateBuilder(string[]? args = null)
    {
        args ??= [];

        // We need all secrets in environment variables before we start the host registration.
        // Read the files from Docker secrets if they exist.
        DotNetEnv.Env.Load("/run/secrets/global-secrets.env");
        DotNetEnv.Env.Load("/run/secrets/secrets.env");

        return WebApplication.CreateBuilder(args);
    }
}

internal sealed record DataProtectionConfiguration(
    string DataProtectionKeysPath,
    string DataProtectionCertPath,
    string DataProtectionCertPassword,
    bool StoreDataProtectionKeysOnCache)
{
    public static DataProtectionConfiguration Load(IConfiguration configuration, bool storeDataProtectionKeysOnCache = true)
    {
        // If keys are not stored on shared cache - /app/dataprotection is used.
        var keysPath = "dataprotection";

        // If docker secrets are not used - /app/df.pfx is used.
        var certPath = File.Exists("/run/secrets/dp.pfx")
            ? "/run/secrets/dp.pfx"
            : "df.pfx";

        // If not debug mode - read DbCertPassword config variable or fail.
        var certPassword = configuration.IsDebug()
            ? string.Empty
            : configuration.ReadConfigOrThrow("DpCertPassword");

        return new(
            DataProtectionKeysPath: keysPath,
            DataProtectionCertPath: certPath,
            DataProtectionCertPassword: certPassword,
            StoreDataProtectionKeysOnCache: storeDataProtectionKeysOnCache);
    }
}

internal sealed record LoggingConfiguration(
    string SeqUri,
    string SeqApiKey)
{
    public static LoggingConfiguration Load(IConfiguration configuration)
    {
        var isDebug = configuration.IsDebug();

        return new(
            SeqUri: isDebug ? string.Empty : configuration.ReadConfigOrThrow("SeqUri"),
            SeqApiKey: isDebug ? string.Empty : configuration.ReadConfigOrThrow("SeqApiKey"));
    }
}

internal sealed record AuthConfiguration(
    string AuthCookieName,
    TimeSpan AuthCookieExpiration,
    IEnumerable<string> AllowedCookieDomains,
    string JwtIssuer,
    string JwtAudience,
    string MachineAuthenticationAuthority)
{
    public static AuthConfiguration Load(IConfiguration configuration)
    {
        var environment = configuration.TryReadConfig("Environment") ?? "Production";
        var authCookieName = configuration.TryReadConfig("AuthCookieName") ?? "TyrAuthSession";
        if (environment != "Production")
            authCookieName = $"{authCookieName}_{environment}";

        return new(
            AuthCookieName: authCookieName,
            AuthCookieExpiration: TimeSpan.FromDays(1.8),
            AllowedCookieDomains: configuration.TryReadConfig("AllowedCookieDomains")?.Split(';')
                ?? ["typingrealm.com", "typingrealm.org"],
            JwtIssuer: "https://accounts.google.com",
            JwtAudience: configuration.TryReadConfig("JwtAudience")
                ?? "400839590162-24pngke3ov8rbi2f3forabpaufaosldg.apps.googleusercontent.com",
            MachineAuthenticationAuthority: configuration.TryReadConfig("MachineAuthenticationAuthority")
                ?? "https://auth.typingrealm.com");
    }
}

internal sealed record CorsConfiguration(
    IEnumerable<string> AllowedOrigins)
{
    public static CorsConfiguration Load(IConfiguration configuration)
    {
        var origins = configuration.TryReadConfig("CorsOrigins")?.Split(';').ToList()
            ?? ["https://*.typingrealm.com", "https://*.typingrealm.org"];

        if (!configuration.IsProduction())
        {
            // TODO: Log this.
            //logger.LogWarning("Environment is not production, allowing localhost CORS.");
            origins.Add("http://localhost:4200");
            origins.Add("https://localhost:4200");
        }

        return new(AllowedOrigins: origins);
    }
}

internal sealed record CacheConfiguration(
    string? GlobalCacheConnectionString,
    string? CacheConnectionString)
{
    public static CacheConfiguration Load(IConfiguration configuration)
    {
        var globalCacheConnectionString = configuration.TryReadConfig("GlobalCacheConnectionString");
        if (globalCacheConnectionString is not null)
            globalCacheConnectionString += ",abortConnect=false";

        var cacheConnectionString = configuration.TryReadConfig("CacheConnectionString");
        if (cacheConnectionString is not null)
            cacheConnectionString += ",abortConnect=false,defaultDatabase=1";

        return new(
            GlobalCacheConnectionString: globalCacheConnectionString,
            CacheConnectionString: cacheConnectionString);
    }
}

internal sealed record TyrHostConfiguration(
    string UniqueAppName,
    string Environment,
    CacheConfiguration CacheConfiguration,
    DataProtectionConfiguration DataProtectionConfiguration,
    AuthConfiguration AuthConfiguration,
    LoggingConfiguration LoggingConfiguration,
    CorsConfiguration CorsConfiguration)
{
    public bool IsDebug { get; private init; }
    public string UniqueAppKey => $"{Environment}_{UniqueAppName}";

    /// <param name="appNamespace">Application namespace pattern, for logging Verbose logs.</param>
    public static TyrHostConfiguration Default(IConfiguration configuration, string appNamespace)
    {
        return new(
            UniqueAppName: appNamespace,
            Environment: configuration.GetEnvironment(),
            CacheConfiguration: CacheConfiguration.Load(configuration),
            DataProtectionConfiguration: DataProtectionConfiguration.Load(configuration),
            AuthConfiguration: AuthConfiguration.Load(configuration),
            LoggingConfiguration: LoggingConfiguration.Load(configuration),
            CorsConfiguration: CorsConfiguration.Load(configuration))
        {
            IsDebug = configuration.IsDebug()
        };
    }
}

internal static class ConfigurationExtensions
{
    public static string ReadConfigOrThrow(this IConfiguration configuration, string name)
    {
        return configuration.TryReadConfig(name) ?? throw new InvalidOperationException($"Cannot read {name} from configuration.");
    }

    public static string? TryReadConfig(this IConfiguration configuration, string name)
    {
        return configuration[name];
    }

    public static bool IsDebug(this IConfiguration configuration)
    {
        return configuration["isDebug"] == "true";
    }

    public static string GetEnvironment(this IConfiguration configuration)
    {
        return configuration.TryReadConfig("Environment") ?? "Production";
    }

    public static bool IsProduction(this IConfiguration configuration)
    {
        return configuration.GetEnvironment() == "Production";
    }
}

// TODO: When Redis is required for host - ensure it doesn't start without valid environment variable.
internal static class HostExtensions
{
    public static readonly int DataProtectionDatabase = 5; // DataProtection database in cache/Redis.
    public static readonly string PodId = Guid.NewGuid().ToString();
    public static readonly string ConsoleLogOutputTemplate = "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}{NewLine}{Message:lj}{NewLine}{Exception}{NewLine}";

    public static TyrHostConfiguration CreateTyrConfiguration(this IHostApplicationBuilder app, string appNamespace)
        => TyrHostConfiguration.Default(app.Configuration, appNamespace);

    public static async ValueTask ConfigureTyrApplicationBuilderAsync(
        this WebApplicationBuilder builder, TyrHostConfiguration config)
    {
        // Logging.
        var loggerBuilder = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Tyr", LogEventLevel.Verbose)
            .MinimumLevel.Override(config.UniqueAppName, LogEventLevel.Verbose)
            .WriteTo.Console(outputTemplate: ConsoleLogOutputTemplate)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Pod", PodId)
            .ReadFrom.Configuration(builder.Configuration);

        if (!config.IsDebug)
        {
            loggerBuilder.WriteTo.Seq(
                config.LoggingConfiguration.SeqUri,
                apiKey: config.LoggingConfiguration.SeqApiKey);
        }

        var serilogLogger = loggerBuilder.CreateLogger();
        builder.Host.UseSerilog(serilogLogger);
        using var loggerFactory = new LoggerFactory(new[] { new SerilogLoggerProvider(serilogLogger) });
        var logger = loggerFactory.CreateLogger<TyrHostConfiguration>();

        // Add OpenAPI documentation.
        builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSchemeTransformer>());

        // Add caching.
        IConnectionMultiplexer? redis = null;
        if (config.CacheConfiguration.CacheConnectionString is not null)
        {
            redis = await ConnectionMultiplexer.ConnectAsync(config.CacheConfiguration.CacheConnectionString)
                .ConfigureAwait(false);

            builder.Services.AddSingleton<IConnectionMultiplexer>(redis);
        }

        // Data protection, needed for Cookie authentication.
        if (!config.IsDebug)
        {
            logger.LogInformation("Reading data protection certificate from {CertPath}", config.DataProtectionConfiguration.DataProtectionCertPath);
            var certBytes = await File.ReadAllBytesAsync(config.DataProtectionConfiguration.DataProtectionCertPath).ConfigureAwait(false);
            var cert = X509CertificateLoader.LoadPkcs12(certBytes, config.DataProtectionConfiguration.DataProtectionCertPassword);

            var dpBuilder = builder.Services.AddDataProtection();
            // Unique name per environment - all apps can be signed in with the same cookie.
            dpBuilder.SetApplicationName($"TyR-{config.Environment}");

            if (config.CacheConfiguration.GlobalCacheConnectionString is not null)
            {
                logger.LogInformation("Global cache connection string is set, saving DataProtection to global cache.");
                var globalCache = await ConnectionMultiplexer.ConnectAsync(config.CacheConfiguration.GlobalCacheConnectionString)
                    .ConfigureAwait(false);

                var dataProtectionKey = $"data-protection-{config.Environment}";
                dpBuilder = dpBuilder.PersistKeysToStackExchangeRedis(() => globalCache.GetDatabase(DataProtectionDatabase), dataProtectionKey);
            }
            else
                dpBuilder = dpBuilder.PersistKeysToFileSystem(new DirectoryInfo(config.DataProtectionConfiguration.DataProtectionKeysPath));

            dpBuilder.ProtectKeysWithCertificate(cert);
        }

        // CORS.
        builder.Services.AddCors();

        // Authentication.
        {
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddTransient<IUserProvider, GoogleUserProvider>();
            builder.Services.AddTransient<User>(ctx => ctx.GetRequiredService<IUserProvider>().GetUser());
            builder.Services.AddAuthorization();
            builder.Services.AddAuthentication("TyrAuthenticationScheme")
                .AddPolicyScheme("TyrAuthenticationScheme", JwtBearerDefaults.AuthenticationScheme, options =>
                {
                    options.ForwardSignOut = CookieAuthenticationDefaults.AuthenticationScheme;
                    options.ForwardDefaultSelector = context =>
                    {
                        if (context.Request.Cookies.ContainsKey(config.AuthConfiguration.AuthCookieName))
                        {
                            logger.LogInformation("Default selector is choosing cookie because cookie is present");
                            return CookieAuthenticationDefaults.AuthenticationScheme;
                        }

                        logger.LogInformation("Default selector is choosing JWT because cookie is not present");
                        return JwtBearerDefaults.AuthenticationScheme;
                    };
                })
                .AddCookie(options =>
                {
                    options.CookieManager = new TyrCookieManager(config.AuthConfiguration.AllowedCookieDomains, logger);
                    options.Cookie.HttpOnly = true;
                    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
                    options.Cookie.SameSite = SameSiteMode.Strict;
                    options.Cookie.Name = config.AuthConfiguration.AuthCookieName;
                    //options.Cookie.Domain = config.CookiesDomain;
                    options.ExpireTimeSpan = config.AuthConfiguration.AuthCookieExpiration;
                    options.SlidingExpiration = true;
                    options.Events.OnRedirectToLogin = context =>
                    {
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        return Task.CompletedTask;
                    };
                    options.Events.OnCheckSlidingExpiration = context =>
                    {
                        if (context.ShouldRenew)
                            UpdateAuthInfoCookie(
                                context,
                                context.HttpContext,
                                config.AuthConfiguration.AuthCookieName,
                                config.AuthConfiguration.AllowedCookieDomains);

                        return Task.CompletedTask;
                    };
                    options.Events.OnSignedIn = context =>
                    {
                        logger.LogInformation("User has signed in, updating auth-info cookie");
                        UpdateAuthInfoCookie(
                            context,
                            context.HttpContext,
                            config.AuthConfiguration.AuthCookieName,
                            config.AuthConfiguration.AllowedCookieDomains);

                        return Task.CompletedTask;
                    };
                })
                .AddJwtBearer(options =>
                {
                    options.TokenValidationParameters.ValidIssuer = config.AuthConfiguration.JwtIssuer;
                    options.TokenValidationParameters.ValidAudience = config.AuthConfiguration.JwtAudience;
                    options.TokenValidationParameters.SignatureValidator = delegate (string token, TokenValidationParameters parameters)
                    {
                        GoogleJsonWebSignature.ValidateAsync(token, new GoogleJsonWebSignature.ValidationSettings
                        {
                            Audience = [config.AuthConfiguration.JwtAudience]
                        });

                        return new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(token);
                    };

                    options.Events = new JwtBearerEvents
                    {
                        OnTokenValidated = async context =>
                        {
                            var principal = context.Principal ?? throw new InvalidOperationException("No principal.");
                            var identity = new ClaimsIdentity(principal.Claims, CookieAuthenticationDefaults.AuthenticationScheme);
                            var authProperties = new AuthenticationProperties { IsPersistent = true };

                            logger.LogInformation("Token is validated and user is signed in, creating a cookie (SignInAsync)");
                            await context.HttpContext.SignInAsync(
                                CookieAuthenticationDefaults.AuthenticationScheme,
                                new ClaimsPrincipal(identity),
                                authProperties).ConfigureAwait(false);
                            logger.LogInformation("Successfully signed in with cookie auth");
                        }
                    };
                })
                .AddJwtBearer("MachineScheme", options =>
                {
                    options.Authority = config.AuthConfiguration.MachineAuthenticationAuthority;
                    options.RequireHttpsMetadata = false;
                    options.TokenValidationParameters.ValidateAudience = false;
                });
        }
    }

    public static void ConfigureTyrApplication(
        this WebApplication app, TyrHostConfiguration config)
    {
        // Log request information with Serilog.
        app.UseSerilogRequestLogging();

        var logger = app.Services.GetRequiredService<ILogger<TyrHostConfiguration>>();
        app.MapOpenApi(); // OpenAPI document.
        app.MapScalarApiReference("docs"); // Scalar on "/docs" url.

        app.UseCors(builder =>
        {
            builder = builder.SetIsOriginAllowedToAllowWildcardSubdomains();

            builder
                .WithOrigins(config.CorsConfiguration.AllowedOrigins.ToArray())
                .AllowAnyMethod()
                .AllowCredentials() // Needed for cookies.
                .WithHeaders("Authorization", "Content-Type");
        });

        app.UseAuthentication(); // Mandatory to register AFTER CORS.
        app.UseAuthorization();

        // Add logout endpoint for removing the cookie.
        app.MapPost("/auth/logout", async (HttpResponse _, HttpContext context) =>
        {
            await context.SignOutAsync().ConfigureAwait(false);
            UpdateAuthInfoCookie(
                null,
                context,
                config.AuthConfiguration.AuthCookieName,
                config.AuthConfiguration.AllowedCookieDomains,
                delete: true);
        })
            .WithTags("Authentication")
            .WithSummary("Sign out current user")
            .WithDescription("Signs out current user (removes the cookie) so you can sign in with a different login.")
            .RequireAuthorization();

        // Separate url for healthchecks.
        app.MapGet("/health", () => DateTime.UtcNow)
            .WithTags("Diagnostics")
            .WithSummary("Healthcheck")
            .WithDescription("Responds with 200 when healthy");

        app.MapGet("/pod", () => PodId);

        // Add diagnostics endpoint.
        app.MapGet("/diag", () => DateTime.UtcNow)
            .WithTags("Diagnostics")
            .WithSummary("Show diagnostics information")
            .WithDescription("Shows current UTC time of this API pod");

        app.MapGet("/diag/auth", () => DateTime.UtcNow)
            .WithTags("Diagnostics")
            .WithSummary("Show diagnostics information")
            .WithDescription("Shows current UTC time of this API pod")
            .RequireAuthorization(policy =>
            {
                policy.AuthenticationSchemes = [JwtBearerDefaults.AuthenticationScheme, "MachineScheme"];
                policy.RequireAuthenticatedUser();
            });

        app.MapGet("/diag/auth/machine", () => DateTime.UtcNow)
            .WithTags("Diagnostics")
            .WithSummary("Show diagnostics information")
            .WithDescription("Shows current UTC time of this API pod")
            .RequireAuthorization(policy =>
            {
                policy.AuthenticationSchemes = ["MachineScheme"];
                policy.RequireAuthenticatedUser();
            });

        app.MapGet("/diag/auth/user", () => DateTime.UtcNow)
            .WithTags("Diagnostics")
            .WithSummary("Show diagnostics information")
            .WithDescription("Shows current UTC time of this API pod")
            .RequireAuthorization(policy =>
            {
                policy.AuthenticationSchemes = [JwtBearerDefaults.AuthenticationScheme];
                policy.RequireAuthenticatedUser();
            });
    }

    // Hacky implementation to reuse the code.
    // TODO: Refactor.
    private static void UpdateAuthInfoCookie(
        PrincipalContext<CookieAuthenticationOptions>? context,
        HttpContext httpContext,
        string authCookieName,
        IEnumerable<string> allowedDomains,
        bool delete = false)
    {
        var host = httpContext.Request.Host.Host;
        var domain = allowedDomains.FirstOrDefault(
            domain => host.EndsWith(domain, StringComparison.InvariantCultureIgnoreCase))
            ?? throw new InvalidOperationException("Domain is not allowed for cookies.");

        DateTimeOffset? expires = null;
        if (context != null)
        {
            var expirationTime = context.Options.ExpireTimeSpan - TimeSpan.FromSeconds(10); // Account for this code running.
            expires = DateTimeOffset.UtcNow.Add(expirationTime);
        }

        // Expire the cookie to delete it.
        if (delete || context == null)
            expires = DateTimeOffset.UtcNow.Subtract(TimeSpan.FromDays(1));

        if (expires == null)
            throw new InvalidOperationException("Wrong flow. Shouldn't happen.");

        httpContext.Response.Cookies.Append(
            $"{authCookieName}_Info",
            context == null ? string.Empty : $"{expires}|{context.Principal?.Claims.FirstOrDefault(x => x.Type == "picture")?.Value ?? string.Empty}",
            new CookieOptions
            {
                HttpOnly = false,
                Secure = true,
                SameSite = SameSiteMode.Strict,
                Domain = domain,
                Expires = expires
            });
    }
}

internal sealed class BearerSchemeTransformer(IAuthenticationSchemeProvider authenticationSchemeProvider)
    : IOpenApiDocumentTransformer
{
    public async Task TransformAsync(
        OpenApiDocument document,
        OpenApiDocumentTransformerContext context,
        CancellationToken cancellationToken)
    {
        var authenticationSchemes = await authenticationSchemeProvider.GetAllSchemesAsync().ConfigureAwait(false);
        if (authenticationSchemes.Any(authScheme => authScheme.Name == JwtBearerDefaults.AuthenticationScheme))
        {
            var requirements = new Dictionary<string, IOpenApiSecurityScheme>
            {
                ["Bearer"] = new OpenApiSecurityScheme
                {
                    Type = SecuritySchemeType.Http,
                    Scheme = "bearer",
                    In = ParameterLocation.Header,
                    BearerFormat = "Json Web Token"
                }
            };
            document.Components ??= new OpenApiComponents();
            document.Components.SecuritySchemes = requirements;
        }
    }
}

internal sealed class TyrCookieManager : ICookieManager
{
    private readonly ChunkingCookieManager _manager = new();
    private readonly IEnumerable<string> _allowedDomains;
    private readonly Microsoft.Extensions.Logging.ILogger _logger;

    public TyrCookieManager(IEnumerable<string> allowedDomains, Microsoft.Extensions.Logging.ILogger logger)
    {
        _allowedDomains = allowedDomains;
        _logger = logger;
    }

    public string? GetRequestCookie(HttpContext context, string key)
    {
        foreach (var rootDomain in _allowedDomains)
        {
            if (context.Request.Host.Host.EndsWith(rootDomain, StringComparison.InvariantCultureIgnoreCase))
            {
                _logger.LogInformation("Getting request cookie for domain {Domain} and key {Key}, from host {Host}", rootDomain, key, context.Request.Host.Host);
                return _manager.GetRequestCookie(context, key);
            }
        }

        _logger.LogInformation("Could not get request cookie for key {Key}", key);
        return null;
    }

    public void AppendResponseCookie(HttpContext context, string key, string? value, CookieOptions options)
    {
        foreach (var rootDomain in _allowedDomains)
        {
            if (context.Request.Host.Host.EndsWith(rootDomain, StringComparison.InvariantCultureIgnoreCase))
            {
                options.Domain = rootDomain;
                _logger.LogInformation("Set cookie options Domain to {Domain} and appending response cookie for key {Key}", rootDomain, key);
                _manager.AppendResponseCookie(context, key, value, options);
                return;
            }
        }

        _logger.LogInformation("Appending cookie for key {Key} is not allowed", key);
        throw new InvalidOperationException("Domain is not allowed for cookies.");
    }

    public void DeleteCookie(HttpContext context, string key, CookieOptions options)
    {
        foreach (var rootDomain in _allowedDomains)
        {
            if (context.Request.Host.Host.EndsWith(rootDomain, StringComparison.InvariantCultureIgnoreCase))
            {
                options.Domain = rootDomain;
                _logger.LogInformation("Set cookie options Domain to {Domain} and deleting cookie for key {Key}", rootDomain, key);
                _manager.DeleteCookie(context, key, options);
                return;
            }
        }

        _logger.LogInformation("Deleting cookie for key {Key} is not allowed", key);
        throw new InvalidOperationException("Domain is not allowed for cookies.");
    }
}

# region Authentication

public sealed record User(string UserId);
public interface IUserProvider
{
    User GetUser();
}
public sealed class GoogleUserProvider(IHttpContextAccessor httpContextAccessor) : IUserProvider
{
    public User GetUser()
    {
        var user = httpContextAccessor.HttpContext?.User;
        var sub = user?.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new InvalidOperationException("User is not authenticated.");

        return new($"google_{sub}");
    }
}

#endregion
