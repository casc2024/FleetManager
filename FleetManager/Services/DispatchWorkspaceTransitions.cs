using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> TransitionJob(long id,WorkspaceCommand req,string user,string? ip,CancellationToken ct)
    {
        var next=Text(req.Data,"status");var reason=Text(req.Data,"reason").Trim();
        if(reason.Length>500)return Resultado.Mal("The audit reason must not exceed 500 characters.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",id))).OfType<JsonObject>().FirstOrDefault();
        if(before==null||Id(before,"revision")!=req.Revision)return Resultado.Mal("Job changed. Refresh before changing status.");
        if(Number(before,"assignedCompanyId")>0)return Resultado.Mal(CompanyAssignedError);
        if(tenant?.VendorId is {} fleet&&(Number(before,"vendorId")!=fleet||next!="Unassigned"))return Resultado.Mal("Only your own fleet driver assignment can be changed here.");
        var current=Text(before,"status");if(current=="Cancelled"&&next=="Cancelled")return Resultado.Bien("Job is already cancelled.");
        var allowed=next switch{
            "Accepted" or "Declined"=>current=="Sent",
            "Unassigned"=>new[]{"Unassigned","Assigned","Sent","Accepted","Declined"}.Contains(current),
            "Cancelled"=>JobStatuses.Contains(current),
            "Completed"=>current is "In progress" or "In Transit",
            _=>false};
        if(!allowed||next!="Cancelled"&&Text(before,"orderStatus") is ("Completed" or "Cancelled"))return Resultado.Mal("This transition is not permitted. Use SEND before acceptance; completed and cancelled work cannot be reopened here.");
        if(next=="Unassigned"&&(Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",id))>0))return Resultado.Mal("Started or ticketed jobs require an audited correction, not ordinary unassignment.");
        var patch=new JsonObject{["status"]=next,["transitionReason"]=reason};
        if(next=="Cancelled"){patch["workApproved"]=false;patch["payableApproved"]=false;patch["receivableApproved"]=false;}
        if(next=="Unassigned"){patch["driverId"]=null;patch["truckId"]=null;patch["trailerId"]=null;patch["vendorId"]=null;patch["vendor"]="";patch["truck"]="";patch["trailer"]="";patch["releasedAt"]=null;patch["releasedBy"]=null;}
        if(next=="Unassigned"&&tenant?.VendorId is {} ownFleet){patch["vendorId"]=ownFleet;patch["vendor"]=Text(before,"vendor");}
        if(next=="Completed")patch["endAt"]=DateTimeOffset.UtcNow.ToString("O");
        var after=Merge("job",before,patch);if(Validate("job",after) is {} error)return Resultado.Mal(error);
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,id_driver=CASE WHEN @clear THEN NULL ELSE id_driver END,is_legacy=false,token=CASE WHEN @revoke THEN @token ELSE token END,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("clear",next=="Unassigned"),("revoke",next is "Unassigned" or "Cancelled"),("token",Guid.NewGuid().ToString("N")),("u",user),("j",id));
        if(tenant?.VendorId==null&&(next=="Cancelled"||Number(before,"vendorId")!=Number(after,"vendorId")))await RefreshFleetAllocationLimits(cn,tx,Id(before,"orderId"),new[]{(long)(Number(before,"vendorId")??0),(long)(Number(after,"vendorId")??0)},ct);
        await Audit(cn,tx,"job",id,before,after,user,ip,ct,order:Id(before,"orderId"),job:id);await RecalculatePlannedTotals(cn,tx,Id(before,"orderId"),user,ct);await AutoCompleteOrder(cn,tx,Id(before,"orderId"),user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Job status updated and dispatcher action recorded.");
    }
    public async Task<Resultado> AddPlannedLoad(long id,WorkspaceCommand req,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",id))).OfType<JsonObject>().FirstOrDefault();
        if(job==null||Id(job,"revision")!=req.Revision)return Resultado.Mal("Job changed. Refresh before authorizing a load.");
        if(Number(job,"assignedCompanyId")>0)return Resultado.Mal(CompanyAssignedError);
        if(Text(job,"status") is "Completed" or "Cancelled"||Text(job,"orderStatus") is "Completed" or "Cancelled")return Resultado.Mal("Closed work cannot receive extra planned loads.");
        var count=(int)(Number(job,"plannedLoads")??0);if(count>=10000)return Resultado.Mal("Maximum 10,000 planned loads per job.");
        var after=Merge("job",job,new(){["plannedLoads"]=count+1,["requestedLoads"]=count+1});
        await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) VALUES(@j,@s)",ct,("j",id),("s",count+1));
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("j",id),("u",user));
        await Audit(cn,tx,"job",id,job,after,user,ip,ct,order:Id(job,"orderId"),job:id);await RecalculatePlannedTotals(cn,tx,Id(job,"orderId"),user,ct);await tx.CommitAsync(ct);return Resultado.Bien("One additional load authorized and audited.");
    }
}
