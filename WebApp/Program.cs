using Core;
using Core.Jobs;
using Core.Defense;
using Core.Defense.Lockout;
using Microsoft.Extensions.Options;
using Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using WebApp.Background;
using WebApp.Components;
using WebApp.Options;
using LockoutOptions = Core.Defense.Lockout.LockoutOptions;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContextFactory<AppDbContext>(options =>
    options.UseSqlite(builder.Configuration.GetConnectionString("Default")));

builder.Services.AddScoped(sp =>
    sp.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext());

builder.Services.AddIdentityCore<IdentityUser>(options =>
    {
        if (builder.Environment.IsDevelopment())
        {
            //demo-only
            options.Password.RequiredLength = 4;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequireUppercase = false;
        }
    }).AddEntityFrameworkStores<AppDbContext>()
    .AddSignInManager();

builder.Services.AddAuthentication();

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        //for enum -> string in JSON response
        options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    }); //must for /api/scan routes

builder.Services.AddSingleton<IScanJobStore, SqliteScanJobStore>();
//register waiting queue as Singleton ( so controller and worker share the same channel)
builder.Services.AddSingleton<IScanJobQueue, ChannelScanJobQueue>();

builder.Services.AddHostedService<DatabaseMigrationService>();
builder.Services.AddHostedService<ScanJobRecoveryService>(); //migration is first

if (builder.Environment.IsDevelopment())
{
    builder.Services.Configure<SeedOptions>(
        builder.Configuration.GetSection(SeedOptions.SectionName));
    builder.Services.AddHostedService<IdentitySeedService>();
}

builder.Services.AddHostedService<ScanBackgroundWorker>();

builder.Services.Configure<ScanApiOptions>(
    builder.Configuration.GetSection(ScanApiOptions.SectionName));

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

//register Scanner as Keyed Services using ScanType as base
builder.Services.AddKeyedSingleton<IPortScanner, TcpPortScanner>(ScanType.Tcp);
builder.Services.AddKeyedSingleton<IPortScanner, UdpPortScanner>(ScanType.Udp);

builder.Services.AddSingleton<IScannerFactory, ScannerFactory>();

// Lockout: options are validated at startup, so a bad config fails fast instead of at the first login.
builder.Services.AddOptions<LockoutOptions>()
    .Bind(builder.Configuration.GetSection(LockoutOptions.SectionName))
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddSingleton(sp => sp.GetRequiredService<IOptions<LockoutOptions>>().Value);

builder.Services.AddSingleton(TimeProvider.System);

// One singleton instance, visible under two types: the interface for the handler and sink,
// the concrete class for the sweeper (cleanup is an in-memory detail).
builder.Services.AddSingleton<InMemoryLockoutStore>();
builder.Services.AddSingleton<ILockoutStore>(sp => sp.GetRequiredService<InMemoryLockoutStore>());
builder.Services.AddHostedService<LockoutSweeper>();

builder.Services.AddSingleton<LockoutHandler>();
builder.Services.AddSingleton<IDefenseOutcomeSink, LockoutOutcomeSink>();

//Defense pipeline: handlers are added in execution order: .Add(lockout).Add(rateLimit).Add(captcha)
builder.Services.AddSingleton<IDefensePipeline>(sp => new DefensePipelineBuilder()
    .Add(sp.GetRequiredService<LockoutHandler>())
    .Build());

var app = builder.Build();

// Configure the HTTP request pipeline.
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseStaticFiles();
app.UseAntiforgery();

//app can find our ScanController and lay out its routes
app.MapControllers();

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

public partial class Program
{
}