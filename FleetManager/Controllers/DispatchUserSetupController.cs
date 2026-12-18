using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
namespace FleetManager.Controllers;
[AllowAnonymous][ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class DispatchUserSetupController(DispatchWorkspaceRepository repo):Controller
{
    public record SetupPassword(string Password);
    [HttpGet("/dispatch-user-setup/{token}")]
    public IActionResult Page(string token){Response.Headers["Referrer-Policy"]="no-referrer";return View("~/Views/Dispatch/UserSetup.cshtml",token);}
    [HttpGet("/api/dispatch/user-setup/{token}")]
    public async Task<IActionResult> Info(string token,CancellationToken ct){var info=await repo.DirectorySetupInfo(token,ct);return info==null?BadRequest(new{mensaje="Setup link is invalid, expired, or already used."}):Json(info);}
    [HttpPost("/api/dispatch/user-setup/{token}")][RequestSizeLimit(4096)]
    public async Task<IActionResult> Complete(string token,[FromBody]SetupPassword request,CancellationToken ct){var result=await repo.CompleteDirectorySetup(token,request.Password??"",ct);return result.Ok?Json(result):BadRequest(result);}
}
