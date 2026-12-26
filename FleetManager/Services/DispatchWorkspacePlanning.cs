using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    static async Task RecalculatePlannedTotals(NpgsqlConnection cn,NpgsqlTransaction tx,long orderId,string user,CancellationToken ct)
    {
        await Execute(cn,tx,"""
         UPDATE dispatch.dispatch_order o SET scheduled_loads=s.loads,
           workspace_data=o.workspace_data||jsonb_build_object('plannedLoads',s.loads,'truckCount',s.rooms,'plannedQuantity',s.quantity,'estimatedTons',s.tons,'requestedTons',COALESCE(s.tons,0)),
           revision=o.revision+1,updated_at=clock_timestamp(),updated_by=@u
         FROM (SELECT count(*)::int rooms,COALESCE(sum((data->>'plannedLoads')::int),0)::int loads,
               COALESCE(sum((data->>'requestedQuantity')::numeric),0) quantity,
               sum(CASE WHEN data->>'orderUnit'='ton' THEN (data->>'requestedQuantity')::numeric
                 WHEN data->>'orderUnit'='load' AND data->>'capacityUnit'='ton' THEN (data->>'plannedLoads')::numeric*(data->>'truckCapacity')::numeric END) tons
               FROM dispatch.job WHERE id_order=@o AND data->>'status'<>'Cancelled') s
         WHERE o.id_order=@o AND o.workspace_data ? 'truckCount'
         """,ct,("o",orderId),("u",user));
    }
    static async Task<string?> ReconcileTruckRooms(NpgsqlConnection cn,NpgsqlTransaction tx,long orderId,JsonObject order,TruckPlan plan,string user,string? ip,CancellationToken ct,bool preserveExisting=false)
    {
        var jobs=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@o AND j.data->>'status'<>'Cancelled' ORDER BY j.id_job FOR UPDATE OF j",ct,("o",orderId))).OfType<JsonObject>().ToList();
        var existingIds=jobs.Select(j=>Id(j)).ToHashSet();
        var remove=jobs.Where(j=>Text(j,"status")=="Unassigned"&&Number(j,"driverId")==null&&Text(j,"startAt")==""&&Text(j,"releasedAt")=="").OrderByDescending(j=>Id(j)).Take(Math.Max(0,jobs.Count-plan.Trucks)).ToArray();
        if(jobs.Count>plan.Trucks&&remove.Length!=jobs.Count-plan.Trucks)return "Only empty, unassigned rooms may be removed. Assigned or historical work must be preserved.";
        foreach(var job in remove){if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.fleet_dispatch_assignment WHERE job_id=@j",ct,("j",Id(job)))>0)return "A room with previous fleet assignments must be preserved. Cancel it instead.";if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",Id(job)))>0)return "A room with tickets cannot be removed.";await Audit(cn,tx,"job",Id(job),job,null,user,ip,ct,order:orderId,job:Id(job));await Execute(cn,tx,"DELETE FROM dispatch.job WHERE id_job=@j",ct,("j",Id(job)));jobs.Remove(job);}
        while(jobs.Count<plan.Trucks){
            var data=Merge("job",order,new(){["status"]="Unassigned",["driverId"]=null,["truck"]="",["trailer"]=""});
            var id=await Scalar(cn,tx,"INSERT INTO dispatch.job(id_order,id_driver,token,data,created_by,updated_by) VALUES(@o,NULL,@t,@d::jsonb,@u,@u) RETURNING id_job",ct,("o",orderId),("t",Guid.NewGuid().ToString("N")),("d",data.ToJsonString()),("u",user));
            data["id"]=id;jobs.Add(data);await Audit(cn,tx,"job",id,null,data,user,ip,ct,order:orderId,job:id);
        }
        foreach(var job in jobs){
            if(preserveExisting&&existingIds.Contains(Id(job))||Text(job,"status") is "Completed" or "Ended" or "Declined"||DispatchTruckPlan.Released(job)||Text(job,"startAt")!="")continue;
            var patch=new JsonObject{["requestedQuantity"]=plan.PerTruck,["orderUnit"]=plan.Unit,["plannedLoads"]=plan.LoadsPerTruck,["requestedLoads"]=plan.LoadsPerTruck,["running"]=plan.Running};
            if(patch.All(p=>JsonNode.DeepEquals(job[p.Key],p.Value)))continue;
            var after=Merge("job",job,patch);
            await Audit(cn,tx,"job",Id(job),job,after,user,ip,ct,order:orderId,job:Id(job));
            await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("j",Id(job)),("u",user));
            await Execute(cn,tx,"DELETE FROM dispatch.planned_load WHERE id_job=@j AND sequence>@n AND id_ticket IS NULL",ct,("j",Id(job)),("n",plan.LoadsPerTruck));
            await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @j,n FROM generate_series(1,@n) n ON CONFLICT DO NOTHING",ct,("j",Id(job)),("n",plan.LoadsPerTruck));
        }
        return null;
    }
    public async Task<Resultado> SendJobs(WorkspaceBulkJobs req,string user,string? ip,CancellationToken ct)
    {
        if(req.Jobs==null||req.Jobs.Length is <1 or >100||req.Jobs.Any(j=>j==null||j.Id<=0)||req.Jobs.Select(j=>j.Id).Distinct().Count()!=req.Jobs.Length)return Resultado.Mal("Select 1-100 distinct jobs to SEND.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var results=new JsonArray();
        foreach(var target in req.Jobs){
            var job=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",target.Id))).OfType<JsonObject>().FirstOrDefault();
            string? error=null;var already=job!=null&&DispatchTruckPlan.Released(job);
            if(job==null)error="Job not found.";
            else if(tenant?.VendorId is {} vendor&&Number(job,"vendorId")!=vendor)error="Job not found in this Vendor Fleet.";
            else if(already){results.Add(new JsonObject{["id"]=target.Id,["ok"]=true,["alreadySent"]=true});continue;}
            else if(Id(job,"revision")!=target.Revision)error="Job changed. Refresh before SEND.";
            else if(Text(job,"status")!="Assigned"||Number(job,"driverId") is not >0)error="Only Assigned jobs with a driver can be sent.";
            else if(Text(job,"orderStatus") is "Cancelled" or "Completed")error="The order is closed.";
            else if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE id_driver=@id AND is_active",ct,("id",Id(job,"driverId")))==0)error="The assigned driver is inactive.";
            else if(Number(job,"plannedLoads")==0&&Text(job,"orderUnit")!="hour")error="A reserve room with zero loads cannot be sent.";
            else {
                var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o",ct,("o",Id(job,"orderId")))).OfType<JsonObject>().Single();
                if(new[]{"pickup","delivery","material","scheduledStart"}.Any(k=>string.IsNullOrWhiteSpace(Text(job,k))&&string.IsNullOrWhiteSpace(Text(order,k))))error="Complete pickup, drop-off, material and start time before SEND.";
            }
            JsonObject? prepared=job==null?null:(JsonObject)job.DeepClone();
            if(error==null&&prepared!=null){error=await ApplyDriverDirectoryDefaults(cn,tx,prepared,new JsonObject(),job,ct);if(error==null){var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o",ct,("o",Id(job!,"orderId")))).OfType<JsonObject>().Single();error=await AssignmentConflict(cn,tx,order,prepared,target.Id,ct);}}
            if(error!=null){results.Add(new JsonObject{["id"]=target.Id,["ok"]=false,["message"]=error});continue;}
            var after=Merge("job",prepared,new(){["status"]="Sent",["releasedAt"]=DateTimeOffset.UtcNow.ToString("O"),["releasedBy"]=user,["releaseVersion"]=target.Revision+1});
            await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,is_legacy=false,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("u",user),("j",target.Id));
            await Audit(cn,tx,"job",target.Id,job,after,user,ip,ct,order:Id(job!,"orderId"),job:target.Id);
            results.Add(new JsonObject{["id"]=target.Id,["ok"]=true,["alreadySent"]=false});
        }
        await tx.CommitAsync(ct);return Resultado.Bien("SEND processed. Review the result for each selected job.",results);
    }
}
