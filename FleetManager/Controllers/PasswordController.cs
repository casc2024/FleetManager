using FleetManager.Services;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace FleetManager.Controllers;

[Authorize][ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class PasswordController(ISeguridadRepositorio repo,IServicioCorreo mail,ILogger<PasswordController> log):Controller
{
    public record ChangeRequest(string? CurrentPassword,string? NewPassword,string? ConfirmPassword);
    [HttpGet("/api/auth/password-token")]
    public IActionResult Token([FromServices]IAntiforgery antiforgery)=>Json(new{token=antiforgery.GetAndStoreTokens(HttpContext).RequestToken});

    [HttpPost("/api/auth/change-password")][ValidateAntiForgeryToken][EnableRateLimiting("password-change")][RequestSizeLimit(8192)]
    public async Task<IActionResult> Change([FromBody]ChangeRequest request,CancellationToken ct)
    {
        if(User.Usuario() is not {} actor)return Unauthorized();
        var result=await repo.CambiarContrasenaAsync(actor.IdUser,request.CurrentPassword??"",request.NewPassword??"",request.ConfirmPassword??"",HttpContext.Ip(),ct);
        if(!result.Ok)return BadRequest(new{message=result.Error});
        var accepted=false;
        try{
            if(!string.IsNullOrWhiteSpace(result.Email)&&!result.Email.EndsWith(".invalid",StringComparison.OrdinalIgnoreCase)){
                var message=PasswordChangedEmail.Create(result.Name??actor.Name,DateTimeOffset.UtcNow);
                accepted=(await mail.EnviarAsync([result.Email],[],[],message.Subject,message.Html,message.Text,ct)).ok;
            }
        }catch(Exception ex){log.LogWarning("Password-change notification failed: {Type}",ex.GetType().Name);}
        return Json(new{message="Your password was updated successfully.",emailAccepted=accepted,warning=accepted?null:"Your password was updated, but the confirmation email could not be sent. Contact TERVOX support."});
    }
}
