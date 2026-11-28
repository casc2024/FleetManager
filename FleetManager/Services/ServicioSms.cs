using System.Text;
using System.Text.Json;

namespace FleetManager.Services;

/// <summary>Result of sending one SMS: whether it was accepted, the provider id and an error.</summary>
public record SmsResultado(bool Ok, string? Sid, string? Error);

public interface IServicioSms
{
    bool Configurado { get; }
    string Proveedor { get; }
    string? NumeroOrigen { get; }
    /// <summary>Sends one SMS to a US number (E.164, e.g. +14695551234).</summary>
    Task<SmsResultado> EnviarAsync(string telefono, string mensaje, CancellationToken ct = default);
    /// <summary>Normalizes a US phone to E.164 (+1XXXXXXXXXX). Returns null when it is not a valid 10/11 digit US number.</summary>
    string? Normalizar(string? telefono);
}

/// <summary>
/// SMS over Twilio's HTTPS REST API — works on Railway (no special ports, unlike SMTP).
/// Numbers are US E.164 (+1XXXXXXXXXX). The inbound webhook is handled in DispatchController.
///
/// Environment variables:
///   TWILIO_ACCOUNT_SID   ACxxxxxxxx...
///   TWILIO_AUTH_TOKEN    (secret)
///   TWILIO_FROM          the Twilio phone number, E.164, e.g. +14695550123
/// </summary>
public class ServicioSms : IServicioSms
{
    private readonly ILogger<ServicioSms> _log;
    private readonly IHttpClientFactory _http;
    private readonly string? _sid, _token, _from;

    public ServicioSms(IConfiguration cfg, ILogger<ServicioSms> log, IHttpClientFactory http)
    {
        _log = log; _http = http;
        string? V(string k) => Environment.GetEnvironmentVariable(k) ?? cfg[k];
        _sid = V("TWILIO_ACCOUNT_SID");
        _token = V("TWILIO_AUTH_TOKEN");
        _from = Normalizar(V("TWILIO_FROM")) ?? V("TWILIO_FROM");
    }

    public bool Configurado =>
        !string.IsNullOrWhiteSpace(_sid) && !string.IsNullOrWhiteSpace(_token) && !string.IsNullOrWhiteSpace(_from);

    public string Proveedor => Configurado ? "Twilio" : "not configured";
    public string? NumeroOrigen => _from;

    public string? Normalizar(string? telefono)
    {
        if (string.IsNullOrWhiteSpace(telefono)) return null;
        var digits = new string(telefono.Where(char.IsDigit).ToArray());
        if (digits.Length == 10) return "+1" + digits;                 // 4695551234
        if (digits.Length == 11 && digits[0] == '1') return "+" + digits; // 14695551234
        return null;
    }

    public async Task<SmsResultado> EnviarAsync(string telefono, string mensaje, CancellationToken ct = default)
    {
        var to = Normalizar(telefono);
        if (to == null) return new(false, null, "Invalid US phone number.");
        if (string.IsNullOrWhiteSpace(mensaje)) return new(false, null, "Empty message.");
        if (!Configurado)
            return new(false, null, "SMS is not configured on the server (set TWILIO_ACCOUNT_SID / TWILIO_AUTH_TOKEN / TWILIO_FROM).");

        try
        {
            var cliente = _http.CreateClient();
            cliente.Timeout = TimeSpan.FromSeconds(30);
            var url = $"https://api.twilio.com/2010-04-01/Accounts/{_sid}/Messages.json";
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{_sid}:{_token}"));
            req.Headers.Add("Authorization", "Basic " + basic);
            req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["To"] = to,
                ["From"] = _from!,
                ["Body"] = mensaje
            });

            using var resp = await cliente.SendAsync(req, ct);
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
            {
                _log.LogWarning("Twilio {code}: {body}", (int)resp.StatusCode, body);
                return new(false, null, $"Twilio {(int)resp.StatusCode}: {ExtraerMensaje(body)}");
            }
            string? sid = null, status = null;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("sid", out var s)) sid = s.GetString();
                if (doc.RootElement.TryGetProperty("status", out var st)) status = st.GetString();
                if(status is "failed" or "undelivered")return new(false,sid,ExtraerMensaje(body));
            }
            catch { /* keep sid null */ }
            _log.LogInformation("SMS sent to {to} (sid {sid}, {status})", to, sid, status);
            return new(true, sid, null);
        }
        catch (Exception ex)
        {
            _log.LogError(ex, "Error sending SMS");
            return new(false, null, ex.Message);
        }
    }

    private static string ExtraerMensaje(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var code=doc.RootElement.TryGetProperty("code",out var c)?c.ToString():doc.RootElement.TryGetProperty("error_code",out var ec)?ec.ToString():"";
            if(code=="21408")return "Twilio 21408: Destination blocked by Messaging Geo Permissions. Enable the recipient's country in Twilio > Messaging > Settings > Geo Permissions.";
            if (doc.RootElement.TryGetProperty("message", out var m)) return (code.Length>0?"Error "+code+": ":"")+(m.GetString() ?? "SMS rejected.");
            if(code.Length>0)return "Twilio error "+code+". Check the message log in Twilio.";
        }
        catch { /* ignore */ }
        return body.Length > 200 ? body[..200] : body;
    }
}
