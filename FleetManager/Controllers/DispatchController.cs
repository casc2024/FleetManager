using System.Security;
using System.Text;
using FleetManager.Models;
using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace FleetManager.Controllers;

/// <summary>
/// Dispatch &amp; Ticket Management (schema "dispatch").
/// Admin endpoints require the "Dispatch" policy. The driver pages (/d/{token})
/// and the Twilio inbound webhook are anonymous, gated by the per-order token.
/// </summary>
public class DispatchController : Controller
{
    private readonly IDispatchRepositorio _repo;
    private readonly IServicioSms _sms;
    private readonly IConfiguration _cfg;
    public DispatchController(IDispatchRepositorio repo, IServicioSms sms, IConfiguration cfg)
    { _repo = repo; _sms = sms; _cfg = cfg; }

    private string U() => User.Usuario()?.Username ?? "unknown";
    private IActionResult R(Resultado r) => r.Ok ? Json(r) : BadRequest(r);

    private string BaseUrl()
    {
        var env = Environment.GetEnvironmentVariable("PUBLIC_BASE_URL") ?? _cfg["PUBLIC_BASE_URL"];
        if (!string.IsNullOrWhiteSpace(env)) return env.TrimEnd('/');
        return $"{Request.Scheme}://{Request.Host}";
    }

    // =============================================================
    // Admin UI + API
    // =============================================================
    [Authorize(Policy = "Dispatch")]
    [HttpGet("/dispatch")]
    public IActionResult Index() => View("Workspace");

    [Authorize(Policy = "Dispatch")]
    [HttpGet("/dispatch/legacy")]
    public IActionResult Legacy() => View("Index");

    [Authorize(Policy = "Dispatch")]
    [HttpGet("/api/dispatch/config")]
    public IActionResult Config() => Json(new { smsConfigured = _sms.Configurado, provider = _sms.Proveedor, from = _sms.NumeroOrigen });

    [Authorize(Policy = "Dispatch")]
    [HttpGet("/api/dispatch/drivers")]
    public async Task<IActionResult> Drivers([FromQuery] bool all, CancellationToken ct)
        => Json(await _repo.ListarConductoresAsync(!all, ct));

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/driver")]
    public async Task<IActionResult> SaveDriver([FromBody] DispatchDriverReq req,[FromServices]DispatchWorkspaceRepository workspace,CancellationToken ct){
        if(!User.CanManageDispatch())return StatusCode(403);
        var parts=(req.Name??"").Split(' ',2,StringSplitOptions.RemoveEmptyEntries);
        var current=req.IdDriver is >0?(await workspace.FleetDrivers(ct)).OfType<System.Text.Json.Nodes.JsonObject>().FirstOrDefault(d=>DispatchWorkspaceRules.Number(d,"id")==req.IdDriver):null;
        var data=new System.Text.Json.Nodes.JsonObject{["firstName"]=req.FirstName??parts.FirstOrDefault()??"",["lastName"]=req.LastName??parts.Skip(1).FirstOrDefault()??"",["email"]=req.Email??"",["phone"]=req.Phone??"",["timeZone"]=req.TimeZone??"America/Chicago",["status"]=req.IsActive?"Active":"Inactive",["vendorId"]=current?["vendorId"]?.DeepClone(),["truckId"]=current?["truckId"]?.DeepClone(),["trailerId"]=current?["trailerId"]?.DeepClone()};
        return R(await workspace.SaveFleetDriver(new(req.IdDriver,(int)(DispatchWorkspaceRules.Number(current??new(),"revision")??0),data),U(),HttpContext.Ip(),ct));
    }

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/driver/delete")]
    public async Task<IActionResult> DeleteDriver([FromBody] DispatchIdReq req, CancellationToken ct)
        => !User.CanManageDispatch()?StatusCode(403):R(await _repo.EliminarConductorAsync(req?.Id ?? 0, U(), HttpContext.Ip(), ct));

    [Authorize(Policy = "Dispatch")]
    [HttpGet("/api/dispatch/orders")]
    public async Task<IActionResult> Orders([FromQuery] string? status, CancellationToken ct)
        => Json(await _repo.ListarOrdenesAsync(status, ct));

    [Authorize(Policy = "Dispatch")]
    [HttpGet("/api/dispatch/order/{id:long}")]
    public async Task<IActionResult> Order(long id, CancellationToken ct)
    {
        var o = await _repo.ObtenerOrdenAsync(id, ct);
        return o == null ? NotFound() : Json(o);
    }

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/order")]
    public async Task<IActionResult> CreateOrder([FromBody] DispatchOrderReq req, CancellationToken ct)
    {
        var res = await _repo.CrearOrdenAsync(req ?? new(), U(), HttpContext.Ip(), ct);
        if (!res.Ok) return BadRequest(res);

        // Notify the driver by SMS with the tokenized link.
        var d = res.Datos!;
        var idOrder = (long)d.GetType().GetProperty("idOrder")!.GetValue(d)!;
        var orderNo = (string)d.GetType().GetProperty("orderNo")!.GetValue(d)!;
        var token = (string)d.GetType().GetProperty("token")!.GetValue(d)!;
        var phone = (string)d.GetType().GetProperty("driverPhone")!.GetValue(d)!;

        var link = $"{BaseUrl()}/d/{token}";
        var loads = req!.ScheduledLoads;
        var body = $"JCK Logistics: Dispatch {orderNo} assigned. "
                 + $"{Short(req.Pickup)} > {Short(req.Delivery)}, {Short(req.Material)}, {loads} load(s). "
                 + $"Open {link} - reply YES to accept.";
        var sms = await _sms.EnviarAsync(phone, body, ct);
        await _repo.RegistrarSmsAsync(idOrder, "out", phone, body, sms.Sid, sms.Ok ? "sent" : ("error: " + sms.Error), ct);

        return Json(Resultado.Bien(
            sms.Ok ? $"Dispatch {orderNo} created and SMS sent to {phone}."
                   : $"Dispatch {orderNo} created. SMS not sent: {sms.Error}",
            new { idOrder, orderNo, token, link, smsSent = sms.Ok, smsError = sms.Error }));
    }

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/order/status")]
    public async Task<IActionResult> OrderStatus([FromBody] OrderStatusReq req, CancellationToken ct)
        => R(await _repo.CambiarEstadoAsync(req?.IdOrder ?? 0, req?.Status ?? "", U(), HttpContext.Ip(), ct));

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/order/resend")]
    public async Task<IActionResult> Resend([FromBody] DispatchIdReq req, CancellationToken ct)
    {
        var o = await _repo.ObtenerOrdenAsync(req?.Id ?? 0, ct);
        if (o == null || o.Token == null || o.DriverPhone == null) return BadRequest(Resultado.Mal("Order not found."));
        var link = $"{BaseUrl()}/d/{o.Token}";
        var body = $"JCK Logistics: Dispatch {o.OrderNo}. {Short(o.Pickup)} > {Short(o.Delivery)}, {Short(o.Material)}. "
                 + $"Open {link} - reply YES to accept.";
        var sms = await _sms.EnviarAsync(o.DriverPhone, body, ct);
        await _repo.RegistrarSmsAsync(o.IdOrder, "out", o.DriverPhone, body, sms.Sid, sms.Ok ? "sent" : ("error: " + sms.Error), ct);
        return sms.Ok ? Json(Resultado.Bien($"SMS re-sent to {o.DriverPhone}."))
                      : BadRequest(Resultado.Mal("SMS not sent: " + sms.Error));
    }

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/ticket")]
    public async Task<IActionResult> AdminTicket([FromBody] DispatchTicketReq req, CancellationToken ct)
    {
        if (req == null || req.IdOrder is not > 0) return BadRequest(Resultado.Mal("Order not specified."));
        req.Token = null; // admin path uses IdOrder
        return R(await _repo.CapturarTicketAsync(req, U(), HttpContext.Ip(), ct));
    }

    [Authorize(Policy = "Dispatch")]
    [HttpPost("/api/dispatch/ticket/review")]
    public async Task<IActionResult> ReviewTicket([FromBody] TicketReviewReq req, CancellationToken ct)
        => R(await _repo.RevisarTicketAsync(req?.IdTicket ?? 0, req?.Status ?? "", U(), HttpContext.Ip(), ct));

    [Authorize(Policy = "Dispatch")]
    [HttpGet("/api/dispatch/ticket/{id:long}/photo")]
    public async Task<IActionResult> TicketPhoto(long id, CancellationToken ct)
    {
        var f = await _repo.ObtenerFotoTicketAsync(id, ct);
        return f == null ? NotFound() : File(f.Bytes, f.Mime);
    }

    // =============================================================
    // Driver mobile page (anonymous, token-gated — no app, no login)
    // =============================================================
    [AllowAnonymous]
    [HttpGet("/d/{token}")]
    public IActionResult Driver(string token)
    {
        ViewBag.Token = token;
        return View();
    }

    // Full driver experience on the web (activation + jobs + tickets + timesheets + settings).
    [AllowAnonymous]
    [HttpGet("/driver")]
    public IActionResult DriverApp() => View("DriverApp");

    [AllowAnonymous]
    [HttpGet("/api/d/{token}")]
    public async Task<IActionResult> DriverOrder(string token, CancellationToken ct)
    {
        var o = await _repo.ObtenerPorTokenAsync(token, ct);
        if (o == null) return NotFound();
        // Do not expose the token back or any admin-only fields the page doesn't need.
        return Json(new
        {
            o.OrderNo, o.DriverName, o.Truck, o.Trailer, o.Pickup, o.Delivery, o.Material,
            o.PickupTime, o.ScheduledLoads, o.RateType, o.FreightRate, o.Status, o.Instructions,
            o.LoadsCaptured, o.NetTonsTotal, o.FreightTotal,
            tickets = o.Tickets.Select(t => new { t.LoadNo, t.TicketNumber, t.NetTons, t.Freight, t.Status, t.HasPhoto })
        });
    }

    [AllowAnonymous]
    [HttpPost("/api/d/{token}/accept")]
    public async Task<IActionResult> DriverAccept(string token, CancellationToken ct)
    {
        var o = await _repo.ObtenerPorTokenAsync(token, ct);
        if (o == null) return NotFound();
        return R(await _repo.CambiarEstadoAsync(o.IdOrder, "Accepted", "driver(web)", HttpContext.Ip(), ct));
    }

    [AllowAnonymous]
    [HttpPost("/api/d/{token}/complete")]
    public async Task<IActionResult> DriverComplete(string token, CancellationToken ct)
    {
        var o = await _repo.ObtenerPorTokenAsync(token, ct);
        if (o == null) return NotFound();
        return R(await _repo.CambiarEstadoAsync(o.IdOrder, "Completed", "driver(web)", HttpContext.Ip(), ct));
    }

    [AllowAnonymous]
    [HttpPost("/api/d/{token}/ticket")]
    public async Task<IActionResult> DriverTicket(string token, [FromBody] DispatchTicketReq req, CancellationToken ct)
    {
        if (req == null) return BadRequest(Resultado.Mal("No data."));
        req.Token = token; req.IdOrder = null; // driver path uses the token only
        return R(await _repo.CapturarTicketAsync(req, "driver(web)", HttpContext.Ip(), ct));
    }

    // =============================================================
    // Twilio inbound SMS webhook (anonymous). Replies with TwiML so the
    // system "talks back" over SMS and the DB is updated by the reply.
    // =============================================================
    [AllowAnonymous]
    [HttpPost("/api/dispatch/sms")]
    [Consumes("application/x-www-form-urlencoded")]
    public async Task<IActionResult> InboundSms(CancellationToken ct)
    {
        var from = Request.Form["From"].ToString();
        var body = Request.Form["Body"].ToString();
        var result = await _repo.ProcesarSmsEntranteAsync(from, body, BaseUrl(), ct);

        await _repo.RegistrarSmsAsync(result.IdOrder, "in", from, body, Request.Form["MessageSid"].ToString(), "received", ct);
        if (!string.IsNullOrEmpty(result.Reply))
            await _repo.RegistrarSmsAsync(result.IdOrder, "out", from, result.Reply, null, "twiml", ct);

        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Response>"
                + (string.IsNullOrEmpty(result.Reply) ? "" : $"<Message>{Xml(result.Reply)}</Message>")
                + "</Response>";
        return Content(xml, "application/xml", Encoding.UTF8);
    }

    private static string Short(string? s) => string.IsNullOrWhiteSpace(s) ? "-" : (s.Length > 40 ? s[..40] : s);
    private static string Xml(string s) => SecurityElement.Escape(s) ?? "";
}

public class OrderStatusReq { public long IdOrder { get; set; } public string? Status { get; set; } }
public class TicketReviewReq { public long IdTicket { get; set; } public string? Status { get; set; } }
