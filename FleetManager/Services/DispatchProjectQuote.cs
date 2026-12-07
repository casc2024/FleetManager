using FleetManager.Models;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public record ProjectQuoteEmail(int Revision,string[] To,string Subject,string? Note,string? PdfBase64);
public static class DispatchProjectQuote
{
    static string E(object? value)=>WebUtility.HtmlEncode(value?.ToString()??"");
    static string Money(decimal? n)=>n is {} v?"$"+v.ToString("#,##0.00",CultureInfo.InvariantCulture):"—";
    static string N(decimal? n)=>n?.ToString("#,##0.###",CultureInfo.InvariantCulture)??"—";
    static string D(string s)
    {
        if(DateOnly.TryParseExact(s,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day))return day.ToString("MM/dd/yyyy",CultureInfo.InvariantCulture);
        if(!DateTimeOffset.TryParse(s,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var stamp))return "—";
        // Windows invariant mode cannot translate IANA IDs; use the native ID,
        // including its daylight-saving rules, just as the Dispatch Excel export does.
        var zone=TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()?"Central Standard Time":"America/Chicago");
        return TimeZoneInfo.ConvertTime(stamp,zone).ToString("MM/dd/yyyy",CultureInfo.InvariantCulture);
    }
    public static string Code(JsonObject p)=>"PROJ-"+((long)(Number(p,"id")??0)).ToString("D6");
    public static string FileName(JsonObject p)=>"Quote-"+Code(p)+".pdf";
    public static string? ValidateEmail(ProjectQuoteEmail r,bool sending)
    {
        if(r.To==null||r.To.Length>20||(sending&&r.To.Length==0)||r.To.Any(x=>string.IsNullOrWhiteSpace(x)||x.Length>254||!MailAddress.TryCreate(x,out var m)||m.Address!=x||x.Any(char.IsControl)))return "Enter 1–20 valid recipient email addresses.";
        if(string.IsNullOrWhiteSpace(r.Subject)||r.Subject.Length>200||r.Subject.Any(char.IsControl))return "Enter a subject of up to 200 characters without line breaks.";
        if(r.Note?.Length>5000||r.Note?.Any(c=>char.IsControl(c)&&c is not '\n' and not '\r' and not '\t')==true)return "The note must be 5,000 characters or fewer.";
        return null;
    }
    public static (string Html,string Plain) Email(JsonObject p,JsonObject company,ProjectQuoteEmail r)
    {
        var business=string.IsNullOrWhiteSpace(Text(company,"company"))?"STRATA":Text(company,"company");
        var plain=$"{business}\nQuote {Code(p)}\n\nCustomer: {Text(p,"customer")}\nProject: {Text(p,"name")}\nPickup: {Text(p,"pickup")}\nDrop-off: {Text(p,"delivery")}\n\n{r.Note?.Trim()}\n\nAttached: {FileName(p)}\nPlease review the attached project quote.\n{Text(company,"email")} {Text(company,"phone")}";
        var html=$"<html><body style='margin:0;background:#f3f6f8;font-family:Arial,sans-serif;color:#203746'><table role='presentation' style='width:100%;max-width:640px;margin:24px auto;background:white;border:1px solid #dce4eb;border-collapse:collapse'><tr><td style='background:#143541;padding:24px;color:white;font-size:27px;font-weight:bold'>STRATA<small style='display:block;font-size:10px;font-weight:normal;letter-spacing:1px'>CONSTRUCTION MATERIALS LOGISTICS</small></td></tr><tr><td style='padding:26px'><h2 style='margin:0 0 18px'>Project quote {E(Code(p))}</h2><p><b>Company:</b> {E(business)}<br><b>Customer:</b> {E(Text(p,"customer"))}<br><b>Project:</b> {E(Text(p,"name"))}</p><p><b>Pickup:</b> {E(Text(p,"pickup"))}<br><b>Drop-off:</b> {E(Text(p,"delivery"))}</p>{(string.IsNullOrWhiteSpace(r.Note)?"":"<p style='white-space:pre-wrap'>"+E(r.Note.Trim())+"</p>")}<p>Please review the attached project quote.</p><div style='padding:14px;background:#f2f6f8;border:1px solid #dce4eb'>PDF attachment: <b>{E(FileName(p))}</b></div><p style='font-size:12px;color:#6b7e8b'>{E(Text(company,"email"))}<br>{E(Text(company,"phone"))}</p></td></tr></table></body></html>";
        return(html,plain);
    }
    public static string Html(JsonObject p,JsonObject company,string logo)
    {
        var code=Code(p);var business=string.IsNullOrWhiteSpace(Text(company,"company"))?"STRATA":Text(company,"company");
        string T(string k)=>E(Text(p,k));
        string Field(string label,string value)=>$"<div><small>{E(label)}</small><span>{value}</span></div>";
        var materialRows=new List<string>();
        if(p["materials"] is JsonArray materials)foreach(var m in materials.OfType<JsonObject>()){var materialQty=Number(m,"quantity");var materialRate=Number(m,"unitPrice");materialRows.Add($"<tr><td>{E(Text(m,"name"))}</td><td class='number'>{N(materialQty)}</td><td>{E(Text(p,"materialUnit"))}</td><td class='number'>{Money(materialRate)}</td><td class='number'>{Money(materialQty*materialRate)}</td></tr>");}
        if(materialRows.Count==0)materialRows.Add($"<tr><td>{(string.IsNullOrWhiteSpace(Text(p,"material"))?"Not specified":T("material"))}</td><td class='number'>{N(Number(p,"totalQuantity"))}</td><td>{E(Text(p,"materialUnit"))}</td><td class='number'>{Money(Number(p,"materialSellPrice"))}</td><td class='number'>{Money(Number(p,"totalQuantity")*Number(p,"materialSellPrice"))}</td></tr>");
        var selected=DispatchProjectDetails.ForOrder(p,p).Defaults;var basis=RateBasis(selected,"customerRate");
        decimal? qty=basis switch{"ton"=>Number(p,"requestedTons") is >0?Number(p,"requestedTons"):null,"load"=>Number(p,"requestedLoads") is >0?Number(p,"requestedLoads"):null,"hour"=>Number(p,"jobTimeHours"),_=>null};
        var rateValue=Number(selected,"customerRate");var rate=Money(rateValue);var contacts=string.Join(" · ",new[]{Text(company,"city"),Text(company,"state"),Text(company,"zip")}.Where(x=>x!=""));
        return $$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><title>Quote {{E(code)}}</title><style>
        *{box-sizing:border-box}body{margin:0;background:white;color:#374553;font:12px Arial,sans-serif}.quote-document{width:720px;margin:0 auto;background:white;padding:0}header{display:flex;justify-content:space-between;align-items:start;border-bottom:1px solid #cdd4da;padding-bottom:12px}.brand-logo{display:block;width:185px;height:auto;margin-bottom:6px}.company{font-size:12px;line-height:1.4}.company small{font-size:10px;color:#70808f}.quote-id{text-align:right;padding-top:10px}.quote-id b{font-size:20px;display:block}.quote-id span{display:block;color:#70808f;font-size:13px}.project-heading{display:flex;justify-content:space-between;gap:18px;margin:14px 0}.project-heading h1{font-size:16px;margin:0;line-height:1.35}.project-heading>span{white-space:nowrap;color:#70808f;font-size:11px;padding-top:3px}.section{margin:14px 0;break-inside:avoid;page-break-inside:avoid}.band{font-size:11px;font-weight:bold;color:white;background:#687785;padding:8px 10px;text-transform:uppercase}.fields{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));border:1px solid #ccd5dc;background:#f8fafb}.fields.four{grid-template-columns:repeat(4,minmax(0,1fr))}.fields>div{min-width:0;padding:9px 10px;border-right:1px solid #ccd5dc;overflow-wrap:anywhere}.fields>div:last-child{border:0}.fields small{display:block;color:#748391;font-size:10px;margin-bottom:4px}.fields span{font-size:12px;line-height:1.35}table{width:100%;border-collapse:collapse;table-layout:fixed;font-size:11px}th{background:#687785;color:white;text-align:left;padding:8px 9px;font-weight:bold}td{padding:8px 9px;vertical-align:top;border-bottom:1px solid #ccd5dc;overflow-wrap:anywhere}tbody{border:1px solid #ccd5dc}.number{text-align:right}.material th:first-child{width:40%}.freight th:first-child{width:19%}.freight th:nth-child(2){width:33%}.muted{font-size:10px;font-style:italic;color:#748391;margin:6px 0}.acceptance{margin:30px 0;break-inside:avoid;page-break-inside:avoid}.signatures{display:grid;grid-template-columns:1fr 1fr;gap:26px;margin-top:14px}.signatures>div{font-size:11px;color:#70808f}.signatures span{display:block;height:25px;border-bottom:1px solid #536675}.quote-footer{display:flex;align-items:center;justify-content:space-between;gap:14px;border-top:1px solid #ccd5dc;padding-top:12px;margin-top:24px;font-size:10px;color:#748391;break-inside:avoid}.quote-footer img{width:120px;height:auto}.quote-footer>div{text-align:right}.quote-footer strong{display:block;color:#374553;font-size:11px}.print-control{display:none}@media print{.quote-document{width:100%} } 
        </style></head><body><article class="quote-document"><header><div><img class="brand-logo" src="{{logo}}" alt="STRATA"><div class="company">{{E(business)}}<br><small>{{E(Text(company,"address"))}}<br>{{E(contacts)}}<br>{{E(Text(company,"email"))}} {{E(Text(company,"phone"))}}</small></div></div><div class="quote-id"><b>QUOTE</b><span>{{E(code)}}</span></div></header><div class="project-heading"><h1>{{T("name")}}</h1><span>Quoted: {{D(Text(p,"createdAt"))}}</span></div><section class="section"><div class="band">Customer</div><div class="fields">{{Field("Account",T("customer"))}}{{Field("Project external ID",T("reference"))}}</div></section><section class="section"><div class="band">Project details</div><div class="fields four">{{Field("Effective date",D(Text(p,"startDate")))}}{{Field("Created",D(Text(p,"createdAt")))}}{{Field("Department",T("department"))}}{{Field("Requester",T("requestor"))}}</div></section><section class="section"><div class="band">Sites</div><div class="fields">{{Field("Pickup",T("pickup"))}}{{Field("Drop-off",T("delivery"))}}</div></section><section class="section"><table class="material"><thead><tr><th>Material</th><th class="number">Quantity</th><th>Unit</th><th class="number">Rate</th><th class="number">Line Total</th></tr></thead><tbody>{{string.Join("",materialRows)}}</tbody></table></section><section class="section"><div class="band">Freight</div><table class="freight"><thead><tr><th>Description</th><th>Route</th><th class="number">Quantity</th><th class="number">Rate</th><th class="number">Line Total</th></tr></thead><tbody><tr><td>{{(string.IsNullOrEmpty(Text(p,"serviceClass"))?"Freight":T("serviceClass"))}}</td><td>{{T("pickup")}}<br>to {{T("delivery")}}</td><td class="number">{{N(qty)}}</td><td class="number">{{rate}} per {{E(basis)}}</td><td class="number">{{Money(qty*rateValue)}}</td></tr></tbody></table><p class="muted">Freight rates shown are billed on actual quantities. Planned quantities and totals are estimates; — means not specified.</p></section><section class="acceptance"><b>Accepted By:</b><div class="signatures"><div>Company:<span></span></div><div>Name:<span></span></div><div>Title:<span></span></div><div>Date:<span></span></div></div></section><footer class="quote-footer"><img src="{{logo}}" alt="STRATA"><div><strong>Construction Materials Logistics</strong>{{E(code)}} · USD · {{E(business)}}</div></footer></article></body></html>
        """;
    }
}
