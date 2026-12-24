using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static async Task<string?> UpdateJobLoadTarget(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject job,int loads,string actor,string? ip,CancellationToken ct)
    {
        if(Number(job,"assignedCompanyId")>0)return CompanyAssignedError;
        if(loads is <1 or >10000)return "Loads must be a whole number from 1 to 10,000.";
        if(Text(job,"status") is "Completed" or "Cancelled" or "Ended" or "Declined")return "Completed or closed jobs cannot have their load target changed.";
        if(Text(job,"orderUnit") is not ("" or "load"))return "Edit the physical quantity and capacity for jobs planned in other units.";
        var occupied=await Scalar(cn,tx,"SELECT GREATEST(count(*),COALESCE(max(load_no),0)) FROM dispatch.ticket WHERE id_job=@id AND status<>'Voided'",ct,("id",Id(job)));
        if(loads<occupied)return "The load target cannot be below the number or sequence of existing active tickets.";
        var after=Merge("job",job,new(){["plannedLoads"]=loads,["requestedLoads"]=loads,["requestedQuantity"]=loads,["orderUnit"]="load"});
        await Execute(cn,tx,"DELETE FROM dispatch.planned_load WHERE id_job=@id AND sequence>@loads AND id_ticket IS NULL",ct,("id",Id(job)),("loads",loads));
        await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @id,n FROM generate_series(1,@loads) n ON CONFLICT DO NOTHING",ct,("id",Id(job)),("loads",loads));
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@data::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@actor WHERE id_job=@id",ct,("data",after.ToJsonString()),("actor",actor),("id",Id(job)));
        await Audit(cn,tx,"job",Id(job),job,after,actor,ip,ct,order:Id(job,"orderId"),job:Id(job));return null;
    }
    public async Task<Resultado> SetPlannedLoads(long id,WorkspaceCommand req,string actor,string? ip,CancellationToken ct)
    {
        var loads=Number(req.Data,"loads");if(loads is not >=1 or >10000||loads!=decimal.Truncate(loads.Value))return Resultado.Mal("Loads must be a whole number from 1 to 10,000.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@id FOR UPDATE OF j",ct,("id",id))).OfType<JsonObject>().SingleOrDefault();
        if(job==null||Id(job,"revision")!=req.Revision)return Resultado.Mal("Job changed. Refresh before editing loads.");
        if(Text(job,"orderStatus") is "Completed" or "Cancelled")return Resultado.Mal("This order is closed.");
        if(await UpdateJobLoadTarget(cn,tx,job,(int)loads.Value,actor,ip,ct) is {} error)return Resultado.Mal(error);
        await RecalculatePlannedTotals(cn,tx,Id(job,"orderId"),actor,ct);await tx.CommitAsync(ct);return Resultado.Bien("Load target updated. Existing tickets and completed work were preserved.");
    }
}
