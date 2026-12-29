using System.Text.Json.Nodes;
using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
namespace FleetManager.Controllers;

[AllowAnonymous][ApiController][Route("api/dispatch/workspace/driver-device")]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public class DispatchDriverDevicesController(DispatchWorkspaceRepository repo,ILogger<DispatchDriverDevicesController>? logger=null):Controller
{
    [HttpPost("otp/request")][RequestSizeLimit(1024)]
    public async Task<IActionResult> RequestOtp(DriverOtpRequest req,[FromServices]IServicioSms sms,[FromServices]IConfiguration cfg,CancellationToken ct)
    {
        var result=await repo.RequestDriverOtp(req.Phone,HttpContext.Ip(),sms,cfg["DRIVER_OTP_PEPPER"]??"",ct);
        return result.Error==null?Ok(new{challenge=result.Challenge,expiresInSeconds=300,message="If the phone belongs to an active driver, a sign-in code will arrive by SMS."}):BadRequest(new{mensaje=result.Error});
    }
    [HttpPost("otp/verify")][RequestSizeLimit(1024)]
    public async Task<IActionResult> VerifyOtp(DriverOtpVerify req,[FromServices]IConfiguration cfg,CancellationToken ct)
    {
        var token=await repo.VerifyDriverOtp(req,cfg["DRIVER_OTP_PEPPER"]??"",ct);
        return token==null?Unauthorized(new{mensaje="The code is invalid, expired or has too many attempts."}):Ok(new{pairingToken=token});
    }
    [HttpGet("/dispatch-driver-connect/{token}")]
    public IActionResult PairingHelp(string token)=>View("~/Views/Dispatch/DriverPairing.cshtml");
    string Credential()=>Request.Headers.Authorization.ToString() is var h&&h.StartsWith("Bearer ",StringComparison.Ordinal)?h[7..]:"";
    [HttpPost("pair")][RequestSizeLimit(1024)][EnableRateLimiting("driver-pairing")]
    public async Task<IActionResult> Pair(DriverPairExchange req,CancellationToken ct)
    {
        try{var result=await repo.ExchangeDriverPairing(req,ct);return result==null?Unauthorized(new{mensaje="The activation code is invalid, expired, replaced by a newer code, or already used. Ask Dispatch for a new code."}):Ok(result);}
        catch(DispatchSchemaUpgradeRequiredException e){logger?.LogWarning("Driver activation upgrade unavailable. Reference {Reference}",HttpContext.TraceIdentifier);return StatusCode(503,new{mensaje=e.Message,reference=HttpContext.TraceIdentifier});}
        catch(Exception e)when(e is not OperationCanceledException){logger?.LogError("Driver activation failed. Type {Type}; reference {Reference}",e.GetType().Name,HttpContext.TraceIdentifier);return StatusCode(503,new{mensaje="The activation service is temporarily unavailable. This does not mean your code expired. Retry or contact Dispatch.",reference=HttpContext.TraceIdentifier});}
    }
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
