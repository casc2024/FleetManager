using System.Net.Http.Headers;
using System.Text.Json;
using MailKit;
using MailKit.Security;
using MimeKit;

namespace Tervox.Website;

public interface IWebsiteEmailTransport
{
    bool IsConfigured { get; }
    string? ConfigurationError => IsConfigured ? null : "Email provider settings are incomplete.";
    Task SendAsync(WebsiteEmail email, string identity, CancellationToken ct);
}
public sealed class EmailDeliveryException : Exception { }

public sealed class WebsiteEmailTransport(IConfiguration configuration, IHttpClientFactory factory,
    IWebHostEnvironment environment) : IWebsiteEmailTransport
{
    string Provider => (configuration["EMAIL_PROVIDER"] ?? "smtp").Trim().ToLowerInvariant();
    string LogoPath => Path.Combine(environment.ContentRootPath, "EmailAssets", "tervox-logo.png");
    public bool IsConfigured => ConfigurationError is null;
    public string? ConfigurationError {
        get {
            var name = configuration["MAIL_FROM_NAME"];
            if (!ContactInquiry.IsEmail(configuration["MAIL_FROM"]) || !ContactInquiry.IsEmail(configuration["CONTACT_TO"]) ||
                string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['\r', '\n', '<', '>']) >= 0)
                return "Check MAIL_FROM, MAIL_FROM_NAME and CONTACT_TO.";
            if (!File.Exists(LogoPath)) return "The email logo file is missing from EmailAssets.";
            if (Provider == "resend") return string.IsNullOrWhiteSpace(configuration["RESEND_API_KEY"]) ? "Configure RESEND_API_KEY." : null;
            if (Provider != "smtp") return "EMAIL_PROVIDER must be smtp or resend.";
            var host = configuration["SMTP_HOST"];
            if (string.IsNullOrWhiteSpace(host) || host.Contains("://") || host.Any(char.IsWhiteSpace)) return "Configure a valid SMTP_HOST.";
            if (!int.TryParse(configuration["SMTP_PORT"], out var port) || port is < 1 or > 65535) return "Configure a valid SMTP_PORT.";
            if (configuration["SMTP_SECURITY"] is not ("SslOnConnect" or "StartTls") ||
                (port == 465 && configuration["SMTP_SECURITY"] != "SslOnConnect")) return "Configure SMTP_SECURITY correctly for the SMTP port.";
            if (string.IsNullOrWhiteSpace(configuration["SMTP_USER"])) return "Configure SMTP_USER with the mailbox address.";
            if (string.IsNullOrWhiteSpace(configuration["SMTP_PASS"])) return "Set SMTP_PASS to the mailbox password in appsettings.Local.json or the server environment, then restart the application.";
            return null;
        }
    }

    public async Task SendAsync(WebsiteEmail email, string identity, CancellationToken ct)
    {
        if (!IsConfigured) throw new EmailDeliveryException();
        try {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            if (Provider == "resend") await SendResendAsync(email, identity, timeout.Token);
            else {
                using var message = BuildMessage(email, identity);
                using var client = new MailKit.Net.Smtp.SmtpClient { Timeout = 25000 };
                var security = configuration["SMTP_SECURITY"] == "SslOnConnect" ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
                await client.ConnectAsync(configuration["SMTP_HOST"]!.Trim(), int.Parse(configuration["SMTP_PORT"]!), security, timeout.Token);
                await client.AuthenticateAsync(configuration["SMTP_USER"]!.Trim(), configuration["SMTP_PASS"]!, timeout.Token);
                await client.SendAsync(message, timeout.Token);
                // Once DATA is accepted, a disconnect failure must not turn acceptance into a retry.
                try { await client.DisconnectAsync(true, timeout.Token); }
                catch (Exception exception) when (exception is IOException or MailKit.ProtocolException or MailKit.CommandException or OperationCanceledException) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException or MailKit.CommandException
            or MailKit.ProtocolException or System.Security.Authentication.AuthenticationException or MailKit.Security.AuthenticationException
            or SslHandshakeException or ServiceNotConnectedException or ServiceNotAuthenticatedException
            or OperationCanceledException or System.Net.Sockets.SocketException) {
            throw new EmailDeliveryException();
        }
    }

    public MimeMessage BuildMessage(WebsiteEmail email, string identity)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(configuration["MAIL_FROM_NAME"], configuration["MAIL_FROM"]!));
        message.To.Add(MailboxAddress.Parse(email.To));
        message.ReplyTo.Add(MailboxAddress.Parse(email.ReplyTo));
        message.Subject = email.Subject;
        message.MessageId = identity + "@tervoxtech.com";
        if (email.IsConfirmation) message.Headers.Add("Auto-Submitted", "auto-replied");
        var body = new BodyBuilder { HtmlBody = email.Html, TextBody = email.Text };
        var logo = body.LinkedResources.Add(LogoPath);
        logo.ContentId = "tervox-logo";
        logo.ContentDisposition = new ContentDisposition(ContentDisposition.Inline);
        message.Body = body.ToMessageBody();
        return message;
    }

    async Task SendResendAsync(WebsiteEmail email, string identity, CancellationToken ct)
    {
        var payload = new {
            from = $"{configuration["MAIL_FROM_NAME"]} <{configuration["MAIL_FROM"]}>",
            to = new[] { email.To }, reply_to = new[] { email.ReplyTo }, subject = email.Subject,
            html = email.Html, text = email.Text,
            attachments = new[] { new { filename = "tervox-logo.png", content_id = "tervox-logo",
                content = Convert.ToBase64String(await File.ReadAllBytesAsync(LogoPath, ct)) } }
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", configuration["RESEND_API_KEY"]!.Trim());
        request.Headers.Add("Idempotency-Key", "tervox-contact/" + identity);
        request.Content = JsonContent.Create(payload);
        using var client = factory.CreateClient("Resend");
        using var response = await client.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw new EmailDeliveryException();
        using var document = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("id", out var id) ||
            id.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(id.GetString())) throw new EmailDeliveryException();
    }
}
