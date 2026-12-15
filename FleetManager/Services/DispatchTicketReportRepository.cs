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
        if(await Scalar(cn,tx,"SELECT CASE WHEN to_regclass('seguridad.app_user') IS NOT NULL THEN 1 ELSE 0 END",ct)>0)
            state["users"]=await Rows(cn,tx,"SELECT jsonb_build_object('username',username,'name',trim(concat_ws(' ',first_name,last_name))) FROM seguridad.app_user",ct);
        var company=await ReadCompany(cn,tx,ct);await tx.CommitAsync(ct);
        return DispatchTicketReport.Build(state,filter,Text(company,"company"));
    }
}
