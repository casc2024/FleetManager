using System.Text.Json.Nodes;
using FleetManager.Models;
using FleetManager.Services;
using Microsoft.AspNetCore.Mvc;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Controllers;

public partial class DispatchWorkspaceController
{
    string QuoteLogoUrl()
    {
        var config=HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        return (config["PUBLIC_BASE_URL"]??$"{Request.Scheme}://{Request.Host}").TrimEnd('/')+"/img/tervox-logo.png";
    }
    async Task<JsonObject?> QuoteProject(long id,CancellationToken ct)=>(await repo.State(ct))["projects"]!.AsArray().OfType<JsonObject>().FirstOrDefault(p=>(long?)p["id"]==id);
    [HttpGet("project/{id:long}/quote")]
    public Task<IActionResult> ProjectQuote(long id,CancellationToken ct)=>Run(async()=>{
        var p=await QuoteProject(id,ct);if(p==null)return Resultado.Mal("Project not found.");
        var company=await repo.CompanySettings(ct);var logo="data:image/png;base64,"+Convert.ToBase64String(await System.IO.File.ReadAllBytesAsync(Path.Combine(env.WebRootPath,"img","tervox-logo.png"),ct));
        return new{projectId=id,revision=(int)p["revision"]!,code=DispatchProjectQuote.Code(p),fileName=DispatchProjectQuote.FileName(p),customer=Text(p,"customer"),subject="Quote "+DispatchProjectQuote.Code(p),html=DispatchProjectQuote.Html(p,company,logo)};
    });
    [HttpPost("project/{id:long}/email-preview")]
    public Task<IActionResult> ProjectEmailPreview(long id,[FromBody]ProjectQuoteEmail req,CancellationToken ct)=>Run(async()=>{
        if(DispatchProjectQuote.ValidateEmail(req,false) is {} error)return Resultado.Mal(error);
        var p=await QuoteProject(id,ct);if(p==null)return Resultado.Mal("Project not found.");
        if((int)p["revision"]! !=req.Revision)return Resultado.Mal("Project changed. Close and reopen Email PDF to refresh the quote.");
        var message=DispatchProjectQuote.Email(p,await repo.CompanySettings(ct),req,QuoteLogoUrl());
        return new{html=message.Html,subject=req.Subject,recipients=req.To,fileName=DispatchProjectQuote.FileName(p)};
    });
    [HttpPost("project/{id:long}/email")][RequestSizeLimit(16*1024*1024)]
    public Task<IActionResult> ProjectEmail(long id,[FromBody]ProjectQuoteEmail req,CancellationToken ct)=>Run(async()=>{
        if(DispatchProjectQuote.ValidateEmail(req,true) is {} error)return Resultado.Mal(error);
        if(!email.Configurado)return Resultado.Mal("Email is not configured on the server. Configure Company email delivery before sending.");
        if(string.IsNullOrWhiteSpace(req.PdfBase64)||req.PdfBase64.Length>14_000_000)return Resultado.Mal("Generate the quote PDF (maximum 10 MB) before sending.");
        byte[] bytes;try{bytes=Convert.FromBase64String(req.PdfBase64);}catch(FormatException){return Resultado.Mal("Invalid quote PDF.");}
        if(bytes.Length<8||bytes.Length>10*1024*1024||!bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8))return Resultado.Mal("Invalid quote PDF or file exceeds 10 MB.");
        var p=await QuoteProject(id,ct);if(p==null)return Resultado.Mal("Project not found.");
        if((int)p["revision"]! !=req.Revision)return Resultado.Mal("Project changed. Close and reopen Email PDF to refresh the quote.");
        var message=DispatchProjectQuote.Email(p,await repo.CompanySettings(ct),req,QuoteLogoUrl());var name=DispatchProjectQuote.FileName(p);
        var result=await email.EnviarAsync(req.To,[],[],req.Subject,message.Html,message.Plain,ct,[new AdjuntoCorreo(name,bytes,"application/pdf")]);
        await repo.RecordProjectQuoteEmail(id,req.Revision,req.To,req.Subject,name,result.ok,U(),HttpContext.Ip(),ct);
        return result.ok?Resultado.Bien("Quote PDF emailed successfully."):Resultado.Mal("Email was not sent. "+result.error);
    });
}
