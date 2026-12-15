using FleetManager.Services;
using FleetManager.Models;
using Microsoft.AspNetCore.Mvc;

namespace FleetManager.Controllers;
public partial class DispatchWorkspaceController
{
    [HttpGet("reports/tickets")]
    public Task<IActionResult> TicketReport([FromQuery]DispatchTicketReportFilter filter,CancellationToken ct)
    {
        if(filter.Validate() is {} error)return Task.FromResult<IActionResult>(BadRequest(new{mensaje=error}));
        return Run(async()=>{
            var rows=await repo.TicketReport(filter,ct);var records=rows.OfType<System.Text.Json.Nodes.JsonObject>().ToArray();
            decimal Sum(string key)=>records.Sum(r=>DispatchWorkspaceRules.Number(r,key)??0);
            return new{headers=DispatchTicketReport.Headers,fields=DispatchTicketReport.Fields,rows,totals=new{tickets=records.Length,quantity=Sum("quantity"),approved=Sum("quantity"),approvedFreight=records.Where(r=>DispatchWorkspaceRules.Text(r,"status")=="Approved").Sum(r=>DispatchWorkspaceRules.Number(r,"transPerTrip")??0)}};
        });
    }
    [HttpGet("reports/tickets/excel")]
    public async Task<IActionResult> TicketReportExcel([FromQuery]DispatchTicketReportFilter filter,CancellationToken ct)
    {
        if(filter.Validate() is {} error)return BadRequest(new{mensaje=error});
        var rows=await repo.TicketReport(filter,ct);
        return File(FleetManager.Services.DispatchTicketReportExcel.Create(rows,await System.IO.File.ReadAllBytesAsync(Path.Combine(env.WebRootPath,"img","tervox-logo.png"),ct),User.Usuario()?.Name??U(),DateTimeOffset.UtcNow,filter),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",$"TERVOX-Ticket-Report-{DateTime.UtcNow:yyyyMMdd-HHmm}.xlsx");
    }
}
