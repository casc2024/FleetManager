using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;
using Tervox.Website;

static class EmailChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        var input = new ContactInquiry("Alex", "Visitor", "visitor@example.com", "555-0100", "Example Fleet", "11–50 trucks", "TERVOX Dispatch", "<script>bad()</script>\nPlease send details.");
        var values = new Dictionary<string, string?> {
            ["EMAIL_PROVIDER"] = "smtp", ["MAIL_FROM"] = "support@tervoxtech.com", ["CONTACT_TO"] = "support@tervoxtech.com",
            ["MAIL_FROM_NAME"] = "TERVOX", ["SMTP_HOST"] = "smtpout.secureserver.net", ["SMTP_PORT"] = "465",
            ["SMTP_SECURITY"] = "SslOnConnect", ["SMTP_USER"] = "support@tervoxtech.com", ["SMTP_PASS"] = "test-only"
        };
        IConfiguration Config() => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var mock = new FakeEmailTransport();
        ContactEmailSender Sender() => new(mock, Config(), NullLogger<ContactEmailSender>.Instance, new AiEnvironment());
        using var sender = Sender();
        var id = Guid.NewGuid().ToString();
        var result = await sender.SendAsync(input, id, default);
        check(result.Ok && result.ConfirmationSent && mock.Sent.Count == 2, "Two email workflow");
        check(mock.Sent[0].To == "support@tervoxtech.com" && mock.Sent[0].ReplyTo == input.Email, "Team routing");
        check(mock.Sent[1].To == input.Email && mock.Sent[1].ReplyTo == "support@tervoxtech.com", "Customer routing");
        check(mock.Sent[1].Text.Contains("Dear Alex Visitor,"), "Personalized formal greeting");
        check(mock.Sent[1].Text.Contains("as soon as possible") && mock.Sent[1].Text.Contains("Thank you"), "Acknowledgment wording");
        check(mock.Sent[1].Text.Contains(input.Company) && mock.Sent[1].Text.Contains(input.Fleet) && mock.Sent[1].Text.Contains(input.Interest) && mock.Sent[1].Text.Contains(input.Phone), "Form summary");
        check(!mock.Sent[1].Html.Contains("<script>") && mock.Sent[1].Html.Contains("&lt;script&gt;"), "Email HTML encoded");
        check(mock.Sent.All(m => m.Html.Contains("cid:tervox-logo")), "Both messages branded");
        await sender.SendAsync(input, id, default);
        check(mock.Sent.Count == 2, "Duplicate submission suppressed");
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => sender.SendAsync(input, id, default)));
        check(mock.Sent.Count == 2, "Concurrent retries suppressed");
        mock = new FakeEmailTransport { FailConfirmationOnce = true };
        using var partialSender = Sender();
        var partial = await partialSender.SendAsync(input, id, default);
        check(partial.Ok && !partial.ConfirmationSent && partial.StatusCode == 202, "Partial success is honest");
        check(mock.Sent.Count == 1 && !mock.Sent[0].IsConfirmation, "Team request retained after acknowledgment failure");
        check((await partialSender.SendAsync(input, id, default)).ConfirmationSent, "Failed acknowledgment retry succeeds");
        check(mock.Sent.Count == 2, "Acknowledgment retry does not resend team email");
        mock = new FakeEmailTransport { FailTeam = true };
        using var failSender = Sender();
        check(!(await failSender.SendAsync(input, id, default)).Ok && mock.Sent.Count == 0, "No confirmation before team acceptance");
        mock = new FakeEmailTransport { IsConfigured = false };
        using var missingSender = Sender();
        check((await missingSender.SendAsync(input, id, default)).StatusCode == 503 && mock.Attempts == 0, "Missing credentials does not send");

        var environment = new AiEnvironment();
        var http = new EmailHttpHandler();
        WebsiteEmailTransport Transport() => new(Config(), new EmailHttpFactory(http), environment);
        check(Transport().IsConfigured, "GoDaddy SMTPS configured without Resend");
        var confirmation = ContactEmailTemplates.Confirmation(input, values["MAIL_FROM"]!);
        using (var mime = Transport().BuildMessage(confirmation, "sample-confirmation")) {
            check(mime.From.Mailboxes.Single().Address == "support@tervoxtech.com", "SMTP sender fixed");
            check(mime.To.Mailboxes.Single().Address == input.Email && mime.ReplyTo.Mailboxes.Single().Address == "support@tervoxtech.com", "SMTP envelope recipients");
            check(mime.Headers["Auto-Submitted"] == "auto-replied", "Auto reply marked");
            check(mime.TextBody!.Contains("Dear Alex Visitor,") && mime.HtmlBody!.Contains("cid:tervox-logo"), "MIME alternatives");
            var logo = mime.BodyParts.OfType<MimePart>().Single(p => p.ContentId == "tervox-logo");
            check(logo.ContentType.MimeType == "image/png" && logo.ContentDisposition!.Disposition == "inline", "Logo embedded inline");
            using var bytes = new MemoryStream(); logo.Content!.DecodeTo(bytes);
            check(bytes.ToArray().SequenceEqual(await File.ReadAllBytesAsync(Path.Combine(environment.ContentRootPath, "EmailAssets", "tervox-logo.png"))), "Original logo bytes preserved");
        }
        values["SMTP_PASS"] = ""; check(!Transport().IsConfigured, "SMTP missing password rejected");
        check(Transport().ConfigurationError!.Contains("SMTP_PASS"), "Missing mailbox password has actionable diagnostic");
        using (var diagnostics = new ContactEmailSender(Transport(), Config(), NullLogger<ContactEmailSender>.Instance, new AiEnvironment()))
            check((await diagnostics.SendAsync(input, id, default)).Message.Contains("SMTP_PASS"), "Local contact form identifies missing password");
        using (var diagnostics = new ContactEmailSender(Transport(), Config(), NullLogger<ContactEmailSender>.Instance, new AiEnvironment { EnvironmentName = "Production" }))
            check(!(await diagnostics.SendAsync(input, id, default)).Message.Contains("SMTP_PASS"), "Production keeps configuration diagnostics private");
        values["SMTP_PASS"] = "test-only";
        values["SMTP_SECURITY"] = "None"; check(!Transport().IsConfigured, "Unencrypted SMTP rejected");
        values["SMTP_SECURITY"] = "StartTls"; check(!Transport().IsConfigured, "Wrong port 465 encryption rejected");
        values["SMTP_PORT"] = "587"; check(Transport().IsConfigured, "STARTTLS supported");
        values["EMAIL_PROVIDER"] = "invalid"; check(!Transport().IsConfigured, "Unknown provider rejected");
        values["EMAIL_PROVIDER"] = "smtp";
        values["SMTP_PASS"] = ""; values["RESEND_API_KEY"] = "test-only";
        check(!Transport().IsConfigured, "SMTP never silently falls back to Resend");
        values["EMAIL_PROVIDER"] = "resend";
        check(Transport().IsConfigured, "Explicit Resend still available");
        await Transport().SendAsync(confirmation, "confirmation-id", default);
        using (var payload = JsonDocument.Parse(http.Body!)) {
            check(payload.RootElement.GetProperty("to")[0].GetString() == input.Email, "Resend visitor recipient");
            check(payload.RootElement.GetProperty("attachments")[0].GetProperty("content_id").GetString() == "tervox-logo", "Resend inline logo");
        }
        check(http.Key == "tervox-contact/confirmation-id", "Resend idempotency preserved");
        foreach (var response in new[] { "{}", "invalid" }) {
            http.Response = response;
            try { await Transport().SendAsync(confirmation, "test", default); check(false, "Invalid provider response must fail"); }
            catch (EmailDeliveryException) { check(true, "Malformed provider response rejected"); }
        }
        http.Status = HttpStatusCode.Forbidden;
        try { await Transport().SendAsync(confirmation, "test", default); check(false, "Provider rejection must fail"); }
        catch (EmailDeliveryException) { check(true, "Provider rejection handled"); }

        var previewRoot = Path.GetFullPath(Path.Combine(environment.ContentRootPath, "..", "work", "website-email-preview"));
        Directory.CreateDirectory(previewRoot);
        var preview = ContactEmailTemplates.Confirmation(input with { First = "Alexander", Last = "Schreiber", Message = "I would like more information about TERVOX Dispatch." }, "support@tervoxtech.com");
        await File.WriteAllTextAsync(Path.Combine(previewRoot, "confirmation.html"), preview.Html.Replace("cid:tervox-logo", "tervox-logo.png"));
        File.Copy(Path.Combine(environment.ContentRootPath, "EmailAssets", "tervox-logo.png"), Path.Combine(previewRoot, "tervox-logo.png"), true);
        using var sample = Transport().BuildMessage(preview, "preview");
        await sample.WriteToAsync(Path.Combine(previewRoot, "confirmation.eml"));
    }
}
sealed class FakeEmailTransport : IWebsiteEmailTransport
{
    public bool IsConfigured { get; set; } = true;
    public List<WebsiteEmail> Sent = [];
    public bool FailTeam, FailConfirmationOnce;
    public int Attempts;
    public async Task SendAsync(WebsiteEmail email, string identity, CancellationToken ct)
    {
        Attempts++;
        if (FailTeam && !email.IsConfirmation) throw new EmailDeliveryException();
        if (FailConfirmationOnce && email.IsConfirmation) { FailConfirmationOnce = false; throw new EmailDeliveryException(); }
        await Task.Delay(5, ct);
        Sent.Add(email);
    }
}
sealed class EmailHttpFactory(EmailHttpHandler handler) : IHttpClientFactory
{
    public HttpClient CreateClient(string name) => new(handler, disposeHandler: false) { BaseAddress = new("https://api.resend.com/") };
}
sealed class EmailHttpHandler : HttpMessageHandler
{
    public string? Body, Key;
    public string Response = "{\"id\":\"mock-message\"}";
    public HttpStatusCode Status = HttpStatusCode.OK;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Body = await request.Content!.ReadAsStringAsync(ct);
        Key = request.Headers.GetValues("Idempotency-Key").Single();
        return new HttpResponseMessage(Status) { Content = new StringContent(Response) };
    }
}
