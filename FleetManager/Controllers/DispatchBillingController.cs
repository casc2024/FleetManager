using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace FleetManager.Controllers;

[ApiController][Authorize(Policy="Dispatch")][Route("api/dispatch/workspace/billing")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class DispatchBillingController(StripeBillingService billing,ILogger<DispatchBillingController> logger):ControllerBase
{
    async Task<IActionResult> Admin(Func<Task<object>> work){
        if(!User.IsInRole(IdentidadApp.RolAdmin)||User.Usuario()?.CompanyId!=1)return StatusCode(403,new{mensaje="Only company administrators can manage service billing."});
        try{return Ok(await work());}catch(Exception e)when(e is not OperationCanceledException){logger.LogWarning("Billing request unavailable. Type {Type}; reference {Reference}",e.GetType().Name,HttpContext.TraceIdentifier);return StatusCode(503,new{mensaje=e is BillingUnavailableException?e.Message:"Billing is temporarily unavailable. Your subscription has not been confirmed. Retry shortly.",reference=HttpContext.TraceIdentifier});}
    }
    [HttpGet]public Task<IActionResult> Status(CancellationToken ct)=>Admin(async()=>await billing.Status(ct));
    [HttpPost("sync")][Consumes("application/json")]public Task<IActionResult> Sync(CancellationToken ct)=>Admin(async()=>await billing.Sync(User.Usuario()!.Username,ct));
    [HttpPost("checkout")][Consumes("application/json")]public Task<IActionResult> Checkout(CancellationToken ct)=>Admin(async()=>await billing.Checkout(User.Usuario()!.Username,ct));
    [HttpPost("portal")][Consumes("application/json")]public Task<IActionResult> Portal(CancellationToken ct)=>Admin(async()=>await billing.Portal(User.Usuario()!.Username,ct));
    [HttpPost("cancel")][Consumes("application/json")]public Task<IActionResult> Cancel(CancellationToken ct)=>Admin(async()=>await billing.CancelPortal(User.Usuario()!.Username,ct));
    [AllowAnonymous][HttpPost("webhook")][RequestSizeLimit(262144)]
    public async Task<IActionResult> Webhook(CancellationToken ct){
        try{using var bytes=new MemoryStream();await Request.Body.CopyToAsync(bytes,ct);if(bytes.Length>262144)return BadRequest();await billing.Webhook(bytes.ToArray(),Request.Headers["Stripe-Signature"].ToString(),ct);return Ok(new{received=true});}
        catch(UnauthorizedAccessException){return BadRequest(new{mensaje="Invalid webhook signature."});}
        catch(System.Text.Json.JsonException){return BadRequest(new{mensaje="Invalid event."});}
        catch(Exception e)when(e is not OperationCanceledException){logger.LogWarning("Stripe webhook retry required. Type {Type}; reference {Reference}",e.GetType().Name,HttpContext.TraceIdentifier);return StatusCode(503,new{mensaje="Event processing temporarily unavailable."});}
    }
}
