using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using OpenAI;
using SentenceStudio;
using SentenceStudio.Abstractions;
using SentenceStudio.Data;
using SentenceStudio.Infrastructure;
using SentenceStudio.Services;
using SentenceStudio.Shared.Models;
using SentenceStudio.WebApp.Auth;
using SentenceStudio.WebApp.Components;
using SentenceStudio.WebApp.Platform;
using SentenceStudio.WebApp.Services;
using SentenceStudio.WebUI.Services;

var builder = WebApplication.CreateBuilder(args);
builder.AddServiceDefaults();

// PostgreSQL requires UTC DateTimes — enable legacy mode for SQLite-era DateTime.Now values
AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);

// WebApp uses Aspire-managed PostgreSQL directly (no local sync needed)
builder.AddNpgsqlDbContext<ApplicationDbContext>("sentencestudio", configureDbContextOptions: options =>
{
    options.ConfigureWarnings(w =>
        w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.PendingModelChangesWarning));
});

// Preferences stay local to the webapp
var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
if (string.IsNullOrEmpty(localAppData))
{
    localAppData = Path.GetTempPath();
}

var appDataRoot = Path.Combine(localAppData, "sentencestudio", "webapp");
Directory.CreateDirectory(appDataRoot);
var preferencesPath = Path.Combine(appDataRoot, "preferences.json");

var rawAssetCandidates = new[]
{
    Path.Combine(AppContext.BaseDirectory, "Resources", "Raw"),
    Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "SentenceStudio.AppLib", "Resources", "Raw")),
    Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, "..", "SentenceStudio.AppLib", "Resources", "Raw")),
    Path.Combine(builder.Environment.ContentRootPath, "Resources", "Raw")
};

var appLibRawAssets = rawAssetCandidates.FirstOrDefault(Directory.Exists)
    ?? rawAssetCandidates[1];

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddHttpContextAccessor();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor |
        ForwardedHeaders.XForwardedProto |
        ForwardedHeaders.XForwardedHost;

    // Nginx proxies to Kestrel from localhost on this server.
    options.KnownProxies.Add(IPAddress.Loopback);
    options.KnownProxies.Add(IPAddress.IPv6Loopback);
});

// Identity cookie auth — ApplicationDbContext is registered below via AddDataServices.
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequiredLength = 8;
    options.Password.RequireUppercase = true;
    options.Password.RequireDigit = true;
    options.Password.RequireNonAlphanumeric = false;
    options.SignIn.RequireConfirmedEmail = false;
    options.User.RequireUniqueEmail = true;
})
.AddEntityFrameworkStores<ApplicationDbContext>()
.AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/Account/Login";
    options.LogoutPath = "/Account/Logout";
    options.AccessDeniedPath = "/Account/AccessDenied";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromDays(14);
    options.SlidingExpiration = true;
});

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// Email sender — ConsoleEmailSender logs to Aspire structured logs in development;
// swap for SmtpEmailSender in production.
builder.Services.AddSingleton<IAppEmailSender, ConsoleEmailSender>();

builder.Services.AddSingleton<IPreferencesService>(_ => new WebPreferencesService(preferencesPath));
builder.Services.AddSingleton<ISecureStorageService, WebSecureStorageService>();
builder.Services.AddSingleton<IConnectivityService, WebConnectivityService>();
builder.Services.AddSingleton<IFilePickerService, WebFilePickerService>();
builder.Services.AddSingleton<IAudioPlaybackService, WebAudioPlaybackService>();
builder.Services.AddSingleton<IFileSystemService>(_ => new WebFileSystemService(appDataRoot, appLibRawAssets));
builder.Services.AddSingleton(WebAudioManagerProxy.Create());
// No-op sync service — server doesn't sync to itself, but Blazor [Inject] requires registration
builder.Services.AddSingleton<SentenceStudio.Services.ISyncService>(
    new SentenceStudio.Services.NoOpSyncService());

var apiBaseUrl = builder.Configuration.GetValue<string>("ApiBaseUrl") ?? "https+http://api";
// Server-side IAuthService using Identity directly (UserManager + SignInManager)
builder.Services.AddScoped<IAuthService, ServerAuthService>();
builder.Services.AddTransient<AuthenticatedHttpMessageHandler>();
builder.Services.AddApiClients(new Uri(apiBaseUrl));
builder.Services.AddSingleton<IReadingAudioWarmupService, ReadingAudioWarmupService>();
builder.Services.AddSingleton<IConversationWarmupService, ConversationWarmupService>();
builder.Services.AddConversationAgentServices();
builder.Services.AddHttpClient<ConversationTranscriptionService>(client =>
{
    client.BaseAddress = new Uri("https://api.elevenlabs.io/");
    client.Timeout = TimeSpan.FromSeconds(90);
});

// OpenAI key — needed by ConversationAgentService which uses IChatClient directly for
// multi-turn conversation with ConversationMemory middleware. Removing this requires
// refactoring ConversationAgentService to use the gateway client instead.
var activeAiProvider = AiProviderConfiguration.ResolveActive(builder.Configuration, allowPlaceholder: true)!;
builder.Configuration["Settings:OpenAIKey"] = activeAiProvider.ApiKey;
builder.Services
    .AddChatClient(activeAiProvider.CreateChatClient())
    .UseLogging();

RegisterSentenceStudioServices(builder.Services);

builder.Services.AddHsts(options =>
{
    options.MaxAge = TimeSpan.FromDays(365);
    options.IncludeSubDomains = true;
    options.Preload = true;
});

var app = builder.Build();

// Apply EF Core migrations at startup (once, not per-request)
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

// Respect scheme/host from Nginx so redirects and auth flows stay on HTTPS.
app.UseForwardedHeaders();

// Skip HTTPS redirect in development — Aspire may terminate TLS at the proxy.
if (!app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

app.UseSecurityHeaders();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets().AllowAnonymous();

app.MapAccountEndpoints();
app.MapPost(
        "/api/ui/conversation/transcribe",
        async (
            HttpRequest request,
            ConversationTranscriptionService transcriptionService,
            CancellationToken cancellationToken) =>
        {
            if (!transcriptionService.IsConfigured)
            {
                return Results.Problem(
                    detail: "Speech transcription is not configured on the server.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (!request.HasFormContentType)
            {
                return Results.BadRequest(new { error = "Expected multipart form data." });
            }

            var form = await request.ReadFormAsync(cancellationToken);
            var file = form.Files.GetFile("audio");
            if (file is null || file.Length == 0)
            {
                return Results.BadRequest(new { error = "Audio upload is missing." });
            }

            if (file.Length > 10 * 1024 * 1024)
            {
                return Results.BadRequest(new { error = "Audio upload is too large." });
            }

            await using var audioStream = file.OpenReadStream();
            var language = form["language"].ToString();

            try
            {
                var result = await transcriptionService.TranscribeAsync(
                    audioStream,
                    file.FileName,
                    file.ContentType,
                    language,
                    cancellationToken);

                return Results.Ok(result);
            }
            catch (Exception ex)
            {
                return Results.Problem(
                    detail: ex.Message,
                    statusCode: StatusCodes.Status502BadGateway);
            }
        })
    .RequireAuthorization()
    .DisableAntiforgery();

app.MapRazorComponents<App>()
    .AddAdditionalAssemblies(typeof(SentenceStudio.WebUI.Routes).Assembly)
    .AddInteractiveServerRenderMode();

app.Run();

static void RegisterSentenceStudioServices(IServiceCollection services)
{
    services.AddSentenceStudioCoreServices();
    services.AddBlazorUIServices();

    // Release notes service (reads from embedded resources)
    services.AddSingleton<ReleaseNotesService>();
}
