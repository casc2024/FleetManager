using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    public async Task<JsonArray> TicketReport(DispatchTicketReportFilter filter,CancellationToken ct)
    {
        // A report needs raw saved records, not the board's O(n²) aggregate decoration or GPS state.
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);
        var state=new JsonObject{
            ["projects"]=await Rows(cn,tx,ProjectSelect,ct),["orders"]=await Rows(cn,tx,OrderSelect,ct),
            ["jobs"]=await Rows(cn,tx,JobSelect,ct),["tickets"]=await Rows(cn,tx,TicketSelect+" WHERE t.status='Approved'",ct)
        };
        var company=await ReadCompany(cn,tx,ct);await tx.CommitAsync(ct);
        return DispatchTicketReport.Build(state,filter,Text(company,"company"));
    }
}
