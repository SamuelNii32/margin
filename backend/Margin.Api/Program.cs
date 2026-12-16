using Margin.Api.Ai;
using Margin.Api.Books;
using Margin.Api.ChapterReviews;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Margin.Api.Identity;
using Margin.Api.Pdf;
using Margin.Api.Serialization;
using Margin.Api.Storage;
using Margin.Api.Vocabulary;
using Margin.Api.VocabularyPractice;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// The explicitly enabled local Testing host may reuse the developer's PostgreSQL
// connection without putting it on a command line or in a committed file.
if (builder.Environment.IsEnvironment("Testing") && builder.Configuration.GetValue<bool>("Testing:Enabled"))
{
    builder.Configuration.AddUserSecrets<Program>(optional: true);
    builder.Logging.ClearProviders();
    builder.Logging.AddConsole();
}

var authOptions = builder.Configuration.GetSection(SupabaseAuthOptions.Section).Get<SupabaseAuthOptions>() ?? new SupabaseAuthOptions();
var storageOptions = builder.Configuration.GetSection(DocumentStorageOptions.Section).Get<DocumentStorageOptions>() ?? new DocumentStorageOptions();
var supabaseStorageOptions = builder.Configuration.GetSection(SupabaseStorageOptions.Section).Get<SupabaseStorageOptions>() ?? new SupabaseStorageOptions();
var corsOrigins = CorsConfiguration.GetAllowedOrigins(builder.Configuration);
if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    if (!authOptions.HasAllowedUsers || string.IsNullOrWhiteSpace(authOptions.Issuer) || (string.IsNullOrWhiteSpace(authOptions.JwtSecret) && string.IsNullOrWhiteSpace(authOptions.OpenIdConfigurationUrl)))
        throw new InvalidOperationException("Production requires SupabaseAuth:Issuer, at least one SupabaseAuth allowed user ID, and either SupabaseAuth:JwtSecret or SupabaseAuth:OpenIdConfigurationUrl.");
    if (!string.Equals(storageOptions.Provider, "Supabase", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Production requires DocumentStorage:Provider=Supabase.");
    if (!Uri.TryCreate(supabaseStorageOptions.Url, UriKind.Absolute, out _)
        || string.IsNullOrWhiteSpace(supabaseStorageOptions.Bucket)
        || string.IsNullOrWhiteSpace(supabaseStorageOptions.ServiceRoleKey))
        throw new InvalidOperationException("Production Supabase storage requires SupabaseStorage:Url, SupabaseStorage:Bucket, and SupabaseStorage:ServiceRoleKey.");
    if (corsOrigins.Length == 0)
        throw new InvalidOperationException("Production requires at least one exact Cors:Origins entry.");
}

if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString("Margin")) && !builder.Environment.IsEnvironment("Testing"))
    throw new InvalidOperationException("Set the local PostgreSQL connection string with .NET user-secrets before starting Margin.");

builder.Services.Configure<DocumentStorageOptions>(builder.Configuration.GetSection(DocumentStorageOptions.Section));
builder.Services.Configure<SupabaseAuthOptions>(builder.Configuration.GetSection(SupabaseAuthOptions.Section));
builder.Services.Configure<SupabaseStorageOptions>(builder.Configuration.GetSection(SupabaseStorageOptions.Section));
builder.Services.Configure<PdfProcessingOptions>(builder.Configuration.GetSection(PdfProcessingOptions.Section));
builder.Services.Configure<DevelopmentIdentityOptions>(builder.Configuration.GetSection(DevelopmentIdentityOptions.Section));
builder.Services.Configure<AiOptions>(builder.Configuration.GetSection(AiOptions.Section));
builder.Services.Configure<TestingOptions>(builder.Configuration.GetSection(TestingOptions.Section));
builder.Services.AddDbContext<MarginDbContext>(options => options.UseNpgsql(builder.Configuration.GetConnectionString("Margin")));
if (string.Equals(storageOptions.Provider, "Supabase", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddHttpClient<SupabaseDocumentStorage>();
    builder.Services.AddScoped<IDocumentStorage>(services => services.GetRequiredService<SupabaseDocumentStorage>());
}
else builder.Services.AddScoped<IDocumentStorage, LocalDocumentStorage>();
builder.Services.AddScoped<IPdfTextExtractor, PdfPigTextExtractor>();
builder.Services.AddScoped<BookProcessingService>();
builder.Services.AddScoped<ChapterCandidateDetector>();
builder.Services.AddScoped<ChapterContentsService>();
builder.Services.AddScoped<ChapterReviewService>();
builder.Services.AddHttpContextAccessor();
if (builder.Environment.IsEnvironment("Testing")) builder.Services.AddScoped<ICurrentUser, TestingCurrentUser>();
else if (builder.Environment.IsDevelopment()) builder.Services.AddScoped<ICurrentUser, DevelopmentCurrentUser>();
else builder.Services.AddScoped<ICurrentUser, AuthenticatedCurrentUser>();

if (!builder.Environment.IsDevelopment() && !builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options => SupabaseJwtConfiguration.Configure(options, authOptions));
    builder.Services.AddAuthorization();
}

var aiOptions = builder.Configuration.GetSection(AiOptions.Section).Get<AiOptions>() ?? new AiOptions();
var testingOptions = builder.Configuration.GetSection(TestingOptions.Section).Get<TestingOptions>() ?? new TestingOptions();
if (builder.Environment.IsEnvironment("Testing") && testingOptions.Enabled && testingOptions.UseDeterministicAi)
    builder.Services.AddSingleton<DeterministicTestAiClient>();
else if (Uri.TryCreate(aiOptions.ChatCompletionsEndpoint, UriKind.Absolute, out _)
    && !string.IsNullOrWhiteSpace(aiOptions.ApiKey) && !string.IsNullOrWhiteSpace(aiOptions.Model))
{
    builder.Services.AddHttpClient<OpenAiCompatibleAiClient>(client => client.Timeout = Timeout.InfiniteTimeSpan);
}
else builder.Services.AddSingleton<UnconfiguredAiClient>();
builder.Services.AddSingleton<AiCallCounter>();
builder.Services.AddSingleton<IAiCallBudget, DatabaseAiCallBudget>();
builder.Services.AddScoped<IAiClient>(services =>
{
    IAiClient provider = builder.Environment.IsEnvironment("Testing") && testingOptions.Enabled && testingOptions.UseDeterministicAi
        ? services.GetRequiredService<DeterministicTestAiClient>()
        : Uri.TryCreate(aiOptions.ChatCompletionsEndpoint, UriKind.Absolute, out _)
            && !string.IsNullOrWhiteSpace(aiOptions.ApiKey) && !string.IsNullOrWhiteSpace(aiOptions.Model)
            ? services.GetRequiredService<OpenAiCompatibleAiClient>()
            : services.GetRequiredService<UnconfiguredAiClient>();
    return new GuardedAiClient(provider, services.GetRequiredService<IAiCallBudget>(), services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AiOptions>>());
});
if (builder.Environment.IsEnvironment("Testing")) builder.Services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
else DataProtectionConfiguration.AddMarginDataProtection(builder.Services, builder.Configuration, requirePersistentPath: !builder.Environment.IsDevelopment());
builder.Services.AddScoped<VocabularyService>();
builder.Services.AddScoped<VocabularyPracticeService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(options => ApiJson.Configure(options.SerializerOptions));
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(corsOrigins).AllowAnyHeader().AllowAnyMethod()));

var app = builder.Build();
app.UseExceptionHandler();
app.UseCors();
if (!app.Environment.IsDevelopment() && !app.Environment.IsEnvironment("Testing"))
{
    app.UseAuthentication();
    app.UseAuthorization();
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/api") && !context.Request.Path.Equals("/api/health") && context.User.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (context.Request.Path.StartsWithSegments("/api") && context.User.Identity?.IsAuthenticated == true
            && (!Guid.TryParse(context.User.FindFirst("sub")?.Value, out var subject) || !authOptions.IsAllowedUser(subject)))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }
        await next();
    });
}
app.MapGet("/api/health", (IAiClient ai) => Results.Ok(new { status = "ok", aiConfigured = ai.IsConfigured }));
app.MapBookEndpoints();
app.MapChapterReviewEndpoints();
app.MapVocabularyEndpoints();
app.MapVocabularyPracticeEndpoints();

if (app.Environment.IsEnvironment("Testing") && testingOptions.Enabled)
{
    app.MapGet("/api/testing/ai-calls", (DeterministicTestAiClient ai) => Results.Ok(new
    {
        calls = ai.Calls
    }));
    app.MapDelete("/api/testing/fixtures", async (MarginDbContext db, ICurrentUser user, CancellationToken cancellationToken) =>
    {
        var removed = await db.Books.Where(x => x.OwnerId == user.UserId).ExecuteDeleteAsync(cancellationToken);
        return Results.Ok(new { removed });
    });
}

var applyMigrationsOnStartup = builder.Configuration.GetValue<bool?>("Database:ApplyMigrationsOnStartup")
    ?? app.Environment.IsDevelopment();
if (!app.Environment.IsEnvironment("Testing") && applyMigrationsOnStartup)
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<MarginDbContext>().Database.MigrateAsync();
}

app.Run();

public partial class Program;
