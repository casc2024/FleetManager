using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;

namespace Tervox.Website;

public sealed record ContactDelivery(bool Ok, string Message, int StatusCode, bool ConfirmationSent = false);

public sealed class ContactEmailSender(IWebsiteEmailTransport transport, IConfiguration configuration,
    ILogger<ContactEmailSender> logger, IHostEnvironment environment) : IDisposable
{
    readonly MemoryCache submissions = new(new MemoryCacheOptions { SizeLimit = 1000 });
    readonly object cacheLock = new();

    public async Task<ContactDelivery> SendAsync(ContactInquiry inquiry, string submissionId, CancellationToken ct)
    {
        if (!transport.IsConfigured) {
            logger.LogWarning("Website email configuration is incomplete. {Setting}", transport.ConfigurationError);
            return environment.IsDevelopment()
                ? new(false, "Email is not configured. " + transport.ConfigurationError, 503)
                : Unavailable();
        }
        var identity = Guid.TryParse(submissionId, out var id) ? id : Guid.NewGuid();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(inquiry))));
        var key = $"{identity:N}-{hash}";
        Submission state;
        lock (cacheLock) {
            if (!submissions.TryGetValue(key, out Submission? found)) {
                found = new();
                submissions.Set(key, found, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(24) });
            }
            state = found!;
        }
        await state.Gate.WaitAsync(ct);
        try {
            if (!state.TeamSent) {
                await transport.SendAsync(ContactEmailTemplates.Team(inquiry, configuration["CONTACT_TO"]!), key + ".team", ct);
                state.TeamSent = true;
            }
            if (!state.ConfirmationSent) {
                try {
                    await transport.SendAsync(ContactEmailTemplates.Confirmation(inquiry, configuration["MAIL_FROM"]!), key + ".confirmation", ct);
                    state.ConfirmationSent = true;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception exception) when (exception is EmailDeliveryException or IOException or OperationCanceledException) {
                    logger.LogWarning("Inquiry received, but customer confirmation unavailable. Error type {Type}", exception.GetType().Name);
                    return new(true, "Your request has been received, but we could not send the confirmation email. Our team will respond as soon as possible.", 202);
                }
            }
            return new(true, "Thank you for contacting TERVOX. Your request has been received. Please check your inbox for a confirmation email. Our team will respond as soon as possible.", 200, true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception) when (exception is EmailDeliveryException or IOException or OperationCanceledException) {
            logger.LogWarning("Website inquiry email unavailable. Error type {Type}", exception.GetType().Name);
            return Unavailable();
        }
        finally { state.Gate.Release(); }
    }

    static ContactDelivery Unavailable() => new(false,
        "Mail service unavailable. Please try again later or contact support@tervoxtech.com.", 503);
    public void Dispose() => submissions.Dispose();
    sealed class Submission
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public bool TeamSent, ConfirmationSent;
    }
}
