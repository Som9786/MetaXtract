using System.Reflection;
using System.Text.Json.Serialization;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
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
builder.Services.AddSingleton<UserStore>();

// ---- Security: sign-in page with a cookie session ----
var security = builder.Configuration.GetSection(SecurityOptions.SectionName).Get<SecurityOptions>() ?? new SecurityOptions();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "MetaXtract.Session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(Math.Max(1, security.SessionHours));
        o.SlidingExpiration = true;
        // An API: answer 401/403 instead of redirecting to a login URL.
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        // Sessions end when the account is removed or its password changes; permissions follow the users file.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var user = ctx.HttpContext.RequestServices.GetRequiredService<UserStore>().Find(ctx.Principal?.Identity?.Name ?? "");
            if (user is null || user.SecurityStamp != ctx.Principal!.FindFirst(AuthPolicies.SecurityStampClaim)?.Value)
            {
                ctx.RejectPrincipal();
                await ctx.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
                return;
            }
            var current = ctx.Principal.FindAll(ClaimTypes.Role).Select(c => c.Value).Order().ToList();
            if (!current.SequenceEqual(user.Roles.Order()))
            {
                var identity = new ClaimsIdentity(ctx.Principal.Claims.Where(c => c.Type != ClaimTypes.Role), ctx.Principal.Identity!.AuthenticationType);
                identity.AddClaims(user.Roles.Select(r => new Claim(ClaimTypes.Role, r)));
                ctx.ReplacePrincipal(new ClaimsPrincipal(identity));
                ctx.ShouldRenew = true;
            }
        };
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthPolicies.Generate, p => p.RequireAuthenticatedUser().RequireRole(AuthPolicies.GeneratorRole))
    .AddPolicy(AuthPolicies.ReadData, p => p.RequireAuthenticatedUser().RequireRole(AuthPolicies.DataReaderRole))
    .AddPolicy(AuthPolicies.ReadMetadata, p => p.RequireAuthenticatedUser())
    .AddPolicy(AuthPolicies.ManageUsers, p => p.RequireAuthenticatedUser().RequireRole(AuthPolicies.AdminRole));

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
});

var app = builder.Build();

if (!app.Services.GetRequiredService<UserStore>().HasUsers)
    app.Logger.LogWarning("No accounts yet: open MetaXtract in the browser to create the first one");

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

// Cross-site request protection on top of the SameSite=Strict cookie: browsers always send Origin on
// POST/PUT/DELETE, so a state-changing request from another site is refused.
app.Use(async (context, next) =>
{
    var method = context.Request.Method;
    if (!HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !HttpMethods.IsOptions(method)
        && context.Request.Headers.Origin is { Count: > 0 } origin
        && !string.Equals(origin.ToString(), $"{context.Request.Scheme}://{context.Request.Host}", StringComparison.OrdinalIgnoreCase))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});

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
