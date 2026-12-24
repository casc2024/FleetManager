using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> CancelOrder(long id,int revision,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@id FOR UPDATE OF o",ct,("id",id))).OfType<JsonObject>().SingleOrDefault();
        if(before==null||Id(before,"revision")!=revision)return Resultado.Mal("Order changed. Refresh before cancelling.");
        if(Text(before,"status") is "Completed" or "Ended")return Resultado.Mal("Completed orders cannot be cancelled.");
        if(Text(before,"status")=="Cancelled")return Resultado.Bien("This order is already cancelled.");
        var jobs=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@id FOR UPDATE OF j",ct,("id",id))).OfType<JsonObject>().ToArray();
        if(jobs.Any(j=>Number(j,"assignedCompanyId")>0))return Resultado.Mal("Recall company assignments before cancelling the source order.");
        foreach(var job in jobs.Where(j=>Text(j,"status") is not ("Completed" or "Ended" or "Declined" or "Cancelled"))){
            var after=Merge("job",job,new(){["status"]="Cancelled",["workApproved"]=false,["payableApproved"]=false,["receivableApproved"]=false});
            await Execute(cn,tx,"UPDATE dispatch.job SET data=@data::jsonb,is_legacy=false,token=@token,revision=revision+1,updated_at=clock_timestamp(),updated_by=@user WHERE id_job=@id",ct,("data",after.ToJsonString()),("token",Guid.NewGuid().ToString("N")),("user",user),("id",Id(job)));
            await Audit(cn,tx,"job",Id(job),job,after,user,ip,ct,order:id,job:Id(job));
        }
        var cancelled=Merge("order",before,new(){["status"]="Cancelled"});
        await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status='Cancelled',workspace_data=jsonb_set(workspace_data,'{status}','\"Cancelled\"'::jsonb),token=@token,revision=revision+1,updated_at=clock_timestamp(),updated_by=@user WHERE id_order=@id",ct,("token",Guid.NewGuid().ToString("N")),("user",user),("id",id));
        await Audit(cn,tx,"order",id,before,cancelled,user,ip,ct,project:Id(before,"projectId"),order:id);
        await tx.CommitAsync(ct);return Resultado.Bien("Order cancelled. Open jobs were cancelled; tickets and history were preserved.");
    }
}
