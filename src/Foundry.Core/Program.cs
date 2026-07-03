using System.Threading.RateLimiting;
using Foundry.Core.Data;
using Foundry.Core.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Foundry.Core.Areas.Admin.Services;
using Foundry.Core.Models.Business;
using Foundry.Core.Models.WhiteLabel;
using Foundry.Core.Services;
using Foundry.Core.Services.Analytics;
using Foundry.Core.Services.Api;
using Foundry.Core.Services.Api.Docs;
using Foundry.Core.Services.Api.Hmac;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Foundry.Core.Services.Build;
using Foundry.Core.Services.Catalog;
using Foundry.Core.Services.Email;
using Foundry.Core.Services.Payments;
using Foundry.Core.Services.Pricing;
using Foundry.Core.Services.Recipe;
using Foundry.Core.Services.Startup;
using Foundry.Core.Services.Web;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.UI.Services;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Serilog;

// ---- Bootstrap Serilog early so even startup failures are captured (console + rolling file). ----
// The logs directory is configurable via Serilog:LogDir (default ContentRoot-relative "logs/").
var bootstrapBuilder = WebApplication.CreateBuilder(args);
var logDir = bootstrapBuilder.Configuration["Serilog:LogDir"] ?? "logs";
if (!Path.IsPathRooted(logDir))
{
    logDir = Path.Combine(bootstrapBuilder.Environment.ContentRootPath, logDir);
}
Directory.CreateDirectory(logDir);

var builder = bootstrapBuilder;

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext()
    .WriteTo.Console()
    .WriteTo.File(
        Path.Combine(logDir, "foundry-.log"),
        rollingInterval: RollingInterval.Day,
        retainedFileCountLimit: 31));

// ---- Database (EF Core + SQLite, self-contained file DB) ----
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");

// ---- DB-backed configuration provider: surface the NON-SECRET AppSettings rows into IConfiguration so an
//      operator's runtime edits override committed appsettings/env for EVERY bound options type. Added LAST
//      so it wins at bind time. It runs during the configuration build (before DI), opening its own SQLite
//      connection; a missing table on a fresh DB is swallowed (it loads empty, then the seeder reloads it).
//      The single built provider instance is captured on the source so the seeder (post-seed) and the
//      change-token binder (post-edit) reload that SAME instance. Secrets are excluded  -  they go through
//      ISecretResolver (DB-encrypted-first -> env), never plaintext config.
var appSettingsConfigSource = new Foundry.Core.Services.Settings.AppSettingsConfigurationSource(connectionString);
// builder.Configuration is a ConfigurationManager; add the source via its IConfigurationBuilder face so it
// builds immediately (capturing the provider instance on the source) and sits LAST in the precedence chain.
((IConfigurationBuilder)builder.Configuration).Add(appSettingsConfigSource);

builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(connectionString)
        // Per-connection PRAGMAs (busy_timeout) so concurrent background writers wait briefly for the
        // single SQLite writer instead of throwing SQLITE_BUSY. WAL is enabled once below at startup.
        .AddInterceptors(new Foundry.Core.Data.SqlitePragmaInterceptor()));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// ---- Identity (individual user accounts) + roles for the Admin area ----
builder.Services.AddDefaultIdentity<IdentityUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        // Lockout: brute-force defence on the password sign-in path.
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>()
    // Analytics-instrumented SignInManager: records every auth outcome and drives
    // visitor backfill / rotate-on-different-user. AddSignInManager keeps the
    // scaffolded Identity Razor pages resolving the subclass transparently.
    .AddSignInManager<Foundry.Core.Services.Analytics.AnalyticsSignInManager>();
// The analytics SignInManager + service need the current HttpContext.
builder.Services.AddHttpContextAccessor();
builder.Services.AddControllersWithViews(options =>
    // Belt-and-braces: every Admin-area controller requires the Admin role even if one forgets the
    // attribute (the area fails closed). Scoped to the Admin area  -  the public site stays anonymous.
    options.Conventions.Add(new AdminAreaAuthorizeConvention()));
builder.Services.AddRazorPages();

// ---- OpenAPI / Swagger for the /api/v1 reseller surface (interactive UI at /docs/api) ----
// Generates the OpenAPI document for the HMAC-authenticated /api/v1 endpoints only (Razor/MVC
// controllers + the anonymous analytics beacon are filtered out), feeds it the project's XML
// doc comments, and documents the X-CC-* HMAC signing scheme. See OpenApiExtensions.
builder.Services.AddCoinGeneratorsOpenApi();

// ---- Bundling + minification (LigerShark.WebOptimizer) ----
// Conservative, minify-IN-PLACE configuration: each pipeline's output path is the SAME as the
// source path, so existing <link>/<script> references in the layouts keep resolving unchanged
// (no view edits needed). We ONLY touch the site's own, non-prebuilt assets:
//   wwwroot/assets/theme-extras.css, /assets/nav-toggle.js, /assets/submit-pricing.js.
// We deliberately do NOT minify the already-minified theme bundles (main.css/main.js) or any
// prebuilt vendor/*.min.js  -  re-mangling those would risk breaking the site.
// Minification is disabled in Development (serve readable originals) and ON otherwise.
builder.Services.AddWebOptimizer(pipeline =>
{

    pipeline.MinifyCssFiles("/assets/theme-extras.css");
    pipeline.MinifyJsFiles("/assets/nav-toggle.js", "/assets/submit-pricing.js");

});

// ---- Real email: bind the Email section + register the MailKit sender as both
//      IEmailService (app code: Contact form, notifications) and Identity's IEmailSender
//      (confirmation / password-reset). LogOnly fallback keeps local dev working without a token.
builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection(EmailSettings.SectionName));
builder.Services.AddSingleton<MailKitEmailService>();
builder.Services.AddSingleton<IEmailService>(sp => sp.GetRequiredService<MailKitEmailService>());
builder.Services.AddSingleton<IEmailSender>(sp => sp.GetRequiredService<MailKitEmailService>());

// ---- Business identity (invoices, receipts, Contact-form destination). ----
builder.Services.Configure<BusinessOptions>(builder.Configuration.GetSection(BusinessOptions.SectionName));

// ---- Reverse-proxy awareness ----
// In production the app runs over plain HTTP behind nginx/caddy, so honour X-Forwarded-For/Proto to
// recover the real client IP (rate-limit partitioning) and scheme (HTTPS redirect / HSTS / Secure
// cookies / the API HTTPS check). Trust ONLY known proxies so the headers can't be spoofed: loopback
// by default (the proxy runs on the same host) plus any extra IPs in ForwardedHeaders:KnownProxies.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
    o.KnownProxies.Add(System.Net.IPAddress.Loopback);
    o.KnownProxies.Add(System.Net.IPAddress.IPv6Loopback);
    foreach (var ip in (builder.Configuration["ForwardedHeaders:KnownProxies"] ?? string.Empty)
                 .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        if (System.Net.IPAddress.TryParse(ip, out var addr)) o.KnownProxies.Add(addr);
    }
});

// ---- Rate limiting ----
// "auth"     -  the Identity endpoints (login/register/forgot), applied by route below.
// "public"   -  anonymous, cheap-to-spam reads/writes (the live /stats probe, coin Submit).
// "contact"  -  endpoints that send mail / write rows from anonymous input (contact form, newsletter).
// All partition on the real client IP (correct now that UseForwardedHeaders runs first).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    static string Ip(HttpContext c) => c.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    options.AddPolicy("auth", c =>
        RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    options.AddPolicy("public", c =>
        RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));

    options.AddPolicy("contact", c =>
        RateLimitPartition.GetFixedWindowLimiter(Ip(c), _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 5,
            Window = TimeSpan.FromMinutes(1),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
        }));
});

// ---- Admin allowlist + role seeder (config-seeded, idempotent) ----
builder.Services.Configure<AdminOptions>(builder.Configuration.GetSection(AdminOptions.SectionName));
builder.Services.AddHostedService<AdminSeeder>();

// ---- Go-live config validator: warns (never throws) about placeholder/missing config at boot. ----
builder.Services.AddHostedService<StartupValidator>();

// ---- Product-catalogue seeder: publish Pricing.cs products + the 62 coin variants to the DB ----
// Idempotent; runs at boot after db.Database.Migrate() has applied the AddProductCatalog tables.
builder.Services.AddHostedService<CatalogSeeder>();

// ---- White-label reseller API: options, HMAC stack, key resolver, secret protection, ApiHmac scheme. ----
builder.Services.Configure<WhiteLabelOptions>(builder.Configuration.GetSection(WhiteLabelOptions.SectionName));
builder.Services.Configure<HmacOptions>(builder.Configuration.GetSection(HmacOptions.SectionName));
builder.Services.AddMemoryCache();
// Stable application name so the DataProtection key ring is consistent across instances/restarts
// (reseller API + settings secrets are protected with it; a drifting name would make stored secrets
// unverifiable). PERSIST the key ring to disk (App_Data/keys) so a process restart / republish keeps the
// SAME ring  -  otherwise a regenerated in-memory ring would make every encrypted AppSetting undecryptable.
// CRITICAL: the key ring MUST live OUTSIDE the app dir. "App_Data/keys" resolves against the content
// root, which a publish/symlink-swap deploy REPLACES  -  so every deploy minted a brand-new ring and made
// every previously-encrypted AppSetting (Slack/Discord/GitHub tokens) permanently undecryptable. Allow an
// absolute override (DataProtection:KeysDir, e.g. a stable /home/ubuntu/foundry/data/dpkeys) so the ring
// persists across deploys; fall back to the in-app dir only when unset (dev).
var dataProtectionKeysDir = builder.Configuration["DataProtection:KeysDir"];
if (string.IsNullOrWhiteSpace(dataProtectionKeysDir))
{
    // In Production this MUST be set to a stable directory outside the app folder. Falling back to the
    // in-app App_Data/keys would let a publish/redeploy replace the key ring and make every encrypted
    // setting (Slack/Discord/GitHub tokens) permanently undecryptable  -  so fail fast instead of
    // silently re-keying. Dev keeps the convenient in-app fallback.
    if (!builder.Environment.IsDevelopment())
    {
        throw new InvalidOperationException(
            "DataProtection:KeysDir must be set in Production to a STABLE path outside the app directory " +
            "(e.g. /home/ubuntu/foundry/data/dpkeys). Without it the key ring lands in App_Data/keys, which a " +
            "redeploy replaces  -  re-keying the app and orphaning every encrypted setting. Set the " +
            "DataProtection__KeysDir environment variable and restart.");
    }
    dataProtectionKeysDir = ResolvePath(builder, "App_Data/keys");
}
Directory.CreateDirectory(dataProtectionKeysDir);
builder.Services.AddDataProtection()
    .SetApplicationName("Foundry.Core")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysDir));
builder.Services.AddSingleton<INonceCache, MemoryNonceCache>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ResellerSecretProtector>();
builder.Services.AddScoped<IHmacKeyResolver, ResellerHmacKeyResolver>();
builder.Services.AddScoped<HmacRequestValidator>();
builder.Services.AddScoped<ResellerService>();
builder.Services.AddHostedService<WhitelabelRoleSeeder>();

// ---- DB-backed runtime settings (operator-editable at /Admin/Settings, applied live, no restart) ----
// IMemoryCache + DataProtection are already registered above. The SettingsService is SCOPED (uses the
// DbContext). Non-secret edits now flow through the AppSettingsConfigurationProvider added to
// builder.Configuration above: a write trips SettingsService's change token, the reload binder reloads the
// provider, and every IOptionsMonitor re-binds  -  generalised to ALL options, not just Email/GitHub. Secrets
// resolve through ISecretResolver (DB-encrypted-first -> env), so no plaintext secret ever enters config.
builder.Services.AddSingleton<Foundry.Core.Services.Settings.SettingsSecretProtector>();
builder.Services.AddScoped<Foundry.Core.Services.Settings.SettingsService>();
builder.Services.AddSingleton<Foundry.Core.Services.Settings.ISecretResolver, Foundry.Core.Services.Settings.SecretResolver>();
// Register the config source as a singleton instance so the SettingsSeeder can reload its captured provider
// after the first-boot seed (the provider loaded empty pre-seed), and so the reload binder reaches the SAME
// instance the configuration build created.
builder.Services.AddSingleton(appSettingsConfigSource);
builder.Services.AddSingleton<IHostedService>(sp =>
    new Foundry.Core.Services.Settings.AppSettingsConfigReloadBinder(
        appSettingsConfigSource, sp.GetRequiredService<IServiceScopeFactory>()));
// NOTE: the factory-default settings seed (SettingsSeeder.ApplySeedAsync) runs INLINE in the startup
// scope right after Migrate (below), not as a hosted service  -  it must complete BEFORE the eagerly-built
// payment pools and the background workers bind their options.

// ---- First-run setup: readiness checks + setup-state authority + hard gate ----
// ReadinessChecks is SCOPED (Identity + secret resolver). SetupStateService is a SINGLETON so the gate's
// hot path is a cached boolean read; it resolves the scoped pieces through a fresh scope and invalidates
// its cache on the settings change token. The FirstRunGateMiddleware redirects every non-setup request to
// /setup until the required readiness set is met AND an Admin account exists.
builder.Services.AddScoped<Foundry.Core.Services.Setup.IReadinessChecks, Foundry.Core.Services.Setup.ReadinessChecks>();
builder.Services.AddSingleton<Foundry.Core.Services.Setup.ISetupStateService, Foundry.Core.Services.Setup.SetupStateService>();

// ---- DEVELOPMENT-ONLY demo-data seeder: top every domain table up to 100+ realistic fake rows ----
// Registered ONLY in Development (and re-checks the environment internally) and LAST among the
// seeders, so roles/admin/catalogue/reseller-role reconciliation all run first. Idempotent top-up:
// each table inserts only max(0, 100 - count) rows, so re-running on every startup never balloons
// the data. It can NEVER seed in Production.
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddHostedService<Foundry.Core.Services.Startup.DevDataSeeder>();
    // Dev-only admin login, additionally gated by the SeedDevAdmin flag (env SEED_DEV_ADMIN=true).
    builder.Services.AddHostedService<Foundry.Core.Areas.Admin.Services.DevAdminSeeder>();
    // Dev-only config seeder: encrypts the env-var secrets (+ the gitignored dev-secrets.json PAT) into the
    // DB-backed settings, seeds Business/Admin identity, and marks Setup:Complete so the first-run gate is
    // satisfied on a dev box. Idempotent (absent-only); opt out with SeedDevConfig=false / SEED_DEV_CONFIG=false.
    builder.Services.AddHostedService<Foundry.Core.Services.Startup.DevConfigSeeder>();
}

// ---- Cookie hardening (auth / session / antiforgery) ----
// Secure + HttpOnly + SameSite=Lax. Lax (not Strict) keeps the standard login redirect flow
// working (the post-login GET is a top-level navigation). SecurePolicy=Always in production;
// SameAsRequest in Development so the app still works over plain http locally.
// Security:AllowInsecureCookies (default false) opts a production deployment back to
// SameAsRequest for HTTP-only boxes that have no TLS yet but are otherwise locked down
// (e.g. an internal build box reachable only from the operator IP via the firewall).
var allowInsecureCookies = builder.Configuration.GetValue<bool>("Security:AllowInsecureCookies");
var cookieSecurePolicy = (builder.Environment.IsDevelopment() || allowInsecureCookies)
    ? CookieSecurePolicy.SameAsRequest
    : CookieSecurePolicy.Always;

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

builder.Services.Configure<AntiforgeryOptions>(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = cookieSecurePolicy;
});

builder.Services.Configure<CookiePolicyOptions>(options =>
{
    options.HttpOnly = Microsoft.AspNetCore.CookiePolicy.HttpOnlyPolicy.Always;
    options.MinimumSameSitePolicy = SameSiteMode.Lax;
    options.Secure = cookieSecurePolicy;
});

builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, ApiHmacAuthenticationHandler>(
        ApiHmacAuthenticationHandler.SchemeName, _ => { });

// ---- Build-handoff folders (resolved against the content root so they live under the app) ----
builder.Services.Configure<BuildFolderOptions>("BuildIntake", o =>
    o.Path = ResolvePath(builder, builder.Configuration["BuildIntake:Path"] ?? "App_Data/intake"));
builder.Services.Configure<BuildFolderOptions>("BuildOutput", o =>
    o.Path = ResolvePath(builder, builder.Configuration["BuildOutput:Path"] ?? "App_Data/output"));

// ---- Background-worker heartbeat registry (admin "Worker health" board) ----
// A singleton, in-memory map of worker name -> last tick/status/error. Each long-running hosted service
// beats once per loop iteration and reports errors from its catch blocks; the admin board reads a snapshot.
// Cheap (a couple of dictionary writes per cycle, no DB) and has no effect on the workers' behaviour.
builder.Services.AddSingleton<Foundry.Core.Services.Diagnostics.IWorkerHeartbeatRegistry,
    Foundry.Core.Services.Diagnostics.WorkerHeartbeatRegistry>();
// Reports the local build box's own host telemetry (CPU/RAM/disk/net) to the worker-health board, mirroring
// what remote agents send over their WSS keepalive.
builder.Services.AddHostedService<Foundry.Core.Services.Diagnostics.HostMetricsReporter>();

// ---- Service seams (default implementations; swap via DI when real providers land) ----
builder.Services.AddScoped<IPaymentProvider, FreeDemoPaymentProvider>();
builder.Services.AddSingleton<RecipeAssembler>();

// Custom wallet icons (paid tier): on-disk store + the build-time injector that brands the generated
// source tree. Both are stateless (singleton-safe).
builder.Services.AddSingleton<Foundry.Core.Services.Build.Icons.CoinIconStore>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Icons.IconInjector>();
builder.Services.AddSingleton<PolicyValidator>();
builder.Services.AddSingleton<IRecipeValidationService, RecipeValidationService>();
// FolderBuildHandoff still writes the recipe into the intake folder as an audit artifact and
// resolves output paths for downloads; the in-app BuildWorker is now the source of truth.
builder.Services.AddSingleton<IBuildHandoff, FolderBuildHandoff>();

// ---- In-app coin-generation engine (supersedes the folder-watching BuildStatusPoller) ----
// Bind BuildEngine, then post-configure to resolve relative WorkDir / BaseTrees[*].Path against
// the content root so committed config carries NO machine-specific absolute paths (portable).
builder.Services.Configure<BuildEngineOptions>(builder.Configuration.GetSection(BuildEngineOptions.SectionName));
builder.Services.PostConfigure<BuildEngineOptions>(opts =>
{
    opts.WorkDir = ResolvePath(builder, opts.WorkDir);
    foreach (var bt in opts.BaseTrees.Values)
    {
        if (!string.IsNullOrWhiteSpace(bt.Path))
        {
            bt.Path = ResolvePath(builder, bt.Path);
        }
    }
});
builder.Services.AddSingleton<BaseTreeProvider>();
// In Development the real foundry pipeline is disabled: the StubGenerationRunner returns a successful
// no-op so the build workflow (queue -> build -> zip -> Ready -> download) stays intact while debugging.
// The core foundry is proven separately; any faults under test here are website-side implementation.
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddSingleton<IGenerationRunner, StubGenerationRunner>();
}
else
{
    builder.Services.AddSingleton<IGenerationRunner, LibraryGenerationRunner>();
}
builder.Services.AddHostedService<BuildWorker>();

// ---- Build boxes (RemoteServers) + the additive Work Scheduler ----
// The website is the orchestrator: the BuildScheduler ASSIGNS Queued builds across the in-app library
// (the Internal box, capacity fixed 1) and remote Forge agents (capacity sized by hardware). It is an
// additive assignment layer  -  the BuildWorker above remains the single owner of EXECUTING internal
// builds, so with zero remote servers / no FORGE_LIB the legacy single-build path is preserved exactly.
// RemoteServerService is SCOPED (uses the DbContext); the seeder/endpoint resolve it via a fresh scope.
builder.Services.AddScoped<RemoteServerService>();
builder.Services.AddHostedService<RemoteServerSeeder>();
builder.Services.AddHostedService<BuildScheduler>();

// Post-build support services (WS6): GitHub repo automation + wallet compilation. CLI-tool based
// (gh/git/ssh/scp/cmake via ProcessRunner)  -  no NuGet client libs. Both features are DISABLED by
// default and degrade gracefully (clear-logged no-op) until an operator configures them:
//   GitHub  -> set GitHub:Enabled + GitHub:Org + the GH_TOKEN env var.
//   Compile -> set Compile:Enabled + Compile:Mode and (for ssh) Compile:Ssh:{Host,User,KeyPath}.
// The IPostBuildStep implementations (GitHubProvisionStep / CompileStep) auto-register via the scan
// below; these are the services they consume.
builder.Services.Configure<Foundry.Core.Services.Github.GitHubOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Github.GitHubOptions.SectionName));
builder.Services.Configure<Foundry.Core.Services.Build.Compile.CompileOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Compile.CompileOptions.SectionName));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Compile.ProcessRunner>();
builder.Services.AddSingleton<Foundry.Core.Services.Github.GitHubProvisioner>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Compile.WalletCompiler>();

// Operator GitHub-PAT least-privilege scope validator (read-only check against the GitHub API). The
// token is read from the env var (GH_TOKEN) at call time, never stored; only scope names are surfaced.
builder.Services.AddHttpClient(Foundry.Core.Services.Github.GitHubTokenValidator.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(10);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; token-scope-check)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
});
builder.Services.AddSingleton<Foundry.Core.Services.Github.GitHubTokenValidator>();

// Post-build steps (GitHub repo provisioning, wallet compilation, ...)  -  auto-discovered so new
// steps register by simply implementing IPostBuildStep. Scoped (run inside the build's job scope).
foreach (var stepType in typeof(Program).Assembly.GetTypes()
    .Where(t => typeof(Foundry.Core.Services.Build.IPostBuildStep).IsAssignableFrom(t)
        && t is { IsAbstract: false, IsInterface: false }))
{
    builder.Services.AddScoped(typeof(Foundry.Core.Services.Build.IPostBuildStep), stepType);
}

// ---- Forge command channel (WebSocket + HMAC transport to remote build agents) ----
// The agent dials OUT to the portal over WSS; the portal is the WS server (endpoint /forge/agent).
// DISABLED by default: with no ForgeAgents configured the endpoint accepts nothing. Per-agent shared
// secrets are read from the environment (never config/repo/logs); every frame is HMAC-verified +
// replay-guarded. The transport types are #if FORGE_LIB-guarded so the site still builds without the
// engine  -  when absent, IForgeDispatcher is a no-op and the endpoint returns 503.
builder.Services.Configure<Foundry.Core.Services.Forge.ForgeAgentOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Forge.ForgeAgentOptions.SectionName));
builder.Services.AddSingleton<Foundry.Core.Services.Forge.ForgeAgentRegistry>();
builder.Services.AddSingleton<Foundry.Core.Services.Forge.IForgeAgentRegistry>(
    sp => sp.GetRequiredService<Foundry.Core.Services.Forge.ForgeAgentRegistry>());
builder.Services.AddSingleton<Foundry.Core.Services.Forge.IForgeDispatcher, Foundry.Core.Services.Forge.ForgeDispatcher>();
builder.Services.AddSingleton<Foundry.Core.Services.Forge.ForgeChannelEndpoint>();

// ---- On-demand cloud build farm (Hyperstack provisioner + dynamic per-box agent secret) ----
// DISABLED by default: with Hyperstack:Enabled=false the provisioner makes NO HTTP calls (every method
// throws CloudProvisioningException before touching the network), and with no per-box secrets minted the
// cloud secret store always misses  -  so the Forge Hello resolves exactly as today (static agents only).
// Both are always SAFE to register: the typed HttpClient is created but never used while disabled, and
// the secret store is a singleton that resolves the scoped DbContext through a fresh scope per call.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.HyperstackOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.HyperstackOptions.SectionName));
builder.Services.AddHttpClient(Foundry.Core.Services.Build.Cloud.HyperstackProvisioner.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(60);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; build-farm)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.ICloudProvisioner, Foundry.Core.Services.Build.Cloud.HyperstackProvisioner>();
builder.Services.AddSingleton<Foundry.Core.Services.Forge.ICloudAgentSecretStore, Foundry.Core.Services.Forge.CloudAgentSecretStore>();

// COGS cost ledger (P9): a build box is an operating cost; this SCOPED service (it uses AppDbContext) opens a
// ledger line when a box is provisioned (hooked from RemoteServerService.UpsertCloudBoxAsync) and closes it
// (rate x hours) when the box is torn down (MarkCloudBoxTerminatedAsync). Cost is COMPUTED here  -  never billed
// from an API  -  so it always works, incl. while the provider is disabled / under test. Always SAFE to register.
builder.Services.AddScoped<Foundry.Core.Services.Build.Cloud.ICostLedger, Foundry.Core.Services.Build.Cloud.CostLedger>();

// BEST-EFFORT balance guard (P9): tries a configurable set of candidate billing endpoints (any/all may 404)
// and/or a MANUAL override balance, and blocks provisioning only when the balance is KNOWN and below the
// threshold. OFF BY DEFAULT  -  with no manual balance and no candidate endpoints the balance is always unknown
// and provisioning is never blocked. It degrades silently to "unknown" on any failure, so it can never ground
// the farm by failing to read. Bound from Hyperstack:BalanceGuard.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.BalanceGuardOptions>(
    builder.Configuration.GetSection("Hyperstack:BalanceGuard"));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IHyperstackBalance, Foundry.Core.Services.Build.Cloud.HyperstackBalance>();

// Stock-and-budget-aware tier ALLOCATION layer (between the raw provisioner and the future autoscaler).
// The price book reads GET /pricebook (cached, short TTL) and falls back to the configured per-GPU prices /
// CPU-only metered rates when disabled or on failure, so the two-model cost maths is always available. The
// allocator walks a tier's candidate chain, skipping over-budget / out-of-stock entries and handling
// create-time stock races by falling through. Both are always SAFE to register: they do nothing until
// invoked, and stay inert while disabled.
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IFlavorPriceBook, Foundry.Core.Services.Build.Cloud.HyperstackGpuPriceBook>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBuildBoxAllocator, Foundry.Core.Services.Build.Cloud.HyperstackBuildBoxAllocator>();

// Provision-orchestration glue ABOVE the allocator: mints a per-box id + HMAC secret, registers the secret,
// builds the box's cloud-init, allocates a box, and records the on-demand RemoteServer row on success
// (invalidating the secret with no row on exhaustion). Always SAFE to register: it does nothing until
// invoked, the cloud-init builder is a pure deterministic template, and it stays inert while disabled
// (the allocator exhausts via the disabled provisioner  -  no HTTP, no box, no leaked secret).
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.CloudInitBuilder>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IAgentIdentityFactory, Foundry.Core.Services.Build.Cloud.AgentIdentityFactory>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBuildBoxProvisioner, Foundry.Core.Services.Build.Cloud.BuildBoxProvisioner>();

// Autoscaling state machine (FarmScaler): grows/shrinks the on-demand cloud farm in response to the queued
// build backlog. INERT BY DEFAULT  -  it provisions/terminates NOTHING unless BOTH AutoScaling:Enabled AND
// Hyperstack:Enabled are true; with the defaults it is registered but every cycle is a no-op. Always SAFE to
// register: it gates on the two flags at the top of every cycle and resolves a fresh DB scope per cycle.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.AutoScalingOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.AutoScalingOptions.SectionName));
builder.Services.AddHostedService<Foundry.Core.Services.Build.Cloud.FarmScaler>();

// INDEPENDENT reaper + cost guard (P4): the cost-leak backstop that works even when the FarmScaler or the DB
// state is wrong, because its source of truth is the cloud PROVIDER's live fleet (what is ACTUALLY billing),
// not the DB. Each cycle it reaps orphaned / past-hard-cap / stale-row boxes, reconciles DB rows whose box
// vanished out-of-band, and ALARMS when the live fleet $/hr exceeds the spend ceiling (without killing healthy
// paid boxes). GATED: it makes provider API calls, so a cycle is a NO-OP unless BOTH Reaper:Enabled AND
// Hyperstack:Enabled are true  -  and Hyperstack ships off, so it is registered but inert by default. Always
// SAFE to register: it gates at the top of every cycle and resolves a fresh DB scope per cycle.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.ReaperOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.ReaperOptions.SectionName));
builder.Services.AddHostedService<Foundry.Core.Services.Build.Cloud.FleetReaper>();

// Opportunistic BACKFILL scheduler (P3b): rides a PAID box's idle, already-paid-for time to run best-effort
// maintenance (publish base bundle, ...). INERT BY DEFAULT  -  with Backfill:Enabled=false the hosted service is
// registered but every cycle is a no-op: it claims no task, calls no executor, and NEVER provisions or
// terminates anything (it only rides EXISTING boxes). The queue is scoped (uses AppDbContext); the registry
// resolves an executor by kind  -  BaseBundlePublish is REAL, the other kinds resolve to a NoOp stub for now.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.BackfillOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.BackfillOptions.SectionName));
builder.Services.AddScoped<Foundry.Core.Services.Build.Cloud.IBackfillQueue, Foundry.Core.Services.Build.Cloud.BackfillQueue>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBackfillExecutor, Foundry.Core.Services.Build.Cloud.BaseBundlePublishExecutor>();
// Stub executors for the not-yet-implemented kinds, so the registry is complete + extensible (a real
// executor later simply replaces the relevant registration). NoOp logs "not implemented" and completes.
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBackfillExecutor>(sp =>
    new Foundry.Core.Services.Build.Cloud.NoOpBackfillExecutor(
        Foundry.Core.Models.Build.BackfillKind.BaseTreeRefresh,
        sp.GetRequiredService<ILogger<Foundry.Core.Services.Build.Cloud.NoOpBackfillExecutor>>()));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBackfillExecutor>(sp =>
    new Foundry.Core.Services.Build.Cloud.NoOpBackfillExecutor(
        Foundry.Core.Models.Build.BackfillKind.SmokeMatrix,
        sp.GetRequiredService<ILogger<Foundry.Core.Services.Build.Cloud.NoOpBackfillExecutor>>()));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBackfillExecutor>(sp =>
    new Foundry.Core.Services.Build.Cloud.NoOpBackfillExecutor(
        Foundry.Core.Models.Build.BackfillKind.SpeculativePrebuild,
        sp.GetRequiredService<ILogger<Foundry.Core.Services.Build.Cloud.NoOpBackfillExecutor>>()));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IBackfillExecutorRegistry, Foundry.Core.Services.Build.Cloud.BackfillExecutorRegistry>();
builder.Services.AddHostedService<Foundry.Core.Services.Build.Cloud.BackfillScheduler>();

// ---- Day-ahead capacity planner (P11) ----
// Forecasts the next day's expected build/update volume, PULLS scheduled update/maintenance jobs FORWARD
// onto idle/spot capacity (NEVER more than 24h early  -  enforced on enqueue AND in the BackfillQueue claim),
// and emits ADVISORY peak-capacity sizing (it does NOT override the reactive FarmScaler). INERT BY DEFAULT  -
// with Planner:Enabled=false the hosted service is registered but every cycle is a no-op (no forecast, no
// enqueue, no change). Pulled-forward work rides the opportunistic backfill path: best-effort, spot/idle, and
// preempted by paid demand. Registered as a singleton so an admin view can read its CurrentPlan forecast.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.PlannerOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.PlannerOptions.SectionName));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.DayAheadPlanner>();
builder.Services.AddHostedService(sp =>
    sp.GetRequiredService<Foundry.Core.Services.Build.Cloud.DayAheadPlanner>());

// ---- Maintenance-fallback guard (P5) ----
// Most base maintenance (base-tree refresh + base-bundle publish) runs FREE via the day-ahead planner (P11) ->
// backfill (P3b) on idle/spot capacity. P5 covers the gap on a BUSY farm where backfill never gets idle
// capacity: when the base bundle is overdue it (1) re-enqueues the maintenance Backfill task (idempotent per
// day) so an idle farm runs it for free, and (2) ONLY as a last resort  -  gated by Hyperstack:Enabled AND a
// positive Maintenance:ProvisionWhenBusyMinutes  -  provisions ONE cheap spot box (tier cpu + Testing => <=$0.50
// cap) via the BuildBoxProvisioner so the backfill executors have somewhere to run; the FleetReaper tears it
// down once idle past the floor. It NEVER builds its own provisioning/termination and never interferes with
// paid capacity. INERT BY DEFAULT (Maintenance:Enabled=false). Registered as a singleton so an admin view can
// read its IsMaintenanceOverdue getter.
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.MaintenanceOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.MaintenanceOptions.SectionName));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.MaintenanceFallback>();
builder.Services.AddHostedService(sp =>
    sp.GetRequiredService<Foundry.Core.Services.Build.Cloud.MaintenanceFallback>());

// Artifact serving: a booting box fetches its self-contained forge-agent + base bundle from
// GET /forge/artifacts/{name}, gated by a SHORT-LIVED HMAC-signed bearer token the provisioner mints. This
// is INDEPENDENT of Hyperstack:Enabled (a box boots and fetches regardless) but useless without a valid
// token; the signing key is resolved from the env var NAMED in Artifacts:SigningKeyEnvVar (never in config),
// and minting/validation fail closed when it is unset. Always SAFE to register: the endpoint 401s without a
// token and 404s when no artifact file is present (e.g. publish-agent.ps1 was never run).
builder.Services.Configure<Foundry.Core.Services.Build.Cloud.ArtifactOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Build.Cloud.ArtifactOptions.SectionName));
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.IArtifactUrlSigner, Foundry.Core.Services.Build.Cloud.ArtifactUrlSigner>();
builder.Services.AddSingleton<Foundry.Core.Services.Build.Cloud.ArtifactEndpoint>();

// ---- Scheduled "continuous update" jobs (clockwork plan-cadence rebuilds, task #35) ----
// Each paid order on a maintenance plan (Monthly/Weekly/Daily) has its coin re-derived against newer
// upstream on its cadence, at the same time each period. DISABLED by default until Forge agents are
// wired; degrades gracefully (no-op) when off or when no agent is connected (Update dispatch returns
// Failed -> recorded + retried later). Mirrors the BuildWorker scoped-DbContext + idempotent-claim pattern.
builder.Services.Configure<Foundry.Core.Services.Update.CoinUpdateOptions>(
    builder.Configuration.GetSection(Foundry.Core.Services.Update.CoinUpdateOptions.SectionName));
builder.Services.AddHostedService<Foundry.Core.Services.Update.CoinUpdateScheduler>();

// ---- Live GBP/crypto rates (BTC + LTC) + dynamic per-product pricing ----
builder.Services.Configure<PricingOptions>(builder.Configuration.GetSection(PricingOptions.SectionName));
builder.Services.AddHttpClient(CryptoRateRefresher.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(8);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; rate-fetch)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<CryptoRateService>();
builder.Services.AddSingleton<ICryptoRateService>(sp => sp.GetRequiredService<CryptoRateService>());
builder.Services.AddSingleton<IBtcRateService>(sp => sp.GetRequiredService<CryptoRateService>());
builder.Services.AddHostedService<CryptoRateRefresher>();
builder.Services.AddSingleton<PricingService>();
builder.Services.AddScoped<OrderNumberService>();

// ---- Support tickets + refunds (customer + admin) ----
builder.Services.AddScoped<Foundry.Core.Services.Support.TicketService>();

// ---- Internal, receive-only multi-coin (BTC + LTC) payment pools ----
builder.Services.Configure<PaymentsOptions>(builder.Configuration.GetSection(PaymentsOptions.SectionName));
builder.Services.AddHttpClient<EsploraClient>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(15);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry)");
});
builder.Services.AddSingleton<PaymentPoolProvider>();
builder.Services.AddSingleton<IExplorerClientFactory, ExplorerClientFactory>();
builder.Services.AddScoped<PaymentService>();
// Single settlement path, shared by the on-chain PaymentMonitor and the admin "approve payment" action.
builder.Services.AddScoped<PaymentSettlementService>();
builder.Services.AddHostedService<PaymentMonitor>();

// ---- Health checks: liveness + DbContext probe, mapped at /health. ----
builder.Services.AddHealthChecks()
    .AddDbContextCheck<AppDbContext>("database");

// ---- First-party visitor/user analytics + session replay (ported from TSGBWebsite) ----
// Singleton service owns bounded DropOldest channels; the hosted writer drains+batches
// them to SQLite (with a short SQLITE_BUSY retry). Geo lookup is a cached singleton using
// a named HttpClient (same factory pattern as the rate service). IMemoryCache + the
// HttpContextAccessor are already registered above. The AnalyticsSignInManager is wired
// into the Identity builder chain so the scaffolded auth pages resolve the subclass.
builder.Services.AddHttpClient(Foundry.Core.Services.Analytics.IpApiGeoLookup.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(3);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("Foundry.Core/1.0 (+https://foundry; geo-lookup)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<Foundry.Core.Services.Analytics.IGeoLookup, Foundry.Core.Services.Analytics.IpApiGeoLookup>();
builder.Services.AddSingleton<Foundry.Core.Services.Analytics.AnalyticsService>();
builder.Services.AddSingleton<Foundry.Core.Services.Analytics.IAnalyticsService>(
    sp => sp.GetRequiredService<Foundry.Core.Services.Analytics.AnalyticsService>());
builder.Services.AddHostedService<Foundry.Core.Services.Analytics.AnalyticsWriter>();

// ---- Discord (user-facing per-coin channels) + Slack (ops/forge errors) notifications ----
// DISABLED by default: with Discord:Enabled / Slack:Enabled false the clients make no HTTP calls, the
// drain writer discards, and the Slack channel initializer is a no-op. Secrets (bot token, OAuth client
// secret, Slack token) are read from the environment at call time  -  only their env-var NAMES are configured.
Foundry.Core.Services.Notifications.NotificationsServiceCollectionExtensions
    .AddNotifications(builder.Services, builder.Configuration);

var app = builder.Build();

// ---- Apply migrations on startup so the SQLite file exists on first run.
//      Wrapped so a migration failure logs clearly instead of hard-crashing the host.
//      Also enable SQLite WAL for better read/write concurrency under the background workers. ----
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    try
    {
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Database.Migrate();

        // Enable Write-Ahead Logging so the web requests and the build/payment background
        // services can read while one writes. PRAGMA persists in the database file header.
        var conn = db.Database.GetDbConnection();
        if (conn is SqliteConnection)
        {
            if (conn.State != System.Data.ConnectionState.Open) conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL;";
            var mode = cmd.ExecuteScalar();
            logger.LogInformation("SQLite journal_mode set to {Mode}.", mode);
        }
    }
    catch (Exception ex)
    {
        logger.LogError(ex, "Database migration / WAL setup failed at startup; the app will continue starting. " +
                             "Functionality that needs the database may be degraded until this is resolved.");
        app.Services.GetRequiredService<Foundry.Core.Services.Notifications.NotificationDispatcher>()
            .OpsError(Foundry.Core.Services.Slack.SlackChannelKind.Stack, "database migration / WAL setup failed at startup", ex);
    }
}

// Seed the DB-backed settings from the committed seed-data files (absent-only), then reload the overlay.
// Runs in its OWN scope, DECOUPLED from the migration block above  -  a pending-migration warning must not
// skip the seed on an existing DB  -  but BEFORE the eager payment-pool resolve below and before any
// hosted/background consumer binds its options, so the seeded values are already visible.
using (var seedScope = app.Services.CreateScope())
{
    var seedLogger = seedScope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    var seedDb = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
    await Foundry.Core.Services.Settings.SettingsSeeder.ApplySeedAsync(
        seedDb, app.Environment, appSettingsConfigSource, seedLogger);
}

// Eagerly construct the payment pools + explorer factory at startup so the per-coin pool-load
// (200 BTC + 200 LTC) and validation are logged immediately, not lazily on first checkout.
_ = app.Services.GetRequiredService<PaymentPoolProvider>();
_ = app.Services.GetRequiredService<IExplorerClientFactory>();

// Configure the HTTP request pipeline.

// MUST be first: apply X-Forwarded-* (from trusted proxies only) so every downstream middleware sees
// the real client IP and scheme. Without this, HTTPS redirect/HSTS/Secure-cookies misfire behind the
// proxy and the rate limiter collapses every client into the proxy's single IP bucket.
app.UseForwardedHeaders();

if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    // HSTS max-age raised to 365 days for production (default is 30).
    app.UseHsts();
}

// Mirror unhandled request exceptions to #stack-errors (sanitized + trace id), then re-throw so the
// exception-page middleware above still renders the user response. Placed downstream of it so the
// re-thrown exception is caught as before; works in Development too (where the dev page would otherwise
// short-circuit an IExceptionHandler).
app.UseMiddleware<Foundry.Core.Services.Web.SlackExceptionMiddleware>();

app.UseHttpsRedirection();

// ---- Security headers (applied to every response). ----
// CSP is deliberately RELAXED (keeps 'unsafe-inline'/'unsafe-eval') because the CoinGen theme +
// the checkout/countdown/payment pages rely on inline <script>/<style> and inline event handlers;
// a strict script-src/style-src would break the site. See SecurityHeadersExtensions for the full
// rationale. The inline-policy-independent hardening (frame-ancestors 'self', object-src 'none',
// base-uri 'self') is applied there alongside the X-* / Referrer / Permissions / COOP headers.
// frame-ancestors/X-Frame-Options allow SAME-ORIGIN framing only, so the admin session-Replay
// player can embed its own recorded pages while cross-origin clickjacking stays blocked.
// TODO (post-RC hardening): tighten to a nonce/hash-based CSP once inline JS/CSS is externalised.
app.UseSecurityHeaders();

// Bundling/minification must run BEFORE static-file serving so it can intercept and serve the
// minified output at the original request path (minify-in-place). Configured to touch only the
// site's own non-prebuilt assets  -  see AddWebOptimizer above.
app.UseWebOptimizer();

// Cookie policy (Secure/HttpOnly/SameSite)  -  before routing/auth so it covers all cookies.
app.UseCookiePolicy();

// WebSockets (Forge command channel at /forge/agent). The handler itself refuses any non-HTTPS
// upgrade (WSS/TLS only) and rejects unauthenticated/unknown agents at the Hello frame.
app.UseWebSockets();

app.UseRouting();

// ---- First-run hard gate ----
// Immediately after routing and BEFORE authentication: until first-run setup is complete, every request that
// is not /setup, /health or a static asset is redirected (302) to the setup wizard. The wizard creates the
// first admin, so the gate must run before UseAuthentication (no identity exists yet). Once setup is sealed
// the middleware is a transparent cached-boolean pass-through.
app.UseFirstRunGate();

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

// ---- OpenAPI JSON (/docs/api/v1/swagger.json) + skinned Swagger UI (/docs/api) ----
// The interactive console lets a reader construct real signed calls against the /api/v1 surface.
app.UseCoinGeneratorsOpenApi();

// First-party analytics middleware. After UseRouting + UseAuthentication so the
// signed-in user and route values (area/controller/action) are populated; its
// skip-list excludes /api/analytics, the Forge agent WS path, /health and the
// framework + asset directories so it never records itself or static noise.
app.UseAnalytics();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

// Throttle the Identity auth endpoints (login/register/forgot) with the "auth" rate-limit policy.
app.MapRazorPages()
   .WithStaticAssets()
   .RequireRateLimiting("auth");

// Forge command channel: the remote build agent connects here over WSS. The handler enforces
// HTTPS-only, Hello-frame HMAC auth, and per-frame verify + replay-guard. Not browser-facing.
app.Map(Foundry.Core.Services.Forge.ForgeChannelEndpoint.Path, async context =>
{
    var endpoint = context.RequestServices.GetRequiredService<Foundry.Core.Services.Forge.ForgeChannelEndpoint>();
    await endpoint.HandleAsync(context);
});

// Build-farm artifact serving: a booting box fetches its self-contained forge-agent + base bundle here,
// gated by a short-lived HMAC-signed bearer token (NOT gated on Hyperstack:Enabled  -  a box boots regardless;
// useless without a valid token). 401 on a bad/expired/absent token; 404 when the artifact file is missing.
app.Map(Foundry.Core.Services.Build.Cloud.ArtifactEndpoint.Path, async (HttpContext context, string? name) =>
{
    var endpoint = context.RequestServices.GetRequiredService<Foundry.Core.Services.Build.Cloud.ArtifactEndpoint>();
    await endpoint.HandleAsync(context, name ?? string.Empty);
});

// Liveness + database health probe.
app.MapHealthChecks("/health");

app.Run();

static string ResolvePath(WebApplicationBuilder builder, string configured)
    => Path.IsPathRooted(configured)
        ? configured
        : Path.Combine(builder.Environment.ContentRootPath, configured);
