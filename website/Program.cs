using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Tervox.Website;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true)
    .AddEnvironmentVariables();
if (int.TryParse(Environment.GetEnvironmentVariable("PORT"), out var port) && port is > 0 and < 65536)
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 32 * 1024);
builder.Services.Configure<FormOptions>(options => {
    options.ValueCountLimit = 16;
    options.ValueLengthLimit = 4000;
    options.MultipartBodyLengthLimit = 32 * 1024;
});
builder.Services.Configure<ForwardedHeadersOptions>(options => {
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    // Only explicitly configured proxy addresses can supply forwarded client information.
    foreach (var value in (builder.Configuration["TRUSTED_PROXY_IPS"] ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        if (IPAddress.TryParse(value.Trim(), out var address)) options.KnownProxies.Add(address);
});
builder.Services.AddAntiforgery(options => {
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.Name = ".Tervox.Website.Antiforgery";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
        ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});
var protection = builder.Services.AddDataProtection().SetApplicationName("Tervox.Website");
if (builder.Configuration["DATA_PROTECTION_KEYS_PATH"] is { Length: > 0 } keyPath)
    protection.PersistKeysToFileSystem(new DirectoryInfo(keyPath));
builder.Services.AddResponseCompression(options => options.EnableForHttps = true);
builder.Services.AddHttpClient("Resend", client => {
    client.BaseAddress = new Uri("https://api.resend.com/");
    client.Timeout = TimeSpan.FromSeconds(20);
});
builder.Services.AddSingleton<IWebsiteEmailTransport, WebsiteEmailTransport>();
builder.Services.AddSingleton<ContactEmailSender>();
builder.Services.AddHttpClient("OpenAI", client => {
    client.BaseAddress = new Uri("https://api.openai.com/v1/");
    client.Timeout = TimeSpan.FromSeconds(35);
});
builder.Services.AddSingleton<AiChatService>();
builder.Services.AddRateLimiter(options => {
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("chat", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions {
            PermitLimit = Math.Clamp(builder.Configuration.GetValue("AI_REQUESTS_PER_MINUTE", 8), 1, 100),
            Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        }));
    options.AddPolicy("contact", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions {
            PermitLimit = Math.Clamp(builder.Configuration.GetValue("CONTACT_REQUESTS_PER_MINUTE", 5), 1, 100),
            Window = TimeSpan.FromMinutes(1), QueueLimit = 0, AutoReplenishment = true
        }));
    options.OnRejected = async (context, ct) => {
        context.HttpContext.Response.Headers.RetryAfter = "60";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new ContactResponse(false, "Too many requests. Please wait a minute before trying again."), ct);
    };
});

var app = builder.Build();
app.UseForwardedHeaders();
app.Use(async (context, next) => {
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    if (context.Request.Path.StartsWithSegments("/api") || context.Request.Path == "/contact.php")
        context.Response.Headers.CacheControl = "no-store";
    try { await next(context); }
    catch (BadHttpRequestException exception) {
        if (!context.Response.HasStarted) {
            context.Response.StatusCode = exception.StatusCode;
            await context.Response.WriteAsJsonAsync(new ContactResponse(false, "Invalid or oversized request."));
        }
    }
});
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();

app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "tervox-website" }));
app.MapGet("/pricing", () => Results.Redirect("/#pricing"));
app.MapGet("/sign-in", WorkspaceSignIn);
app.MapGet("/login", WorkspaceSignIn);
app.MapGet("/api/contact/token", (HttpContext context, IAntiforgery antiforgery) =>
    Results.Ok(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));
app.MapGet("/api/chat/status", (AiChatService chat) => Results.Ok(new { available = chat.IsConfigured }));
app.MapGet("/api/chat/token", (HttpContext context, IAntiforgery antiforgery) =>
    Results.Ok(new { token = antiforgery.GetAndStoreTokens(context).RequestToken }));
app.MapPost("/api/chat", async (HttpContext context, IAntiforgery antiforgery, AiChatService chat, CancellationToken ct) => {
    if (!context.Request.HasJsonContentType())
        return Results.Json(new ChatReply(false, Message: "Send the question as JSON."), statusCode: 415);
    try { await antiforgery.ValidateRequestAsync(context); }
    catch (AntiforgeryValidationException) {
        return Results.BadRequest(new ChatReply(false, Message: "Refresh the page and try again."));
    }
    ChatRequest? request;
    try { request = await context.Request.ReadFromJsonAsync<ChatRequest>(ct); }
    catch (System.Text.Json.JsonException) {
        return Results.BadRequest(new ChatReply(false, Message: "Invalid conversation."));
    }
    var result = await chat.AnswerAsync(request, ct);
    if (result.StatusCode == 429) context.Response.Headers.RetryAfter = "60";
    return Results.Json(result.Reply, statusCode: result.StatusCode);
}).RequireRateLimiting("chat");
app.MapPost("/api/contact", SubmitContact).RequireRateLimiting("contact");
// Compatibility URL, implemented in C#. There is no PHP runtime or public PHP file.
app.MapPost("/contact.php", SubmitContact).RequireRateLimiting("contact");
app.MapGet("/contact.php", () => Results.Json(new ContactResponse(false, "POST required"), statusCode: 405));

app.Run();

static IResult WorkspaceSignIn(IConfiguration configuration)
{
    var value = configuration["TERVOX_APP_URL"];
    if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
        !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        return Results.Problem("Workspace sign-in is temporarily unavailable. Please contact support@tervoxtech.com.", statusCode: 503);
    return Results.Redirect(new Uri(new Uri(uri.AbsoluteUri.TrimEnd('/') + "/"), "login").AbsoluteUri);
}

static async Task<IResult> SubmitContact(HttpContext context, IAntiforgery antiforgery,
    ContactEmailSender sender, CancellationToken ct)
{
    if (!context.Request.HasFormContentType)
        return Results.Json(new ContactResponse(false, "Submit the contact form using form data."), statusCode: 415);
    try { await antiforgery.ValidateRequestAsync(context); }
    catch (AntiforgeryValidationException) {
        return Results.BadRequest(new ContactResponse(false, "Refresh the page and submit the form again."));
    }
    IFormCollection form;
    try { form = await context.Request.ReadFormAsync(ct); }
    catch (InvalidDataException) {
        return Results.BadRequest(new ContactResponse(false, "Invalid or oversized form."));
    }
    var parsed = ContactInquiry.Parse(form);
    if (parsed.Error is not null) return Results.BadRequest(new ContactResponse(false, parsed.Error));
    if (parsed.IsBot) return Results.Ok(new ContactResponse(true, "Accepted for delivery"));
    var result = await sender.SendAsync(parsed.Inquiry!, context.Request.Headers["X-Submission-ID"].ToString(), ct);
    return Results.Json(new ContactResponse(result.Ok, result.Message, result.ConfirmationSent), statusCode: result.StatusCode);
}

public partial class Program { }
