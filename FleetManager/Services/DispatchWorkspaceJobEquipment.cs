using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> SaveJobEquipment(long jobId,WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        if(request.Id!=null&&request.Id!=jobId)return Resultado.Mal("Job reference does not match.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@id FOR UPDATE OF j",ct,("id",jobId))).OfType<JsonObject>().SingleOrDefault();
        if(before==null||Id(before,"revision")!=request.Revision)return Resultado.Mal("Job changed. Refresh before saving equipment.");
        var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@id",ct,("id",Id(before,"orderId")))).OfType<JsonObject>().SingleOrDefault();
        if(order==null||Text(order,"status") is "Cancelled" or "Completed")return Resultado.Mal("Equipment cannot be changed on a closed order.");
        var ticketed=await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@id",ct,("id",jobId))>0;
        var equipment=await ReadEquipment(cn,tx,ct);
        var (after,error)=DispatchJobEquipment.Apply(before,request.Data,equipment,ticketed);
        if(error!=null)return Resultado.Mal(error);
        if(new[]{"equipmentType","truckId","trailerId","truck","trailer"}.All(k=>JsonNode.DeepEquals(before[k],after![k])))return Resultado.Bien("Equipment is unchanged.",new{id=jobId});
        if(Number(after!,"driverId")>0&&await ApplyDriverDirectoryDefaults(cn,tx,after!,request.Data,before,ct) is {} driverError)return Resultado.Mal(driverError);
        if(await AssignmentConflict(cn,tx,order,after!,jobId,ct) is {} conflict)return Resultado.Mal(conflict);
        if(DispatchTruckPlan.Released(before)){
            after!["status"]=Number(before,"driverId")>0?"Assigned":"Unassigned";
            after["releasedAt"]=null;after["releasedBy"]=null;
        }
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@data::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@user WHERE id_job=@id",ct,
            ("data",after!.ToJsonString()),("user",user),("id",jobId));
        if(Flag(before,"legacy")&&Text(before,"status")!=Text(after,"status"))
            await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status=@status WHERE id_order=@id",ct,("status",Text(after,"status")),("id",Id(order)));
        await Audit(cn,tx,"job",jobId,before,after,user,ip,ct,project:(long?)Number(order,"projectId"),order:Id(order),job:jobId);
        await tx.CommitAsync(ct);return Resultado.Bien("Job equipment saved. Use SEND to release an assigned job.",new{id=jobId});
    }
}
