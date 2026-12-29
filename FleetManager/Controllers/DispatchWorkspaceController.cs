using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using FleetManager.Models;
using FleetManager.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace FleetManager.Controllers;

[Authorize(Policy="Dispatch")]
[ApiController]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
[Route("api/dispatch/workspace")]
public partial class DispatchWorkspaceController(DispatchWorkspaceRepository repo,IServicioSms sms,IServicioCorreo email,IWebHostEnvironment env,ILogger<DispatchWorkspaceController> logger):Controller
{
    string U()=>User.Usuario()?.Username??"unknown";
    async Task<IActionResult> Run(Func<Task<object?>> action)
    {
        try{var value=await action();return value is Resultado r&&!r.Ok?BadRequest(r):Json(value);}
        catch(DispatchSchemaUpgradeRequiredException e){logger.LogWarning("Order planning upgrade unavailable. Reference {Reference}; cause {Cause}",HttpContext.TraceIdentifier,e.InnerException is PostgresException pg?pg.SqlState:e.GetType().Name);return StatusCode(503,new{mensaje=e.Message,reference=HttpContext.TraceIdentifier});}
        catch(PostgresException e) when(e.SqlState is "42P01" or "42703"){return StatusCode(503,new{mensaje="Dispatch upgrade is not installed. Run db/dispatch_v45.sql, db/dispatch_v47.sql, db/dispatch_driver_profiles.sql, db/dispatch_mobile_notifications.sql, db/dispatch_assignment_notifications.sql and finally db/dispatch_business_rules_v1.sql after db/dispatch_esquema.sql, then db/dispatch_v17_directory.sql and db/dispatch_vendor_fleet_v18.sql."});}
        catch(PostgresException e) when(e.SqlState=="23505"&&e.ConstraintName=="job_id_order_id_driver_key"){return StatusCode(503,new{mensaje="The Dispatch assignment upgrade is required to reassign drivers with closed jobs. Apply db/dispatch_job_active_assignment_v19.sql."});}
        catch(PostgresException e) when(e.SqlState is "23505" or "40001"){return Conflict(new{mensaje="Another user changed this record. Refresh and try again."});}
        catch(PostgresException e) when(e.SqlState is "22001" or "22003" or "23514"){return BadRequest(new{mensaje="One or more values are outside the allowed range."});}
        catch(Exception e)when(e is not OperationCanceledException){logger.LogError("Dispatch request failed. Reference {Reference}; type {Type}; SQL state {State}",HttpContext.TraceIdentifier,e.GetType().Name,(e as PostgresException)?.SqlState);return StatusCode(500,new{mensaje="Dispatch could not complete this request. Reference: "+HttpContext.TraceIdentifier,reference=HttpContext.TraceIdentifier});}
    }
    [HttpGet("dispatch-companies")] public Task<IActionResult> DispatchCompanies(CancellationToken ct)=>Run(async()=>await repo.DispatchCompanies(ct));
    [HttpPost("job/{id:long}/assign-company")] public Task<IActionResult> AssignCompany(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>{
        var company=DispatchWorkspaceRules.Number(req.Data,"companyId");
        if(req.Data.Count!=1||company is not >0||company>long.MaxValue||company!=decimal.Truncate(company.Value))return Resultado.Mal("Select a valid company.");
        return await repo.AssignCompanyJob(id,(long)company.Value,req.Revision,U(),HttpContext.Ip(),ct);
    });
    [HttpPost("job/{id:long}/recall-company")] public Task<IActionResult> RecallCompany(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.RecallCompanyJob(id,req.Revision,U(),HttpContext.Ip(),ct));
    [HttpPost("order/{id:long}/vendor-planning")] public Task<IActionResult> VendorPlanning(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.VendorPlanning(id,req,U(),HttpContext.Ip(),ct));
    [HttpGet("state")] public Task<IActionResult> State(CancellationToken ct)=>Run(async()=>await repo.State(ct));
    [HttpPost("job/{orderId:long}/assign")] public Task<IActionResult> AssignDriver(long orderId,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.SaveJob(orderId,req,U(),HttpContext.Ip(),ct));
    [HttpPost("order/{id:long}/cancel")] public Task<IActionResult> CancelOrder(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.CancelOrder(id,req.Revision,U(),HttpContext.Ip(),ct));
    [HttpPost("job/{id:long}/transition")] public Task<IActionResult> TransitionJob(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.TransitionJob(id,req,U(),HttpContext.Ip(),ct));
    [HttpPost("job/{id:long}/equipment")] public Task<IActionResult> JobEquipment(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.SaveJobEquipment(id,req,U(),HttpContext.Ip(),ct));
    [HttpPost("job/{id:long}/planned-load")] public Task<IActionResult> AddPlannedLoad(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.AddPlannedLoad(id,req,U(),HttpContext.Ip(),ct));
    [HttpPost("job/{id:long}/planned-load-count")] public Task<IActionResult> SetPlannedLoads(long id,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.SetPlannedLoads(id,req,U(),HttpContext.Ip(),ct));
    [HttpPost("jobs/send")] public Task<IActionResult> SendJobs([FromBody]WorkspaceBulkJobs req,CancellationToken ct)=>Run(async()=>await repo.SendJobs(req,U(),HttpContext.Ip(),ct));
    [HttpPost("drivers/{driver:long}/pairing")] public Task<IActionResult> PairDriver(long driver,CancellationToken ct)=>Run(async()=>await repo.CreateDriverPairing(driver,U(),ct));
    [HttpGet("notifications")] public Task<IActionResult> Notifications(CancellationToken ct)=>Run(async()=>await repo.WebNotifications(U(),User.CanManageDispatch(),ct));
    [HttpPost("notifications/{id:long}/read")] public Task<IActionResult> ReadNotification(long id,CancellationToken ct)=>Run(async()=>await repo.ReadWebNotification(id,U(),User.CanManageDispatch(),ct));
    [HttpGet("company-settings")]public Task<IActionResult> CompanySettings(CancellationToken ct)=>Run(async()=>await repo.CompanySettings(ct));
    [HttpGet("module-users")]public Task<IActionResult> ModuleUsers(CancellationToken ct)=>Run(async()=>await repo.ModuleUsers(ct));
    [HttpGet("accounts")]public Task<IActionResult> Accounts(CancellationToken ct)=>Run(async()=>await repo.Accounts(ct));
    [HttpGet("material-types")]public Task<IActionResult> MaterialTypes(CancellationToken ct)=>Run(async()=>await repo.MaterialTypes(ct));
    [HttpPost("material-types")]public Task<IActionResult> SaveMaterialType([FromBody]WorkspaceCommand request,CancellationToken ct){
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage material types."}));
        return Run(async()=>await repo.SaveMaterialType(request,U(),HttpContext.Ip(),ct));
    }
    [HttpGet("materials")]public Task<IActionResult> Materials(CancellationToken ct)=>Run(async()=>await repo.Materials(ct));
    [HttpGet("equipment-types")]public Task<IActionResult> EquipmentTypes(CancellationToken ct)=>Run(async()=>await repo.EquipmentTypes(ct));
    [HttpPost("equipment-types")]public Task<IActionResult> SaveEquipmentType([FromBody]WorkspaceCommand request,CancellationToken ct){
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage equipment types."}));
        return Run(async()=>await repo.SaveEquipmentType(request,U(),HttpContext.Ip(),ct));
    }
    [HttpGet("equipment")]public Task<IActionResult> Equipment(CancellationToken ct)=>Run(async()=>await repo.Equipment(ct));
    [HttpGet("configuration")]public Task<IActionResult> Configuration(CancellationToken ct)=>Run(async()=>await repo.Configuration(ct));
    [HttpPost("configuration")]public Task<IActionResult> SaveConfiguration([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can update Dispatch configuration."}));return Run(async()=>await repo.SaveConfiguration(request,U(),HttpContext.Ip(),ct));
    }
    [HttpGet("sites")]public Task<IActionResult> Sites(CancellationToken ct)=>Run(async()=>await repo.Sites(ct));
    [HttpPost("sites/refresh")]public Task<IActionResult> RefreshSites(CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can refresh the site registry."}));return Run(async()=>await repo.RefreshSites(U(),HttpContext.Ip(),ct));
    }
    [HttpGet("rate-cards"),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]public Task<IActionResult> RateCards(CancellationToken ct)=>Run(async()=>await repo.RateCards(ct));
    [HttpPost("rate-cards")]public Task<IActionResult> SaveRateCard([FromBody]DispatchRateCardCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage rate cards."}));return Run(async()=>await repo.SaveRateCard(request,U(),HttpContext.Ip(),ct));
    }
    [HttpPost("rate-fuel")]public Task<IActionResult> SaveRateFuel([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage the fuel surcharge."}));return Run(async()=>await repo.SaveRateFuel(request,U(),HttpContext.Ip(),ct));
    }
    [HttpPost("equipment")]public Task<IActionResult> SaveEquipment([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch()&&User.VendorFleetId()==null)return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage Dispatch equipment."}));
        return Run(async()=>await repo.SaveEquipment(request,U(),HttpContext.Ip(),ct));
    }
    [HttpPost("materials")]public Task<IActionResult> SaveMaterial([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage the Dispatch material catalog."}));
        return Run(async()=>await repo.SaveMaterial(request,U(),HttpContext.Ip(),ct));
    }
    [HttpPost("accounts")]public Task<IActionResult> SaveAccount([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage Dispatch accounts."}));
        return Run(async()=>{
            bool mail=DispatchWorkspaceRules.Flag(request.Data,"emailInvite"),text=DispatchWorkspaceRules.Flag(request.Data,"smsInvite");
            if(mail&&!email.Configurado||text&&!sms.Configurado)return Resultado.Mal("The selected invitation channel is not configured. Choose None or configure the provider.");
            var result=await repo.SaveAccount(request,U(),HttpContext.Ip(),ct);if(!result.Ok||!mail&&!text)return result;
            var details=System.Text.Json.JsonSerializer.SerializeToNode(result.Datos)!.AsObject();var failures=new List<string>();
            var message="You are invited to coordinate account "+DispatchWorkspaceRules.Text(request.Data,"name")+" in TERVOX. Contact the company administrator for your individual sign-in or company connection approval. This invitation does not grant account access.";
            try{if(mail){var sent=await email.EnviarAsync([DispatchWorkspaceRules.Text(request.Data,"email")],[],[],"TERVOX account invitation","<p>"+System.Net.WebUtility.HtmlEncode(message)+"</p>",message,ct);if(!sent.ok)failures.Add(sent.error??"Email invitation could not be delivered.");}if(text){var sent=await sms.EnviarAsync(DispatchWorkspaceRules.Text(request.Data,"phone"),message,ct);if(!sent.Ok)failures.Add("SMS invitation could not be delivered.");}}catch(Exception e)when(e is not OperationCanceledException){failures.Add("Account saved, but the invitation provider could not be reached.");}
            details["deliveryErrors"]=new JsonArray(failures.Select(x=>(JsonNode?)JsonValue.Create(x)).ToArray());
            await repo.RecordDirectoryInvitation((long)details["id"]!,failures.Count==0,U(),HttpContext.Ip(),ct);
            return Resultado.Bien("Account saved. Invitation delivery recorded.",details);
        });
    }
    [HttpDelete("accounts/{id:long}")]public Task<IActionResult> RemoveAccount(long id,[FromQuery]int revision,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage Dispatch accounts."}));
        return Run(async()=>await repo.RemoveAccount(id,revision,U(),HttpContext.Ip(),ct));
    }
    string? DirectoryBaseUrl(){var cfg=HttpContext.RequestServices.GetRequiredService<IConfiguration>();var value=(cfg["PUBLIC_BASE_URL"]??cfg["Stripe:PublicBaseUrl"]??Environment.GetEnvironmentVariable("STRIPE_PUBLIC_BASE_URL"))?.TrimEnd('/');if(Uri.TryCreate(value,UriKind.Absolute,out var url)&&url.Scheme=="https"&&url.UserInfo==""&&url.AbsolutePath=="/"&&url.Query==""&&url.Fragment=="")return value;if(Request.Host.Host is "localhost" or "127.0.0.1")return $"{Request.Scheme}://{Request.Host}";return null;}
    [HttpPost("module-users")]public Task<IActionResult> SaveModuleUser([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage the Dispatch directory."}));
        return Run(async()=>{
            if(request.Id is null or 0){request.Data["inviteEmail"]=true;request.Data["noInvite"]=false;}
            if(DispatchWorkspaceRules.Flag(request.Data,"inviteEmail")&&!email.Configurado)return Resultado.Mal(email.ErrorConfiguracion??"Email invitations are not configured on this server.");
            if(DispatchWorkspaceRules.Flag(request.Data,"inviteSms")&&!sms.Configurado)return Resultado.Mal("SMS invitations are not configured. Choose Do not send an invitation or configure SMS first.");
            var requiresSetup=request.Id is null or 0||DispatchWorkspaceRules.Flag(request.Data,"inviteEmail")||DispatchWorkspaceRules.Flag(request.Data,"inviteSms")||DispatchWorkspaceRules.Flag(request.Data,"resetAccess");
            if(!requiresSetup){var existing=(await repo.ModuleUsers(ct)).OfType<JsonObject>().SingleOrDefault(u=>DispatchWorkspaceRules.Number(u,"id")==request.Id);requiresSetup=existing!=null&&DispatchWorkspaceRules.Number(existing,"authUserId")==null;}
            var origin=DirectoryBaseUrl();if(origin==null&&requiresSetup)return Resultado.Mal("Configure PUBLIC_BASE_URL with the HTTPS application address before creating user setup links.");
            var result=await repo.SaveModuleUser(request,U(),HttpContext.Ip(),ct);if(!result.Ok)return result;
            var details=System.Text.Json.JsonSerializer.SerializeToNode(result.Datos)!.AsObject();var token=details["setupToken"]?.ToString();details.Remove("setupToken");
            if(!string.IsNullOrEmpty(token)&&origin!=null){
                var link=$"{origin}/dispatch-user-setup/{token}";details["setupUrl"]=link;
                var failures=new List<string>();
                try{if(DispatchWorkspaceRules.Flag(request.Data,"inviteEmail")){var invitation=DispatchUserInvitation.Create(origin,link,DispatchWorkspaceRules.Text(request.Data,"firstName")+" "+DispatchWorkspaceRules.Text(request.Data,"lastName"),details["username"]?.ToString()??"");var sent=await email.EnviarAsync([DispatchWorkspaceRules.Text(request.Data,"email")],[],[],invitation.Subject,invitation.Html,invitation.Text,ct);details["emailAccepted"]=sent.ok;if(!sent.ok)failures.Add(sent.error??"Email invitation could not be delivered.");}
                if(DispatchWorkspaceRules.Flag(request.Data,"inviteSms")){var sent=await sms.EnviarAsync(DispatchWorkspaceRules.Text(request.Data,"phone"),"Set your individual TERVOX password (48 hours): "+link,ct);if(!sent.Ok)failures.Add("SMS invitation could not be delivered.");}}catch(Exception e)when(e is not OperationCanceledException){failures.Add("User saved, but the invitation provider could not be reached. Share the setup link securely.");}
                details["deliveryErrors"]=new JsonArray(failures.Select(x=>(JsonNode?)JsonValue.Create(x)).ToArray());
            }
            return Resultado.Bien("User and individual sign-in account saved.",details);
        });
    }
    [HttpPost("fleet-drivers/{id:long}/delete")]public Task<IActionResult> RemoveFleetDriver(long id,[FromBody]WorkspaceDriverRemoval request,CancellationToken ct){
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can delete drivers."}));
        return Run(async()=>await repo.RemoveFleetDriver(id,request.Revision,U(),HttpContext.Ip(),ct,request.CancelOpenJobs,request.Jobs));
    }
    [HttpGet("fleet-drivers")] public Task<IActionResult> FleetDrivers(CancellationToken ct)=>Run(async()=>await repo.FleetDrivers(ct));
    [HttpPost("fleet-drivers")] public Task<IActionResult> SaveFleetDriver([FromBody]WorkspaceCommand req,CancellationToken ct){
        if(!User.CanManageDispatch()&&User.VendorFleetId()==null)return Task.FromResult<IActionResult>(StatusCode(403));
        return Run(async()=>{
            var result=await repo.SaveFleetDriver(req,U(),HttpContext.Ip(),ct);if(!result.Ok)return result;
            var id=System.Text.Json.JsonSerializer.SerializeToNode(result.Datos)!["id"]!.GetValue<long>();var failures=new List<string>();
            var contacts=(await repo.FleetDrivers(ct)).OfType<JsonObject>().Single(d=>DispatchWorkspaceRules.Number(d,"id")==id);
            if(DispatchWorkspaceRules.Flag(req.Data,"inviteEmail")||DispatchWorkspaceRules.Flag(req.Data,"inviteSms")){
                var pairing=await repo.CreateDriverPairing(id,U(),ct);var code=pairing.Ok?System.Text.Json.JsonSerializer.SerializeToNode(pairing.Datos)!["pairingToken"]!.ToString():null;
                var body="Your TERVOX Driver activation code is "+code+". It expires in 15 minutes. Open "+Request.Scheme+"://"+Request.Host+"/driver to activate your device.";
                foreach(var channel in new[]{"Email","SMS"})if(DispatchWorkspaceRules.Flag(req.Data,channel=="Email"?"inviteEmail":"inviteSms")){
                    var accepted=false;string? error=null;
                    try{if(code==null)error="Driver activation could not be created.";else if(channel=="Email"){var sent=await email.EnviarAsync([DispatchWorkspaceRules.Text(contacts,"email")],[],[],"Your TERVOX Driver invitation","<p>"+System.Net.WebUtility.HtmlEncode(body)+"</p>",body,ct);accepted=sent.ok;error=sent.error;}else{var sent=await sms.EnviarAsync(DispatchWorkspaceRules.Text(contacts,"phone"),body,ct);accepted=sent.Ok;error=sent.Error;}}catch(Exception e)when(e is not OperationCanceledException){error="Invitation provider could not be reached.";}
                    if(!accepted)failures.Add(channel+": "+(error??"Provider did not accept the invitation."));await repo.RecordFleetInvitation(id,channel,accepted,error,U(),ct);
                }
            }
            return Resultado.Bien(failures.Count==0?"Driver saved.":"Driver saved, but an invitation failed.",new{id,deliveryErrors=failures});
        });
    }
    [HttpGet("email-status")] public IActionResult EmailStatus(){if(!User.CanManageDispatch())return StatusCode(403);return Json(new{configured=email.Configurado,provider=email.Proveedor,sender=email.Remitente,error=email.ErrorConfiguracion,deliveryVerified=false,hint=email.Proveedor.StartsWith("SMTP",StringComparison.OrdinalIgnoreCase)?"SMTP on Railway requires Pro or higher. This status validates configuration only; it does not confirm inbox delivery.":"Use a verified sender domain. Provider acceptance does not confirm inbox delivery."});}
    [HttpDelete("module-users/{id:long}")]public Task<IActionResult> RemoveModuleUser(long id,[FromQuery]int revision,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can manage the Dispatch directory."}));
        return Run(async()=>await repo.RemoveModuleUser(id,revision,U(),HttpContext.Ip(),ct));
    }
    [HttpPost("company-settings")]public Task<IActionResult> SaveCompanySettings([FromBody]WorkspaceCommand request,CancellationToken ct)
    {
        if(!User.CanManageDispatch())return Task.FromResult<IActionResult>(StatusCode(403,new{mensaje="Only company administrators can update company settings."}));
        return Run(async()=>await repo.SaveCompanySettings(request,U(),HttpContext.Ip(),ct));
    }
    [HttpGet("config")]public async Task<IActionResult> Config([FromServices]IConfiguration config,CancellationToken ct){var defaults=await repo.Configuration(ct);return Json(new{smsConfigured=sms.Configurado,emailConfigured=email.Configurado,geofenceDefaultDelaySeconds=(int?)DispatchWorkspaceRules.Number(defaults,"exitDelay")??300,defaultCircleRadius=(int?)DispatchWorkspaceRules.Number(defaults,"radius")??150,autoCreateGeofence=DispatchWorkspaceRules.Flag(defaults,"autoFence"),publicBaseUrl=(config["PUBLIC_BASE_URL"]??$"{Request.Scheme}://{Request.Host}").TrimEnd('/')});}
    [HttpPost("project")][RequestSizeLimit(32*1024*1024)] public Task<IActionResult> Project([FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.SaveProject(req,U(),HttpContext.Ip(),ct));
    [HttpGet("project/{project:long}/attachments")]public Task<IActionResult> ProjectAttachments(long project,CancellationToken ct)=>Run(async()=>await repo.ProjectAttachments(project,ct));
    [HttpGet("project/{project:long}/attachments/{id:long}")]public async Task<IActionResult> ProjectAttachment(long project,long id,CancellationToken ct)
    {
        var file=await repo.ProjectAttachment(project,id,ct);if(file==null)return NotFound();
        Response.Headers.CacheControl="no-store";Response.Headers["X-Content-Type-Options"]="nosniff";
        return File(file.Value.Bytes,"application/octet-stream",file.Value.Name);
    }
    [HttpDelete("project/{id:long}")]public Task<IActionResult> Delete(long id,CancellationToken ct)=>Run(async()=>await repo.DeleteProject(id,U(),HttpContext.Ip(),ct));
    [HttpPost("order")]public Task<IActionResult> Order([FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.SaveOrder(req,U(),HttpContext.Ip(),ct,User.Usuario()?.Name,User.Usuario()?.IdUser));
    [HttpPost("job/{order:long}")]public Task<IActionResult> Job(long order,[FromBody]WorkspaceCommand req,CancellationToken ct)=>Run(async()=>await repo.SaveJob(order,req,U(),HttpContext.Ip(),ct));
    [HttpPost("review")]public Task<IActionResult> Review([FromBody]WorkspaceReview req,CancellationToken ct)=>Run(async()=>await repo.Review(req,U(),HttpContext.Ip(),ct,User.Usuario()?.Name));
    [HttpPost("ticket/{id:long}/review")]public Task<IActionResult> CorrectTicket(long id,[FromBody]WorkspaceTicketReview req,CancellationToken ct)=>Run(async()=>await repo.CorrectTicket(id,req,U(),HttpContext.Ip(),ct));
    [HttpPost("jobs/bulk")]public Task<IActionResult> BulkJobs([FromBody]WorkspaceBulkJobs req,CancellationToken ct)=>Run(async()=>await repo.BulkJobs(req,U(),HttpContext.Ip(),ct));
    [HttpPost("ticket")][RequestSizeLimit(13_000_000)]public Task<IActionResult> Ticket([FromBody]WorkspaceTicket req,CancellationToken ct)=>Run(async()=>await repo.Capture(req,U(),HttpContext.Ip(),ct));
    [HttpGet("timeline")]public Task<IActionResult> Timeline(long? project,long? order,long? job,bool projectOnly,CancellationToken ct)=>Run(async()=>await repo.Timeline(project,order,job,ct,projectOnly));
    [HttpGet("messages/{order:long}")]public Task<IActionResult> Messages(long order,long? job,CancellationToken ct)=>Run(async()=>await repo.Messages(order,job,ct));
    [HttpPost("message")]public Task<IActionResult> Message([FromBody]WorkspaceMessage req,CancellationToken ct)=>Run(async()=>{
        if(req.SendSms&&!sms.Configurado)return Resultado.Mal("SMS is not configured. Uncheck Send SMS to save an in-app message.");
        var result=await repo.Message(req,U(),HttpContext.Ip(),ct);if(!result.Ok||!req.SendSms)return result;
        var state=await repo.State(ct);var jobs=state["jobs"]!.AsArray().OfType<JsonObject>().Where(j=>(long?)j["orderId"]==req.OrderId&&(req.JobId==null||(long?)j["id"]==req.JobId)&&j["status"]?.ToString()!="Cancelled").ToArray();
        var sent=0;var failed=0;var errors=new List<string>();foreach(var job in jobs){try{var response=await sms.EnviarAsync(job["driverPhone"]!.ToString(),req.Body,ct);if(response.Ok)sent++;else{failed++;errors.Add(response.Error??"Provider rejected the message.");}}catch(Exception e)when(e is not OperationCanceledException){logger.LogWarning(e,"Dispatch SMS failed");failed++;errors.Add("SMS provider could not be reached.");}}
        var details=string.Join("; ",errors.Distinct().Take(3));var delivery=$"SMS: {sent} accepted, {failed} failed"+(details.Length>0?" · "+details:"");
        var id=(long)result.Datos!.GetType().GetProperty("id")!.GetValue(result.Datos)!;await repo.SmsDelivery(id,delivery,ct);return Resultado.Bien("Message saved. "+delivery);
    });
    [HttpGet("track/{job:long}")]public Task<IActionResult> Track(long job,CancellationToken ct)=>Run(async()=>await repo.Track(job,ct));
    [HttpGet("tracking/{job:long}")]public Task<IActionResult> Tracking(long job,CancellationToken ct)=>Run(async()=>await repo.Tracking(job,ct));
    [HttpGet("tracking/{job:long}/export")]public async Task<IActionResult> TrackingExport(long job,CancellationToken ct){
        var report=await repo.Tracking(job,ct);var zone=TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()?"Central Standard Time":"America/Chicago");
        string Stamp(DateTimeOffset at)=>TimeZoneInfo.ConvertTime(at,zone).ToString("MM/dd/yyyy hh:mm:ss tt",System.Globalization.CultureInfo.InvariantCulture);
        JsonElement[] Row(params object?[] values)=>values.Select(x=>JsonSerializer.SerializeToElement(x)).ToArray();
        var sheets=new List<MaterialIqExcel.Sheet>{new("Geofence events",["Job","Event ID","Zone","Event","US Central time","Dwell seconds"],report.Events.Select(e=>Row(job,e.Id,e.Zone,e.Type,Stamp(e.At),e.DwellSeconds)).ToArray()),
            new("GPS coverage",["Job","Samples","Rejected samples","Coverage gaps or route changes","Observed seconds","Stationary seconds","Observed distance meters"],[Row(job,report.Samples,report.RejectedSamples,report.Gaps,report.CoveredSeconds,report.StationarySeconds,report.DistanceMeters)])};
        foreach(var (name,trips) in new[]{("Outbound travel",report.OutboundTrips),("Return travel",report.ReturnTrips),("Completed cycles",report.Cycles)})sheets.Add(new(name,["Job","Start US Central","End US Central","Seconds"],trips.Select(t=>Row(job,Stamp(t.Start),Stamp(t.End),t.Seconds)).ToArray()));
        var logo=await System.IO.File.ReadAllBytesAsync(Path.Combine(env.WebRootPath,"img","tervox-logo.png"),ct);return File(MaterialIqExcel.Create(User.Usuario()?.Name??U(),DateTimeOffset.UtcNow,sheets,logo,"TERVOX"),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",$"TERVOX-GPS-job-{job}.xlsx");
    }
    [AllowAnonymous][HttpPost("mobile/{token}/locations")]public Task<IActionResult> Locations(string token,[FromBody]WorkspaceLocation[] points,CancellationToken ct)=>Run(async()=>await repo.Locations(token,points,ct));
    [HttpPost("email-digest")]public Task<IActionResult> EmailDigest([FromBody]WorkspaceDigest req,CancellationToken ct)=>Run(async()=>{
        if(!email.Configurado)return Resultado.Mal("Email is not configured on the server. Download the digest or open an email draft instead.");
        if(req.To==null||req.To.Length is <1 or >20||req.To.Any(x=>!System.Net.Mail.MailAddress.TryCreate(x,out var a)||a.Address!=x||x.Length>254))return Resultado.Mal("Enter 1–20 valid recipient email addresses.");
        var state=await repo.State(ct);var order=state["orders"]!.AsArray().OfType<JsonObject>().FirstOrDefault(x=>(long?)x["id"]==req.OrderId);if(order==null)return Resultado.Mal("Order not found.");
        var tickets=state["tickets"]!.AsArray().OfType<JsonObject>().Where(t=>(long?)t["orderId"]==req.OrderId).ToArray();
        string T(string k)=>order[k]?.ToString()??"—";
        var plain=$"JCK Logistics · Load digest {T("orderNo")}\nCustomer: {T("customer")}\nProject: {T("name")}\nService date: {DateOnly.Parse(T("serviceDate")).ToString("MM/dd/yyyy",System.Globalization.CultureInfo.InvariantCulture)}\n{T("pickup")} → {T("delivery")}\nApproved delivered tons: {T("approvedTons")}\n\n"+string.Join("\n",tickets.Select(t=>$"Ticket {t["ticketNumber"]}: {t["netTons"]} tons · {t["status"]}"));
        var workbook=await Export("all",req.OrderId,ct) as FileContentResult;
        var sent=await email.EnviarAsync(req.To,[],[],"JCK Load digest "+T("orderNo"),"<pre>"+System.Net.WebUtility.HtmlEncode(plain)+"</pre>",plain,ct,workbook==null?null:[new AdjuntoCorreo(workbook.FileDownloadName,workbook.FileContents,workbook.ContentType)]);
        await repo.RecordEmail(req.OrderId,req.To,sent.ok,U(),HttpContext.Ip(),ct);return sent.ok?Resultado.Bien("Load digest emailed with the Excel workbook attached."):Resultado.Mal("Email was not sent. "+sent.error);
    });
    [HttpGet("files")]public async Task<IActionResult> Files(long? order,long? job,CancellationToken ct)
    {
        if(order==null&&job==null)return BadRequest();var photos=await repo.Photos(order,job,null,ct);if(photos.Count==0)return NotFound(new{mensaje="No original ticket photos recorded."});
        using var memory=new MemoryStream();using(var zip=new ZipArchive(memory,ZipArchiveMode.Create,true)){foreach(var p in photos){var extension=p.Mime=="image/png"?"png":p.Mime=="image/webp"?"webp":"jpg";var entry=zip.CreateEntry($"ticket-{p.Id}.{extension}");await using var output=entry.Open();await output.WriteAsync(p.Bytes,ct);}}
        return File(memory.ToArray(),"application/zip",$"JCK-files-{order??job}.zip");
    }
    [HttpGet("export")]public async Task<IActionResult> Export(string scope="all",long? order=null,CancellationToken ct=default,bool board=false,string? from=null,string? to=null,bool activeOnly=false,string? jobStatus=null,string? search=null,string? vendor=null,bool assignedOnly=false)
    {
        // General downloads use the same approved, one-ticket-per-row report as Reports.
        // Board and order-scoped operational workbooks keep their explicit scope.
        if(!board&&order==null&&(scope=="projects"||scope=="all"))return await TicketReportExcel(new(){From=from,To=to,Search=search},ct);
        var s=await repo.State(ct);if(board&&DispatchBoardSelection.Apply(s,from,to,activeOnly,jobStatus,search,vendor,assignedOnly) is {} error)return BadRequest(new{mensaje=error});var sheets=new List<MaterialIqExcel.Sheet>();
        var approvedTickets=s["tickets"]!.AsArray().OfType<JsonObject>().Where(t=>DispatchWorkspaceRules.Text(t,"status")=="Approved").ToArray();
        foreach(var project in s["projects"]!.AsArray().OfType<JsonObject>()){
            var projectOrders=s["orders"]!.AsArray().OfType<JsonObject>().Where(o=>DispatchWorkspaceRules.Number(o,"projectId")==DispatchWorkspaceRules.Number(project,"id")).ToArray();
            var orderIds=projectOrders.Select(o=>DispatchWorkspaceRules.Number(o,"id")).ToHashSet();
            var tickets=approvedTickets.Where(t=>orderIds.Contains(DispatchWorkspaceRules.Number(t,"orderId"))).ToArray();
            project["exportCode"]=DispatchWorkspaceRules.Text(project,"code") is {Length:>0} code?code:"PROJ-"+((long)DispatchWorkspaceRules.Number(project,"id")!.Value).ToString("D6");
            project["ticketNumbers"]=string.Join(", ",tickets.Select(t=>DispatchWorkspaceRules.Text(t,"ticketNumber")));
            var jobIds=tickets.Select(t=>DispatchWorkspaceRules.Number(t,"jobId")).ToHashSet();
            project["driverNames"]=string.Join(", ",s["jobs"]!.AsArray().OfType<JsonObject>().Where(j=>jobIds.Contains(DispatchWorkspaceRules.Number(j,"id"))).Select(j=>DispatchWorkspaceRules.Text(j,"driverName")).Distinct());
        }
        foreach(var job in s["jobs"]!.AsArray().OfType<JsonObject>()){
            var parent=s["orders"]!.AsArray().OfType<JsonObject>().FirstOrDefault(o=>DispatchWorkspaceRules.Number(o,"id")==DispatchWorkspaceRules.Number(job,"orderId"));
            job["orderDate"]=parent==null?"":DispatchWorkspaceRules.Text(parent,"orderNo")+" / "+DispatchWorkspaceRules.Text(parent,"serviceDate");
        }
        foreach(var ticket in approvedTickets){var job=s["jobs"]!.AsArray().OfType<JsonObject>().FirstOrDefault(j=>DispatchWorkspaceRules.Number(j,"id")==DispatchWorkspaceRules.Number(ticket,"jobId"));ticket["driverName"]=job?["driverName"]?.DeepClone();ticket["orderDate"]=job?["orderDate"]?.DeepClone();}
        s["tickets"]=new System.Text.Json.Nodes.JsonArray(approvedTickets.Select(t=>(System.Text.Json.Nodes.JsonNode)t.DeepClone()).ToArray());
        void Add(string title,string key,string[] fields,string[] headers){var rows=s[key]!.AsArray().OfType<JsonObject>().Where(x=>order==null||key=="orders"&&(long?)x["id"]==order||key!="orders"&&(long?)x["orderId"]==order).Select(x=>fields.Select(k=>JsonSerializer.SerializeToElement(x[k])).ToArray()).ToArray();sheets.Add(new(title,headers,rows));}
        if(scope is "projects" or "all")Add("Projects","projects",["exportCode","customer","name","status","orderCount","completedJobs","ticketNumbers","driverNames","deliveredTons","customerRate","customerRateType","vendorRate","vendorRateType","driverRate","driverRateType"],["Project Code","Customer","Project","Status","Orders","Completed jobs","Ticket Number","Driver","Approved delivered tons","Customer rate USD","Customer rate type","Vendor rate USD","Vendor rate type","Driver rate USD","Internal driver rate type"]);
        if(scope!="projects"){
            if(scope!="jobs")Add("Orders","orders",["orderNo","customer","name","serviceDate","pickup","delivery","material","requestedLoads","requestedTons","approvedLoads","approvedTons","customerRate","customerRateType","vendorRate","vendorRateType","driverRate","driverRateType"],["Order","Customer","Project","Service date","Pickup","Delivery","Material","Requested loads","Requested tons","Approved loads","Approved tons","Customer rate USD","Customer rate type","Vendor rate USD","Vendor rate type","Driver rate USD","Internal driver rate type"]);
            Add("Jobs","jobs",["id","orderDate","driverName","vendor","truck","trailer","status","customerRateType","vendorRateType","driverRateType","hours","approvedLoads","approvedTons","payable","receivable","margin","workApproved","payableApproved","receivableApproved"],["Job","Order / Date","Driver","Vendor","Truck","Trailer","Status","Customer rate type","Vendor rate type","Internal driver rate type","Net hours","Approved loads","Approved tons","Payable USD","Receivable USD","Margin USD","Job approved","Payable approved","Receivable approved"]);
            if(scope!="jobs")Add("Tickets","tickets",["ticketNumber","orderDate","jobId","driverName","loadNo","truck","netTons","status","hasPhoto","createdAt"],["Ticket Number","Order / Date","Job ID","Driver","Load","Truck","Net tons","Status","Original photo","Captured at"]);
        }
        var logo=await System.IO.File.ReadAllBytesAsync(Path.Combine(env.WebRootPath,"img","tervox-logo.png"),ct);
        return File(MaterialIqExcel.Create(User.Usuario()?.Name??U(),DateTimeOffset.UtcNow,sheets,logo,"TERVOX"),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",$"TERVOX-Dispatch-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx");
    }
    [HttpGet("stream")]public async Task Stream(CancellationToken ct)
    {
        Response.ContentType="text/event-stream";Response.Headers.CacheControl="no-cache";
        var last=-1L;while(!ct.IsCancellationRequested){var next=await repo.Revision(ct);await Response.WriteAsync(next!=last?$"event: change\ndata: {next}\n\n":": heartbeat\n\n",ct);await Response.Body.FlushAsync(ct);last=next;await Task.Delay(TimeSpan.FromSeconds(5),ct);}
    }
    [AllowAnonymous][HttpGet("/dispatch-driver/{token}")]public IActionResult Driver(string token){ViewData["Token"]=token;return View("~/Views/Dispatch/MobileJob.cshtml");}
    [AllowAnonymous][HttpGet("mobile/{token}")]public async Task<IActionResult> Mobile(string token,CancellationToken ct){var data=await repo.Mobile(token,ct);Response.Headers.CacheControl="no-store";return data==null?NotFound():Json(data);}
    [AllowAnonymous][HttpPost("mobile/{token}/notifications/register")][RequestSizeLimit(8192)]
    public Task<IActionResult> RegisterPush(string token,[FromBody]MobilePushRegistration req,CancellationToken ct)
    {
        if (!HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<bool>("DispatchPush:Enabled"))
            return Task.FromResult<IActionResult>(StatusCode(503,new {mensaje="Push is not configured on this Dispatch server."}));
        return Run(async()=>await repo.RegisterMobilePush(token,req,ct));
    }
    [AllowAnonymous][HttpPost("mobile/{token}/notifications/unregister")][RequestSizeLimit(1024)]
    public Task<IActionResult> UnregisterPush(string token,[FromBody]MobilePushRemoval req,CancellationToken ct)=>Run(async()=>await repo.UnregisterMobilePush(token,req,ct));
    [AllowAnonymous][HttpPost("mobile/{token}/status")]public Task<IActionResult> MobileStatus(string token,[FromBody]JsonObject req,CancellationToken ct)=>Run(async()=>await repo.MobileStatus(token,req["status"]?.ToString()??"",HttpContext.Ip(),ct));
    [AllowAnonymous][HttpPost("mobile/{token}/ticket/{id:long}/void")]
    public Task<IActionResult> VoidDriverTicket(string token,long id,[FromBody]WorkspaceTicketVoid req,CancellationToken ct)=>Run(async()=>await repo.VoidDriverTicket(token,id,req.Revision,HttpContext.Ip(),ct));
    [AllowAnonymous][HttpPost("mobile/{token}/ticket")][RequestSizeLimit(13_000_000)]public Task<IActionResult> MobileTicket(string token,[FromBody]WorkspaceTicket req,CancellationToken ct)=>Run(async()=>await repo.Capture(req,"driver",HttpContext.Ip(),ct,token));
    [AllowAnonymous][HttpPost("mobile/{token}/message")]public Task<IActionResult> MobileMessage(string token,[FromBody]WorkspaceMessage req,CancellationToken ct)=>Run(async()=>await repo.Message(req,"driver",HttpContext.Ip(),ct,token));
    [AllowAnonymous][HttpPost("mobile/{token}/location")]public Task<IActionResult> MobileLocation(string token,[FromBody]WorkspaceLocation req,CancellationToken ct)=>Run(async()=>await repo.Location(token,req,ct));
    [AllowAnonymous][HttpGet("mobile/{token}/photo/{ticket:long}")]public async Task<IActionResult> MobilePhoto(string token,long ticket,CancellationToken ct){var p=(await repo.Photos(null,null,token,ct)).FirstOrDefault(x=>x.Id==ticket);Response.Headers.CacheControl="no-store";return p.Bytes==null?NotFound():File(p.Bytes,p.Mime);}
}
