using System.Reflection;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication;
using Microsoft.OpenApi.Models;
using MetaXtract.Api.Configuration;
using MetaXtract.Api.Database;
using MetaXtract.Api.Documentation;
using MetaXtract.Api.Sanitization;
using MetaXtract.Api.Security;
using MetaXtract.Api.Storage;

var builder = WebApplication.CreateBuilder(args);

// ---- Configuration ----
builder.Services.AddOptions<DatabaseOptions>().BindConfiguration(DatabaseOptions.SectionName)
    .Validate(o => o.CommandTimeoutSeconds > 0, "Database:CommandTimeoutSeconds must be positive.")
    .ValidateOnStart();
builder.Services.AddOptions<DocumentationOptions>().BindConfiguration(DocumentationOptions.SectionName)
    .Validate(o => !string.IsNullOrWhiteSpace(o.OutputDirectory), "Documentation:OutputDirectory is required.")
    .ValidateOnStart();
builder.Services.AddOptions<SamplingOptions>().BindConfiguration(SamplingOptions.SectionName)
    .Validate(o => o.MaxRowsPerTable is >= 1 and <= 10_000, "Sampling:MaxRowsPerTable must be between 1 and 10000.")
    .Validate(o => o.MaxStringLength >= 16, "Sampling:MaxStringLength must be at least 16.")
    .ValidateOnStart();
builder.Services.AddOptions<SanitizationOptions>().BindConfiguration(SanitizationOptions.SectionName);
builder.Services.AddOptions<SecurityOptions>().BindConfiguration(SecurityOptions.SectionName);

// ---- Services ----
builder.Services.AddSingleton<IDatabaseProviderFactory, DatabaseProviderFactory>();
builder.Services.AddSingleton<SensitiveColumnClassifier>();
builder.Services.AddSingleton<ValueSanitizer>();
builder.Services.AddSingleton<DocumentStore>();
builder.Services.AddSingleton<DocumentationGenerator>();

// ---- Security ----
var security = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
builder.Services.AddAuthentication(AuthPolicies.Scheme)
    .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(AuthPolicies.Scheme, null);
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthPolicies.Generate, p => p.RequireAuthenticatedUser().RequireRole(AuthPolicies.GeneratorRole))
    .AddPolicy(AuthPolicies.ReadData, p => p.RequireAuthenticatedUser().RequireRole(AuthPolicies.DataReaderRole))
    .AddPolicy(AuthPolicies.ReadMetadata, p =>
    {
        if (security.RequireAuthForMetadata)
            p.RequireAuthenticatedUser();
        else
            p.RequireAssertion(_ => true);
    });

// ---- Web ----
builder.Services.AddControllers()
    .AddJsonOptions(o =>
    {
        o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter());
        o.JsonSerializerOptions.WriteIndented = true;
    });
builder.Services.AddProblemDetails();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "MetaXtract API",
        Version = "v1",
        Description = "MetaXtract – Database Metadata & Snapshot Generator. Extract. Understand. Document. Generates and serves AI-ready, sanitized JSON documentation of the configured database (read-only access).",
    });
    var xml = Path.Combine(AppContext.BaseDirectory, $"{Assembly.GetExecutingAssembly().GetName().Name}.xml");
    if (File.Exists(xml))
        c.IncludeXmlComments(xml);

    c.AddSecurityDefinition(AuthPolicies.Scheme, new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = AuthPolicies.HeaderName,
        Description = "API key configured in Security:ApiKeys (user-secrets / environment variables).",
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        [new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = AuthPolicies.Scheme } }] = []
    });
});

var app = builder.Build();

if (security.ApiKeys.Count == 0)
    app.Logger.LogWarning("No API keys configured (Security:ApiKeys); generation and sample-data endpoints will reject all requests");

app.UseExceptionHandler();
app.UseStatusCodePages();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}
else
{
    app.UseHsts();
}

app.UseHttpsRedirection();

// MetaXtract UI: the React build output (src/metaxtract-ui -> wwwroot) is served by this same process.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();

// Client-side routes fall back to index.html; unknown /api routes stay 404.
app.MapFallback(async context =>
{
    var index = app.Environment.WebRootFileProvider.GetFileInfo("index.html");
    if (context.Request.Path.StartsWithSegments("/api") || !index.Exists)
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.SendFileAsync(index);
});

app.Run();
