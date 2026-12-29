using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using FleetManager.Services;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

// Configuración local NO versionada (cadena de conexión para desarrollo): appsettings.Local.json
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true).AddEnvironmentVariables();

// Railway asigna el puerto en la variable PORT
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.Services.AddControllersWithViews();
builder.Services.AddAntiforgery(o=>o.HeaderName="RequestVerificationToken");
builder.Services.AddRateLimiter(o=>{
    o.RejectionStatusCode=429;
    o.AddPolicy("driver-pairing",ctx=>RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString()??"anonymous",
        _=>new FixedWindowRateLimiterOptions{PermitLimit=12,Window=TimeSpan.FromMinutes(1),QueueLimit=0}));
    o.AddPolicy("password-change",ctx=>RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value??ctx.Connection.RemoteIpAddress?.ToString()??"anonymous",
        _=>new FixedWindowRateLimiterOptions{PermitLimit=5,Window=TimeSpan.FromMinutes(1),QueueLimit=0}));
});

// --- Seguridad: login por cookie + mantenedor de usuarios (esquema "seguridad") ---
builder.Services.AddSingleton<ISeguridadRepositorio, SeguridadRepositorioPostgres>();
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/login";
        o.AccessDeniedPath = "/login";
        o.ExpireTimeSpan = TimeSpan.FromDays(7);
        o.SlidingExpiration = true;
        o.Cookie.Name = "FleetAuth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        // Las llamadas a /api deben recibir 401/403 (JSON), no una redirección al HTML de login.
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) { ctx.Response.StatusCode = 401; return Task.CompletedTask; }
            ctx.Response.Redirect(ctx.RedirectUri); return Task.CompletedTask;
        };
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) { ctx.Response.StatusCode = 403; return Task.CompletedTask; }
            ctx.Response.Redirect(ctx.RedirectUri); return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(o =>
{
    // Quotes module: admins, or non-admins granted the per-module "quotes" permission.
    o.AddPolicy("Quotes", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole(IdentidadApp.RolAdmin) || ctx.User.HasClaim("perm", "quotes")));
    // MaterialIQ module: admins, or non-admins granted the per-module "materialiq" permission.
    o.AddPolicy("MaterialIQ", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole(IdentidadApp.RolAdmin) || ctx.User.HasClaim("perm", "materialiq")));
    // Dispatch module: admins, or non-admins granted the per-module "dispatch" permission.
    o.AddPolicy("Dispatch", p => p.RequireAssertion(ctx =>
        ctx.User.IsInRole(IdentidadApp.RolAdmin) || ctx.User.HasClaim("perm", "dispatch")));
});

// Acceso a datos: siempre PostgreSQL (cadena en appsettings.json o variable DATABASE_URL)
builder.Services.AddSingleton<IFlotaRepositorio, FlotaRepositorioPostgres>();

// MaterialIQ (esquema "materialiq", nuevo): solo lectura en esta versión
builder.Services.AddSingleton<IMaterialIqRepositorio, MaterialIqRepositorioPostgres>();

// Dispatch & Ticket Management (esquema "dispatch", nuevo): órdenes de despacho + SMS (Twilio) + tickets
builder.Services.AddSingleton<IDispatchRepositorio, DispatchRepositorioPostgres>();
builder.Services.AddHttpContextAccessor();
builder.Services.AddSingleton<DispatchTenantScope>();
builder.Services.AddSingleton<DispatchWorkspaceRepository>();
builder.Services.AddSingleton<StripeBillingService>();
builder.Services.AddHttpClient("StripeBilling").ConfigurePrimaryHttpMessageHandler(()=>new HttpClientHandler{AllowAutoRedirect=false});
builder.Services.AddHostedService<DispatchPushWorker>();
builder.Services.AddSingleton<IServicioSms, ServicioSms>();

// --- NBR Ready Mix: control diario de mezcladoras (esquema "mezcladoras") ---
builder.Services.AddSingleton<IMezcladorasRepositorio, MezcladorasRepositorioPostgres>();
builder.Services.AddHttpClient();                                   // para la API de correo (Resend)
builder.Services.AddSingleton<IServicioCorreo, ServicioCorreo>();
builder.Services.AddSingleton<IServicioReporteMezcladoras, ServicioReporteMezcladoras>();
builder.Services.AddHostedService<TareaReporteProgramado>();        // envío programado del informe

// IP real del cliente detrás del proxy de Railway (X-Forwarded-For)
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/error");
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
app.UseRateLimiter();
app.UseMiddleware<DispatchDirectorySecurity>();
app.UseAuthorization();
app.MapControllers();
app.MapGet("/error", () => Results.Problem("Unexpected error"));
app.MapGet("/health", () => Results.Ok(new { status = "ok", time = DateTime.UtcNow }));

// Tablero de flota (esquema "fleet"): si aún no existe, la app arranca igual
try { await app.Services.GetRequiredService<IFlotaRepositorio>().VerificarConexionAsync(); }
catch (Exception ex)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Fleet")
       .LogWarning("Tablero de flota no disponible ({msg}). Ejecute db/fleet_v15_esquema.sql en la base.", ex.Message);
}

// El módulo de mezcladoras es opcional: si su esquema aún no existe, la app igual arranca
try { await app.Services.GetRequiredService<IMezcladorasRepositorio>().VerificarConexionAsync(); }
catch (Exception ex)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Mezcladoras")
       .LogWarning("Módulo de mezcladoras no disponible ({msg}). Ejecute db/mezcladoras_esquema.sql en la base.", ex.Message);
}

// Seguridad: el esquema debe existir para poder iniciar sesión. Si no está, la app arranca
// igual (solo registra la advertencia) para poder ejecutar db/seguridad_esquema.sql.
try { await app.Services.GetRequiredService<ISeguridadRepositorio>().VerificarConexionAsync(); }
catch (Exception ex)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Seguridad")
       .LogWarning("Módulo de seguridad no disponible ({msg}). Ejecute db/seguridad_esquema.sql en la base.", ex.Message);
}

// MaterialIQ (esquema "materialiq"): opcional; si no existe, la app igual arranca
try { await app.Services.GetRequiredService<IMaterialIqRepositorio>().VerificarConexionAsync(); }
catch (Exception ex)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("MaterialIQ")
       .LogWarning("Módulo MaterialIQ no disponible ({msg}). Ejecute db/materialiq_esquema.sql en la base.", ex.Message);
}

// Dispatch (esquema "dispatch"): opcional; si no existe, la app igual arranca
try { await app.Services.GetRequiredService<IDispatchRepositorio>().VerificarConexionAsync(); }
catch (Exception ex)
{
    app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Dispatch")
       .LogWarning("Módulo Dispatch no disponible ({msg}). Ejecute db/dispatch_esquema.sql en la base.", ex.Message);
}

app.Run();
