using CoinCreatorsWebsite.Data;
using CoinCreatorsWebsite.Areas.Admin.Services;
using CoinCreatorsWebsite.Services;
using CoinCreatorsWebsite.Services.Build;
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

// ---- Live BTC/GBP rate + dynamic per-product pricing ----
builder.Services.Configure<PricingOptions>(builder.Configuration.GetSection(PricingOptions.SectionName));
builder.Services.AddHttpClient(BtcRateRefresher.HttpClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(8);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CoinCreatorsWebsite/1.0 (+https://coincreators; rate-fetch)");
    http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
});
builder.Services.AddSingleton<BtcRateService>();
builder.Services.AddSingleton<IBtcRateService>(sp => sp.GetRequiredService<BtcRateService>());
builder.Services.AddHostedService<BtcRateRefresher>();
builder.Services.AddSingleton<PricingService>();
builder.Services.AddScoped<OrderNumberService>();

// ---- Internal, receive-only Bitcoin payment pool ----
builder.Services.Configure<PaymentsOptions>(builder.Configuration.GetSection(PaymentsOptions.SectionName));
builder.Services.AddHttpClient<EsploraClient>(http =>
{
    http.Timeout = TimeSpan.FromSeconds(15);
    http.DefaultRequestHeaders.UserAgent.ParseAdd("CoinCreatorsWebsite/1.0 (+https://coincreators)");
});
builder.Services.AddSingleton<IBlockExplorerClient, RotatingExplorerClient>();
builder.Services.AddScoped<PaymentService>();
builder.Services.AddHostedService<PaymentMonitor>();

var app = builder.Build();

// ---- Apply migrations on startup so the SQLite file exists on first run ----
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    db.Database.Migrate();
}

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
