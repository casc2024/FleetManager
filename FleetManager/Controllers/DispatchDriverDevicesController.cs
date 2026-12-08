using System.Text.Json.Nodes;
using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace FleetManager.Controllers;

[AllowAnonymous][ApiController][Route("api/dispatch/workspace/driver-device")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public class DispatchDriverDevicesController(DispatchWorkspaceRepository repo):Controller
{
    [HttpGet("/dispatch-driver-connect/{token}")]
    public IActionResult PairingHelp(string token)=>View("~/Views/Dispatch/DriverPairing.cshtml");
    string Credential()=>Request.Headers.Authorization.ToString() is var h&&h.StartsWith("Bearer ",StringComparison.Ordinal)?h[7..]:"";
    [HttpPost("pair")][RequestSizeLimit(1024)]
    public async Task<IActionResult> Pair(DriverPairExchange req,CancellationToken ct)
    { var result=await repo.ExchangeDriverPairing(req,ct);return result==null?Unauthorized(new{mensaje="El enlace de vinculación venció o ya fue utilizado."}):Ok(result); }
    [HttpGet("jobs")]
    public async Task<IActionResult> Jobs([FromQuery]long after,CancellationToken ct)
    { var result=await repo.DriverDeviceJobs(Credential(),after,ct);return result==null?Unauthorized():Ok(result); }
    [HttpPost("push")][RequestSizeLimit(8192)]
    public async Task<IActionResult> Push(DriverDevicePush req,CancellationToken ct)
    { return await repo.RegisterDriverDevicePush(Credential(),req.RegistrationToken,ct)?Ok(new{ok=true}):Unauthorized(); }
    [HttpPost("push/disable")]
    public async Task<IActionResult> Disable(CancellationToken ct)
    { return await repo.RegisterDriverDevicePush(Credential(),null,ct)?Ok(new{ok=true}):Unauthorized(); }
    [HttpPost("revoke")]
    public async Task<IActionResult> Revoke(CancellationToken ct)
    { return await repo.RevokeDriverDevice(Credential(),ct)?Ok(new{ok=true}):Unauthorized(); }
}
