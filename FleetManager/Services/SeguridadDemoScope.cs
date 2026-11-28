using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Filters;
namespace FleetManager.Services;
public static class SeguridadDataSource {
 public const string Schema="seguridad_demo";
 public const string CookieName="FleetAuthDemo";
 public const string ModuleAdminRole="MaterialIQAdmin";
 public static async Task ValidatePrincipal(Microsoft.AspNetCore.Authentication.Cookies.CookieValidatePrincipalContext ctx){
  if(ctx.Principal?.HasClaim("auth_source",Schema)!=true){
   ctx.RejectPrincipal();
   await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignOutAsync(ctx.HttpContext,Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme);
  }
 }
}
/// <summary>Demo identities can access MaterialIQ and their own session endpoints only.</summary>
public sealed class SeguridadDemoScope:IAsyncAuthorizationFilter {
 public Task OnAuthorizationAsync(AuthorizationFilterContext context){
  var user=context.HttpContext.User;
  if(user.Identity?.IsAuthenticated==true&&user.HasClaim("auth_source",SeguridadDataSource.Schema)){
   var type=(context.ActionDescriptor as ControllerActionDescriptor)?.ControllerTypeInfo.Name;
   if(type is not ("MaterialIqController" or "MaterialIqModelController" or "CuentaController"))
    context.Result=context.HttpContext.Request.Path=="/"?new RedirectResult("/materialiq"):new ForbidResult();
  }
  return Task.CompletedTask;
 }
}
