using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> BulkJobs(WorkspaceBulkJobs req,string user,string? ip,CancellationToken ct)
    {
        if(req.Jobs==null||req.Jobs.Length is <1 or >100||req.Jobs.Any(j=>j==null||j.Id<=0)||req.Jobs.Select(j=>j.Id).Distinct().Count()!=req.Jobs.Length||req.Action is not ("cancel" or "unassign" or "edit"))return Resultado.Mal("Select 1–100 distinct jobs and a valid action.");
        if(req.Action=="edit"&&(req.Data==null||req.Data.Count==0||req.Data.Any(p=>!new[]{"customerRate","vendorRate","driverRate","rateType","customerRateType","vendorRateType","driverRateType","vendor","truck","trailer"}.Contains(p.Key))))return Resultado.Mal("Select the rates or equipment fields to change.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var changes=new List<(JsonObject Before,JsonObject After)>();
        foreach(var target in req.Jobs){
            var before=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",target.Id))).OfType<JsonObject>().FirstOrDefault();
            if(before==null||Id(before,"revision")!=target.Revision)return Resultado.Mal("A selected job changed. Refresh and select the jobs again. No changes were saved.");
            if(Text(before,"orderStatus") is "Completed" or "Cancelled")return Resultado.Mal("Closed orders cannot be changed by a bulk action.");
            if(req.Action is "cancel" or "unassign"){
                if(Text(before,"status") is not ("Assigned" or "Accepted")||Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",target.Id))>0)return Resultado.Mal("Started, completed or ticketed jobs cannot be cancelled or unassigned in bulk. No changes were saved.");
            }
            var patch=req.Action=="edit"?(JsonObject)req.Data!.DeepClone():new JsonObject{["status"]=req.Action=="unassign"?"Unassigned":"Cancelled"};
            patch["workApproved"]=false;patch["payableApproved"]=false;patch["receivableApproved"]=false;
            var after=Merge("job",before,patch);
            if(Validate("job",after) is {} error)return Resultado.Mal(error);
            changes.Add((before,after));
        }
        foreach(var (before,after) in changes){
            await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u,token=CASE WHEN @revoke THEN @token ELSE token END WHERE id_job=@j",ct,("d",after.ToJsonString()),("u",user),("j",Id(before)),("revoke",req.Action is "unassign" or "cancel"),("token",Guid.NewGuid().ToString("N")));
            if(Flag(before,"legacy"))await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status=@s,token=CASE WHEN @revoke THEN @token ELSE token END WHERE id_order=@o",ct,("s",req.Action=="unassign"?"Assigned":Text(after,"status")),("o",Id(before,"orderId")),("revoke",req.Action is "unassign" or "cancel"),("token",Guid.NewGuid().ToString("N")));
            await Audit(cn,tx,"job",Id(before),before,after,user,ip,ct,order:Id(before,"orderId"),job:Id(before));
        }
        await tx.CommitAsync(ct);return Resultado.Bien($"{changes.Count} job(s) updated. Previous assignments and changes remain in history.");
    }
}
