using MailKit;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;

namespace FleetManager.Services;

/// <summary>An email attachment (e.g. the quote PDF).</summary>
public record AdjuntoCorreo(string Nombre, byte[] Contenido, string TipoMime);

public interface IServicioCorreo
{
    bool Configurado { get; }
    string Proveedor { get; }
    string? ErrorConfiguracion { get; }
    string? Remitente { get; }
    /// <summary>Envía el correo. Devuelve (ok, mensajeDeError).</summary>
    Task<(bool ok, string? error)> EnviarAsync(IEnumerable<string> para, IEnumerable<string> cc, IEnumerable<string> cco,
                                               string asunto, string html, string textoPlano, CancellationToken ct = default,
                                               IEnumerable<AdjuntoCorreo>? adjuntos = null);
}

/// <summary>
/// Envío por SMTP con TLS o mediante la API HTTPS de Resend:
///   · Si existe RESEND_API_KEY usa la API HTTPS de Resend (recomendado en Railway:
///     no depende de puertos SMTP).
///   · Si no, usa SMTP con MailKit (Gmail, Outlook 365, SendGrid, Brevo, Mailgun…).
///
/// Variables de entorno:
///   EMAIL_PROVIDER (resend, smtp o auto); Resend explícito no usa SMTP como respaldo.
///   SMTP_HOST, SMTP_PORT (587), SMTP_USER, SMTP_PASS, SMTP_SECURITY (SslOnConnect para 465, StartTls para 587), SMTP_SSL (compatibilidad),
///   MAIL_FROM ("TERVOX &lt;support@tervoxtech.com&gt;" o solo el correo), MAIL_FROM_NAME
///   RESEND_API_KEY (alternativa por API)
/// </summary>
public class ServicioCorreo : IServicioCorreo
{
    private readonly IConfiguration _cfg;
    private readonly bool _snapshot;
    private readonly string _security;
    private readonly ILogger<ServicioCorreo> _log;
    private readonly IHttpClientFactory _http;

    private readonly string? _resendKey, _host, _usuario, _clave, _remitente, _nombreRemitente;
    private readonly int _puerto;
    private readonly bool _ssl;
    private readonly bool _anonimo;
    private readonly string _proveedorSeleccionado;
    private bool UsaResend=>_proveedorSeleccionado=="resend"||_proveedorSeleccionado=="auto"&&!string.IsNullOrWhiteSpace(_resendKey);

    public ServicioCorreo(IConfiguration cfg, ILogger<ServicioCorreo> log, IHttpClientFactory http):this(cfg,log,http,false){}
    // A singleton sees updated local configuration. Each send takes one immutable snapshot.
    private ServicioCorreo Snapshot()=>new(_cfg,_log,_http,true);
    private ServicioCorreo(IConfiguration cfg, ILogger<ServicioCorreo> log, IHttpClientFactory http,bool snapshot)
    {
        _cfg=cfg;_snapshot=snapshot;_log = log; _http = http;
        string? V(string k) => Environment.GetEnvironmentVariable(k) ?? cfg[k];

        _resendKey = V("RESEND_API_KEY")?.Trim();
        _proveedorSeleccionado=string.IsNullOrWhiteSpace(V("EMAIL_PROVIDER"))?"auto":V("EMAIL_PROVIDER")!.Trim().ToLowerInvariant();
        _host = V("SMTP_HOST")?.Trim();
        var portText=V("SMTP_PORT");
        _puerto = string.IsNullOrWhiteSpace(portText)?587:int.TryParse(portText,out var p)?p:0;
        _usuario = V("SMTP_USER")?.Trim();
        _clave = _host?.Equals("smtp.gmail.com",StringComparison.OrdinalIgnoreCase)==true
            ?new string((V("SMTP_PASS")??"").Where(c=>!char.IsWhiteSpace(c)).ToArray()):V("SMTP_PASS");
        _ssl = !string.Equals(V("SMTP_SSL"), "false", StringComparison.OrdinalIgnoreCase);
        _security=string.IsNullOrWhiteSpace(V("SMTP_SECURITY"))?(_puerto==465?"SslOnConnect":_ssl?"StartTls":"None"):V("SMTP_SECURITY")!.Trim();
        _anonimo=string.Equals(V("SMTP_ALLOW_ANONYMOUS"),"true",StringComparison.OrdinalIgnoreCase);
        _remitente = (string.IsNullOrWhiteSpace(V("MAIL_FROM"))?(UsaResend?null:_usuario):V("MAIL_FROM"))?.Trim();
        _nombreRemitente = string.IsNullOrWhiteSpace(V("MAIL_FROM_NAME"))?"TERVOX":V("MAIL_FROM_NAME")!.Trim();
    }

    public bool Configurado => ErrorConfiguracion==null;
    public string? Remitente=>_snapshot?_remitente:Snapshot().Remitente;
    public string? ErrorConfiguracion {
        get {
            if(!_snapshot)return Snapshot().ErrorConfiguracion;
            if(_proveedorSeleccionado is not ("auto" or "resend" or "smtp"))return "EMAIL_PROVIDER must be resend, smtp or auto.";
            if(UsaResend&&string.IsNullOrWhiteSpace(_resendKey))return "Resend is selected. Configure RESEND_API_KEY and MAIL_FROM using your verified sender domain.";
            if(!UsaResend&&string.IsNullOrWhiteSpace(_host))return "Email is not configured. Set EMAIL_PROVIDER=resend, RESEND_API_KEY and MAIL_FROM, or configure SMTP_HOST, SMTP_USER, SMTP_PASS and MAIL_FROM.";
            if(string.IsNullOrWhiteSpace(_remitente)||!MailAddress.TryCreate(_remitente,out var sender)||!sender.Host.Contains('.')||_remitente.Contains('\r')||_remitente.Contains('\n'))return UsaResend?"Set MAIL_FROM to a valid sender email address on a verified Resend domain.":"Set MAIL_FROM to a valid sender email address.";
            if(UsaResend)return null;
            if(_puerto is <1 or >65535)return "SMTP_PORT must be a number between 1 and 65535.";
            if(_security is not ("SslOnConnect" or "StartTls" or "None"))return "SMTP_SECURITY must be SslOnConnect or StartTls.";
            if(_puerto==465&&_security!="SslOnConnect")return "Port 465 requires SMTP_SECURITY=SslOnConnect.";
            if(_security=="None"&&(!_anonimo||!new[]{"localhost","127.0.0.1","::1"}.Contains(_host,StringComparer.OrdinalIgnoreCase)))return "Use encrypted SMTP with SslOnConnect or StartTls.";
            if(_host!.Contains("://")||_host.Any(char.IsWhiteSpace))return "SMTP_HOST must contain only the mail server hostname, without a URL prefix.";
            if(!_anonimo&&(string.IsNullOrWhiteSpace(_usuario)||string.IsNullOrWhiteSpace(_clave)))return "SMTP credentials are incomplete. Set SMTP_USER and SMTP_PASS. Gmail requires an app password.";
            return null;
        }
    }

    public string Proveedor => !_snapshot?Snapshot().Proveedor:UsaResend ? "Resend API"
        : !string.IsNullOrWhiteSpace(_host) ? $"SMTP {_host}:{_puerto}" : "sin configurar";

    public async Task<(bool ok, string? error)> EnviarAsync(IEnumerable<string> para, IEnumerable<string> cc, IEnumerable<string> cco,
        string asunto, string html, string textoPlano, CancellationToken ct = default,
        IEnumerable<AdjuntoCorreo>? adjuntos = null)
    {
        if(!_snapshot)return await Snapshot().EnviarAsync(para,cc,cco,asunto,html,textoPlano,ct,adjuntos);
        var to = para.Where(EsCorreo).Distinct().ToList();
        var copia = cc.Where(EsCorreo).Distinct().ToList();
        var oculta = cco.Where(EsCorreo).Distinct().ToList();
        if (to.Count + copia.Count + oculta.Count == 0) return (false, "There are no recipients configured");
        if (!Configurado) return (false, ErrorConfiguracion);

        var lista = adjuntos?.ToList();
        try
        {
            if (UsaResend)
                return await EnviarPorResendAsync(to, copia, oculta, asunto, html, textoPlano, lista, ct);
            return await EnviarPorSmtpAsync(to, copia, oculta, asunto, html, textoPlano, lista, ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch (Exception ex)
        {
            _log.LogWarning("Email delivery failed. Provider {Provider}; error type {Type}",Proveedor,ex.GetType().Name);
            if(ex is MailKit.Security.AuthenticationException)return(false,"SMTP authentication failed. Check the GoDaddy mailbox credentials.");
            if(ex is MailKit.Security.SslHandshakeException)return(false,"SMTP TLS connection failed. Check the hostname, port and SMTP_SECURITY setting.");
            if(ex is MailKit.Net.Smtp.SmtpCommandException or MailKit.Net.Smtp.SmtpProtocolException)return(false,"SMTP rejected the email. Check mailbox authorization and provider limits.");
            if(ex is SmtpException smtp){
                if((int)smtp.StatusCode is 530 or 534 or 535 or 538||smtp.InnerException is System.Security.Authentication.AuthenticationException)return(false,"SMTP authentication failed. Check SMTP_USER and SMTP_PASS; Gmail requires an app password.");
                return(false,"SMTP delivery failed. Check sender authorization and network access. On Railway, SMTP requires Pro or higher; HTTPS email APIs work without SMTP ports.");
            }
            return (false, ex is OperationCanceledException or HttpRequestException?"The email provider could not be reached or timed out. Check email configuration and network access.":"Email delivery failed. Check the email provider configuration and server logs.");
        }
    }

    // ------------------------------------------------------------------
    private async Task<(bool, string?)> EnviarPorSmtpAsync(List<string> to, List<string> cc, List<string> cco,
        string asunto, string html, string texto, List<AdjuntoCorreo>? adjuntos, CancellationToken ct)
    {
        using var mensaje = new MimeKit.MimeMessage();
        mensaje.From.Add(new MimeKit.MailboxAddress(_nombreRemitente,SoloCorreo(_remitente!)));
        mensaje.Subject=asunto;
        foreach(var x in to)mensaje.To.Add(MimeKit.MailboxAddress.Parse(x));
        foreach(var x in cc)mensaje.Cc.Add(MimeKit.MailboxAddress.Parse(x));
        foreach(var x in cco)mensaje.Bcc.Add(MimeKit.MailboxAddress.Parse(x));
        var body=new MimeKit.BodyBuilder{TextBody=texto,HtmlBody=html};
        if(adjuntos!=null)foreach(var a in adjuntos)body.Attachments.Add(a.Nombre,a.Contenido,MimeKit.ContentType.Parse(a.TipoMime));
        mensaje.Body=body.ToMessageBody();
        using var cliente=new MailKit.Net.Smtp.SmtpClient{Timeout=30000};
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var security=_security=="SslOnConnect"?MailKit.Security.SecureSocketOptions.SslOnConnect:_security=="StartTls"?MailKit.Security.SecureSocketOptions.StartTls:MailKit.Security.SecureSocketOptions.None;
        await cliente.ConnectAsync(_host!,_puerto,security,timeout.Token);
        if(!_anonimo)await cliente.AuthenticateAsync(_usuario!,_clave!,timeout.Token);
        await cliente.SendAsync(mensaje,timeout.Token);
        // SMTP has accepted DATA; a disconnect error must not encourage duplicate delivery.
        try{await cliente.DisconnectAsync(true,timeout.Token);}catch(Exception ex)when(ex is IOException or MailKit.ProtocolException or MailKit.CommandException or OperationCanceledException){}
        _log.LogInformation("Email accepted by SMTP. Recipients {Count}",to.Count+cc.Count+cco.Count);
        return(true,null);
    }

    // ------------------------------------------------------------------
    private async Task<(bool, string?)> EnviarPorResendAsync(List<string> to, List<string> cc, List<string> cco,
        string asunto, string html, string texto, List<AdjuntoCorreo>? adjuntos, CancellationToken ct)
    {
        var cuerpo = new Dictionary<string, object?>
        {
            ["from"] = _remitente!.Contains('<') ? _remitente : $"{_nombreRemitente} <{_remitente}>",
            ["to"] = to,
            ["subject"] = asunto,
            ["html"] = html,
            ["text"] = texto
        };
        if (cc.Count > 0) cuerpo["cc"] = cc;
        if (cco.Count > 0) cuerpo["bcc"] = cco;
        if (adjuntos != null && adjuntos.Count > 0)
            cuerpo["attachments"] = adjuntos.Select(a => new { filename = a.Nombre, content = Convert.ToBase64String(a.Contenido) }).ToList();

        using var cliente = _http.CreateClient();
        cliente.Timeout = TimeSpan.FromSeconds(30);
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        req.Headers.Add("Authorization", "Bearer " + _resendKey);
        req.Content = new StringContent(JsonSerializer.Serialize(cuerpo), Encoding.UTF8, "application/json");

        using var resp = await cliente.SendAsync(req, ct);
        var contenido = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode){
            _log.LogWarning("Resend rejected email. HTTP {Status}",(int)resp.StatusCode);
            return (false,resp.StatusCode switch{
                HttpStatusCode.Unauthorized=>"Resend authentication failed. Check RESEND_API_KEY.",
                HttpStatusCode.Forbidden=>"Resend rejected the sender or recipient. Verify the MAIL_FROM domain, API key permissions and testing-recipient restrictions.",
                HttpStatusCode.TooManyRequests=>"The email provider limit was reached. Check the Resend sending quota before retrying.",
                _=>$"Resend rejected the email (HTTP {(int)resp.StatusCode}). Check MAIL_FROM, the verified domain and the provider's email logs."
            });
        }
        string? messageId=null;
        try{using var result=JsonDocument.Parse(contenido);if(result.RootElement.TryGetProperty("id",out var id)&&id.ValueKind==JsonValueKind.String)messageId=id.GetString();}catch(JsonException){}
        if(string.IsNullOrWhiteSpace(messageId)||messageId.Length>200)return(false,"Resend did not return a message ID. Check the provider's email logs before retrying.");
        _log.LogInformation("Email accepted by Resend. Message {MessageId}; recipients {Count}",messageId,to.Count+cc.Count+cco.Count);
        return (true, null);
    }

    private static bool EsCorreo(string? s) => !string.IsNullOrWhiteSpace(s) && s.Contains('@') && s.Trim().Length > 3;

    private static string SoloCorreo(string remitente)
    {
        var i = remitente.IndexOf('<');
        return i >= 0 ? remitente[(i + 1)..].TrimEnd('>').Trim() : remitente.Trim();
    }
}
