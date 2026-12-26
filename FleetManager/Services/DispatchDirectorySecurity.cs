using System.Security.Claims;
using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
namespace FleetManager.Services;
public static class DispatchPermissions
{
    public static long? VendorFleetId(this ClaimsPrincipal user)=>long.TryParse(user.FindFirst("dispatch_vendor_id")?.Value,out var id)&&id>0?id:null;
    public static bool CanManageDispatch(this ClaimsPrincipal user)=>user.VendorFleetId()==null&&(user.IsInRole(IdentidadApp.RolAdmin)||user.HasClaim("dispatch_admin","true"));
    static readonly string[] Money=["rate","rates","price","freight","payable","receivable","margin","driverPay","amount","customerRate","vendorRate","driverRate","materialBuyPrice","materialSellPrice","transPerTon","transPerTrip","materialPerTon","approvedFreight","fuelPct","minimum","increment"];
    public static bool IsRateField(string key)=>key is not ("hideRates" or "allowCustomerRateEdit")&&(Money.Contains(key,StringComparer.OrdinalIgnoreCase)||System.Text.RegularExpressions.Regex.IsMatch(key,"rate|price|amount|freight|payable|receivable|margin|fuel",System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    public static bool ContainsCustomerRates(JsonNode? node)=>node is JsonObject obj?obj.Any(p=>p.Key.StartsWith("customerRate",StringComparison.OrdinalIgnoreCase)||p.Key is "materialSellPrice" or "sellPrice"||ContainsCustomerRates(p.Value)):node is JsonArray rows&&rows.Any(ContainsCustomerRates);
    public static void RemoveRates(JsonNode? node){
        if(node is JsonObject obj)foreach(var pair in obj.ToArray()){if(IsRateField(pair.Key))obj.Remove(pair.Key);else if(pair.Value is JsonValue val&&val.TryGetValue<string>(out var text)&&text.TrimStart().StartsWith("{")){try{var nested=JsonNode.Parse(text);RemoveRates(nested);obj[pair.Key]=nested?.ToJsonString();}catch(System.Text.Json.JsonException){}}else RemoveRates(pair.Value);}
        else if(node is JsonArray rows)foreach(var row in rows)RemoveRates(row);
    }
}
public sealed class DispatchDirectorySecurity(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context,IConfiguration cfg){
        if(context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Authorization.IAllowAnonymous>()!=null){await next(context);return;}
        var legacyFleet=context.GetEndpoint()?.Metadata.GetMetadata<Microsoft.AspNetCore.Mvc.Controllers.ControllerActionDescriptor>()?.ControllerName=="Flota";
        var path=context.Request.Path.Value??"";var dispatch=path.StartsWith("/api/dispatch",StringComparison.OrdinalIgnoreCase)||path.Equals("/dispatch",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/dispatch/",StringComparison.OrdinalIgnoreCase);
        if(!dispatch&&!legacyFleet&&path!="/api/auth/me"||context.User.Identity?.IsAuthenticated!=true){await next(context);return;}
        if(context.User.Usuario() is not {} actor){context.Response.StatusCode=401;return;}
        await using var cn=new NpgsqlConnection(FlotaRepositorioPostgres.ConstruirCadenaConexion(cfg));await cn.OpenAsync(context.RequestAborted);
        await using var read=new NpgsqlCommand("SELECT jsonb_build_object('active',is_active,'admin',is_admin,'dispatch',can_dispatch,'company',COALESCE((to_jsonb(u)->>'company_id')::bigint,1))::text FROM seguridad.app_user u WHERE id_user=@id",cn);read.Parameters.AddWithValue("id",actor.IdUser);
        var raw=await read.ExecuteScalarAsync(context.RequestAborted);if(raw==null){context.Response.StatusCode=401;return;}var account=JsonNode.Parse((string)raw)!.AsObject();
        if(!(bool)account["active"]!){context.Response.StatusCode=401;return;}
        var globalAdmin=(bool)account["admin"]!;long company=(long)account["company"]!;
        if(globalAdmin&&long.TryParse(context.Request.Headers["X-TERVOX-Company"].FirstOrDefault()??context.Request.Cookies["tervox_company"],out var selected)&&selected>0)company=selected;
        await using var installed=new NpgsqlCommand("SELECT to_regclass('dispatch.company') IS NOT NULL",cn);var upgraded=(bool)(await installed.ExecuteScalarAsync())!;
        if(!upgraded){if(dispatch){context.Response.StatusCode=503;await context.Response.WriteAsJsonAsync(new{mensaje="Install db/dispatch_v17_directory.sql before using this version."});return;}await next(context);return;}
        await using(var activeCompany=new NpgsqlCommand("SELECT name FROM dispatch.company WHERE company_id=@c AND status='Active'",cn)){activeCompany.Parameters.AddWithValue("c",company);var companyName=await activeCompany.ExecuteScalarAsync();if(companyName is not string){context.Response.StatusCode=403;return;}var companyIdentity=(ClaimsIdentity)context.User.Identity;foreach(var stale in companyIdentity.FindAll("dispatch_company_name").ToArray())companyIdentity.RemoveClaim(stale);companyIdentity.AddClaim(new("dispatch_company_name",(string)companyName));}
        var identity=(ClaimsIdentity)context.User.Identity;
        foreach(var claim in identity.FindAll("dispatch_company").ToArray())identity.RemoveClaim(claim);identity.AddClaim(new("dispatch_company",company.ToString()));
        if(!globalAdmin)foreach(var claim in identity.FindAll(ClaimTypes.Role).Where(c=>c.Value==IdentidadApp.RolAdmin).ToArray())identity.RemoveClaim(claim);
        await using var profileCmd=new NpgsqlCommand("SELECT detail::jsonb->'after' FROM dispatch.change_log WHERE company_id=@c AND entity='workspace_module_user' AND detail::jsonb->'after'->>'authUserId'=@id ORDER BY id DESC LIMIT 1",cn);profileCmd.Parameters.AddWithValue("c",company);profileCmd.Parameters.AddWithValue("id",actor.IdUser.ToString());
        var profileRaw=await profileCmd.ExecuteScalarAsync();var profile=profileRaw==null?null:JsonNode.Parse(profileRaw.ToString()!)?.AsObject();
        if(profile!=null)identity.AddClaim(new("dispatch_directory_managed","true"));
        foreach(var stale in identity.FindAll("dispatch_vendor_id").Concat(identity.FindAll("dispatch_vendor_name")).ToArray())identity.RemoveClaim(stale);
        if(!globalAdmin&&profile!=null&&DispatchWorkspaceRules.Number(profile,"vendorId") is >0){await DispatchVendorPortalAccess.Handle(context,next,cn,profile,account,company,context.RequestAborted);return;}

        if(legacyFleet&&(company!=1||profile!=null&&(!globalAdmin||DispatchWorkspaceRules.Flag(profile,"hideRates")))){
            if(path=="/"&&(HttpMethods.IsGet(context.Request.Method)||HttpMethods.IsHead(context.Request.Method))){
                context.Response.Redirect(globalAdmin||(bool)account["dispatch"]!?"/dispatch":"/driver");return;
            }
            context.Response.StatusCode=403;await context.Response.WriteAsJsonAsync(new{mensaje="Use the company-scoped Dispatch equipment directory."});return;
        }
        var roles=(profile?["roles"] as JsonArray)?.Select(r=>r!.ToString()).ToArray()??Array.Empty<string>();
        if(profile!=null&&(DispatchWorkspaceRules.Flag(profile,"deleted")||DispatchWorkspaceRules.Text(profile,"status")=="Inactive")&&dispatch){context.Response.StatusCode=403;return;}
        foreach(var stale in identity.FindAll("dispatch_admin").Concat(identity.FindAll("dispatch_hide_rates")).ToArray())identity.RemoveClaim(stale);
        foreach(var stale in identity.FindAll("perm").Where(c=>c.Value=="dispatch").ToArray())identity.RemoveClaim(stale);
        if(roles.Contains("Company Admin"))identity.AddClaim(new("dispatch_admin","true"));
        var hide=profile!=null&&DispatchWorkspaceRules.Flag(profile,"hideRates");if(hide)identity.AddClaim(new("dispatch_hide_rates","true"));
        if((bool)account["dispatch"]!&&!identity.HasClaim("perm","dispatch"))identity.AddClaim(new("perm","dispatch"));
        if(dispatch&&!globalAdmin&&profile!=null&&!context.User.CanManageDispatch()&&context.Request.Method!="GET"&&context.Request.Method!="HEAD"){
            var relative=path.Replace("/api/dispatch/workspace/","",StringComparison.OrdinalIgnoreCase);
            var management=path.Equals("/api/dispatch/driver",StringComparison.OrdinalIgnoreCase)||path.StartsWith("/api/dispatch/driver/delete",StringComparison.OrdinalIgnoreCase)||new[]{"module-users","accounts","equipment","configuration","company-settings","companies","connections","sites/refresh","directory/import","fleet-drivers"}.Any(p=>relative.StartsWith(p,StringComparison.OrdinalIgnoreCase));
            if(management||roles.All(r=>r is "Reporting" or "Driver" or "Payroll Driver")||roles.Contains("Biller")&&!roles.Any(r=>r is "Dispatcher" or "Foreman")&&!relative.Contains("review")&&!relative.Contains("approve")&&!relative.StartsWith("message")){context.Response.StatusCode=403;await context.Response.WriteAsJsonAsync(new{mensaje="Your role cannot perform this action."});return;}
        }
        var vendorRestricted=false;
        if(!context.User.CanManageDispatch()&&profile!=null&&DispatchWorkspaceRules.Number(profile,"vendorId") is {} vendorId){
            await using var vendor=new NpgsqlCommand("SELECT detail::jsonb->'after' FROM dispatch.change_log WHERE company_id=@c AND entity='workspace_account' AND entity_id=@id ORDER BY id DESC LIMIT 1",cn);vendor.Parameters.AddWithValue("c",company);vendor.Parameters.AddWithValue("id",(long)vendorId);
            var vendorRaw=await vendor.ExecuteScalarAsync(context.RequestAborted);var data=vendorRaw==null?null:JsonNode.Parse(vendorRaw.ToString()!)?.AsObject();
            vendorRestricted=data==null||DispatchWorkspaceRules.Flag(data,"deleted")||DispatchWorkspaceRules.Text(data,"status")=="Inactive"||!DispatchWorkspaceRules.Flag(data,"allowCustomerRateEdit");
        }
        if((hide||vendorRestricted)&&context.Request.Method is "POST" or "PUT" or "PATCH"){
            context.Request.EnableBuffering();var body=await new StreamReader(context.Request.Body,leaveOpen:true).ReadToEndAsync(context.RequestAborted);context.Request.Body.Position=0;
            if(!string.IsNullOrWhiteSpace(body)&&context.Request.ContentType?.Contains("json")==true){
                JsonNode? json;try{json=JsonNode.Parse(body);}catch(System.Text.Json.JsonException){context.Response.StatusCode=400;return;}
                var copy=json?.DeepClone();DispatchPermissions.RemoveRates(copy);
                if(hide&&!JsonNode.DeepEquals(json,copy)||vendorRestricted&&DispatchPermissions.ContainsCustomerRates(json)){context.Response.StatusCode=403;await context.Response.WriteAsJsonAsync(new{mensaje="Your permissions do not allow these rate changes."});return;}
            }
        }
        if(hide&&path.StartsWith("/api/dispatch",StringComparison.OrdinalIgnoreCase)&&new[]{"export","excel","rate-card","rate-fuel","reports","digest","billing"}.Any(p=>path.Contains(p,StringComparison.OrdinalIgnoreCase))){context.Response.StatusCode=403;await context.Response.WriteAsJsonAsync(new{mensaje="Rates and financial exports are hidden for this user."});return;}
        if(!hide||!path.StartsWith("/api/dispatch",StringComparison.OrdinalIgnoreCase)||path.EndsWith("/stream",StringComparison.OrdinalIgnoreCase)){await next(context);return;}
        var original=context.Response.Body;await using var buffer=new MemoryStream();context.Response.Body=buffer;
        try{await next(context);buffer.Position=0;if(context.Response.ContentType?.Contains("json",StringComparison.OrdinalIgnoreCase)==true){var json=await JsonNode.ParseAsync(buffer);DispatchPermissions.RemoveRates(json);var bytes=System.Text.Encoding.UTF8.GetBytes(json?.ToJsonString()??"null");context.Response.ContentLength=bytes.Length;await original.WriteAsync(bytes);}else await buffer.CopyToAsync(original);}finally{context.Response.Body=original;}
    }
}
