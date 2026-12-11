using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> TransitionJob(long id,WorkspaceCommand req,string user,string? ip,CancellationToken ct)
    {
        var next=Text(req.Data,"status");var reason=Text(req.Data,"reason").Trim();
        if(reason.Length is <3 or >500)return Resultado.Mal("Enter an audit reason (3-500 characters) for a manual status change.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",id))).OfType<JsonObject>().FirstOrDefault();
        if(before==null||Id(before,"revision")!=req.Revision)return Resultado.Mal("Job changed. Refresh before changing status.");
        var current=Text(before,"status");
        var allowed=next switch{
            "Accepted" or "Declined"=>current=="Sent",
            "Unassigned" or "Cancelled"=>new[]{"Unassigned","Assigned","Sent","Accepted","Declined"}.Contains(current),
            "Completed"=>current is "In progress" or "In Transit",
            _=>false};
        if(!allowed||Text(before,"orderStatus") is "Completed" or "Cancelled")return Resultado.Mal("This transition is not permitted. Use SEND before acceptance; completed and cancelled work cannot be reopened here.");
        if(next is "Unassigned" or "Cancelled"&&(Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",id))>0))return Resultado.Mal("Started or ticketed jobs require an audited correction, not ordinary unassignment.");
        var patch=new JsonObject{["status"]=next,["transitionReason"]=reason};
        if(next=="Unassigned"){patch["driverId"]=null;patch["truck"]="";patch["trailer"]="";patch["releasedAt"]=null;patch["releasedBy"]=null;}
        if(next=="Completed")patch["endAt"]=DateTimeOffset.UtcNow.ToString("O");
        var after=Merge("job",before,patch);if(Validate("job",after) is {} error)return Resultado.Mal(error);
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,id_driver=CASE WHEN @clear THEN NULL ELSE id_driver END,is_legacy=false,token=CASE WHEN @revoke THEN @token ELSE token END,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("clear",next=="Unassigned"),("revoke",next is "Unassigned" or "Cancelled"),("token",Guid.NewGuid().ToString("N")),("u",user),("j",id));
        await Audit(cn,tx,"job",id,before,after,user,ip,ct,order:Id(before,"orderId"),job:id);await RecalculatePlannedTotals(cn,tx,Id(before,"orderId"),user,ct);await AutoCompleteOrder(cn,tx,Id(before,"orderId"),user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Manual transition recorded with its dispatcher and reason.");
    }
    public async Task<Resultado> AddPlannedLoad(long id,WorkspaceCommand req,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",id))).OfType<JsonObject>().FirstOrDefault();
        if(job==null||Id(job,"revision")!=req.Revision)return Resultado.Mal("Job changed. Refresh before authorizing a load.");
        if(Text(job,"status") is "Completed" or "Cancelled"||Text(job,"orderStatus") is "Completed" or "Cancelled")return Resultado.Mal("Closed work cannot receive extra planned loads.");
        var count=(int)(Number(job,"plannedLoads")??0);if(count>=10000)return Resultado.Mal("Maximum 10,000 planned loads per job.");
        var after=Merge("job",job,new(){["plannedLoads"]=count+1,["requestedLoads"]=count+1});
        await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) VALUES(@j,@s)",ct,("j",id),("s",count+1));
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("j",id),("u",user));
        await Audit(cn,tx,"job",id,job,after,user,ip,ct,order:Id(job,"orderId"),job:id);await RecalculatePlannedTotals(cn,tx,Id(job,"orderId"),user,ct);await tx.CommitAsync(ct);return Resultado.Bien("One additional load authorized and audited.");
    }
}
