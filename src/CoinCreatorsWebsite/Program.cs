using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Areas.Admin.Services;
using CoinCreatorsWebsite.Services;
using CoinCreatorsWebsite.Services.Build;
using CoinCreatorsWebsite.Services.Catalog;
using CoinCreatorsWebsite.Services.Payments;
using CoinCreatorsWebsite.Services.Pricing;
using CoinCreatorsWebsite.Services.Recipe;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// ---- Database (EF Core + SQLite, self-contained file DB) ----
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlite(connectionString));
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

// ---- Identity (individual user accounts) + roles for the Admin area ----
builder.Services.AddDefaultIdentity<IdentityUser>(options => options.SignIn.RequireConfirmedAccount = true)
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<AppDbContext>();
builder.Services.AddControllersWithViews();

// ---- Admin allowlist + role seeder (config-seeded, idempotent) ----
builder.Services.Configure<AdminOptions>(builder.Configuration.GetSection(AdminOptions.SectionName));
builder.Services.AddHostedService<AdminSeeder>();

// ---- Product-catalogue seeder: publish Pricing.cs products + the 62 coin variants to the DB ----
// Idempotent; runs at boot after db.Database.Migrate() has applied the AddProductCatalog tables.
builder.Services.AddHostedService<CatalogSeeder>();

// ---- Build-handoff folders (resolved against the content root so they live under the app) ----
builder.Services.Configure<BuildFolderOptions>("BuildIntake", o =>
    o.Path = ResolvePath(builder, builder.Configuration["BuildIntake:Path"] ?? "App_Data/intake"));
builder.Services.Configure<BuildFolderOptions>("BuildOutput", o =>
    o.Path = ResolvePath(builder, builder.Configuration["BuildOutput:Path"] ?? "App_Data/output"));

// ---- Service seams (default implementations; swap via DI when real providers land) ----
builder.Services.AddScoped<IPaymentProvider, FreeDemoPaymentProvider>();
builder.Services.AddSingleton<RecipeAssembler>();
builder.Services.AddSingleton<IRecipeValidationService, RecipeValidationService>();
// FolderBuildHandoff still writes the recipe into the intake folder as an audit artifact and
// resolves output paths for downloads; the in-app BuildWorker is now the source of truth.
builder.Services.AddSingleton<IBuildHandoff, FolderBuildHandoff>();

// ---- In-app coin-generation engine (supersedes the folder-watching BuildStatusPoller) ----
builder.Services.Configure<BuildEngineOptions>(builder.Configuration.GetSection(BuildEngineOptions.SectionName));
builder.Services.AddSingleton<BaseTreeProvider>();
builder.Services.AddSingleton<IGenerationRunner, LibraryGenerationRunner>();
builder.Services.AddHostedService<BuildWorker>();

// ---- Live GBP/crypto rates (BTC + LTC) + dynamic per-product pricing ----
builder.Services.Configure<PricingOptions>(builder.Configuration.GetSection(PricingOptions.SectionName));
builder.Services.AddHttpClient(CryptoRateRefresher.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(8);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CoinCreatorsWebsite/1.0 (+https://coincreators; rate-fetch)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<CryptoRateService>();
builder.Services.AddSingleton<ICryptoRateService>(sp => sp.GetRequiredService<CryptoRateService>());
builder.Services.AddSingleton<IBtcRateService>(sp => sp.GetRequiredService<CryptoRateService>());
builder.Services.AddHostedService<CryptoRateRefresher>();
builder.Services.AddSingleton<PricingService>();
builder.Services.AddScoped<OrderNumberService>();

// ---- Internal, receive-only multi-coin (BTC + LTC) payment pools ----
builder.Services.Configure<PaymentsOptions>(builder.Configuration.GetSection(PaymentsOptions.SectionName));
builder.Services.AddHttpClient<EsploraClient>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(15);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CoinCreatorsWebsite/1.0 (+https://coincreators)");
});
builder.Services.AddSingleton<PaymentPoolProvider>();
builder.Services.AddSingleton<IExplorerClientFactory, ExplorerClientFactory>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddHostedService<PaymentMonitor>();

var app = builder.Build();

// ---- Apply migrations on startup so the SQLite file exists on first run ----
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

// Eagerly construct the payment pools + explorer factory at startup so the per-coin pool-load
// (200 BTC + 200 LTC) and validation are logged immediately, not lazily on first checkout.
_ = app.Services.GetRequiredService<PaymentPoolProvider>();
_ = app.Services.GetRequiredService<IExplorerClientFactory>();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Home/Error");
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "areas",
    pattern: "{area:exists}/{controller=Dashboard}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.MapRazorPages()
   .WithStaticAssets();

app.Run();

static string ResolvePath(WebApplicationBuilder builder, string configured)
    => Path.IsPathRooted(configured)
        ? configured
        : Path.Combine(builder.Environment.ContentRootPath, configured);
