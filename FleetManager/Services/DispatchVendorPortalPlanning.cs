using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> VendorPlanning(long orderId,WorkspaceCommand request,string actor,string? ip,CancellationToken ct){
        if(tenant?.VendorId is not {} vendor)return Resultado.Mal("This planning action is only available in the Vendor Fleet workspace.");
        if(request.Data.Count!=2||request.Data.Any(p=>p.Key is not ("truckCount" or "quantityPerTruck")))return Resultado.Mal("Only Number of Trucks and Quantity per Truck can be changed.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o FOR UPDATE OF o",ct,("o",orderId))).OfType<JsonObject>().SingleOrDefault();
        var own=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@o AND j.data->>'vendorId'=@v ORDER BY j.id_job FOR UPDATE OF j",ct,("o",orderId),("v",vendor.ToString()))).OfType<JsonObject>().ToList();
        if(order==null||own.Count==0)return Resultado.Mal("Order not found in this Vendor Fleet.");
        if(Id(order,"revision")!=request.Revision)return Resultado.Mal("Order changed. Refresh before updating your fleet allocation.");
        if(Text(order,"status") is "Completed" or "Cancelled" or "Ended")return Resultado.Mal("This order is closed.");
        var active=own.Where(j=>Text(j,"status")!="Cancelled").ToList();var template=active.FirstOrDefault();if(template==null)return Resultado.Mal("This fleet allocation is cancelled.");
        var calculation=DispatchTruckPlan.Calculate(new(){["truckCount"]=request.Data["truckCount"]?.DeepClone(),["quantityPerTruck"]=request.Data["quantityPerTruck"]?.DeepClone(),["orderUnit"]=Text(template,"orderUnit")==""?"load":Text(template,"orderUnit"),["capacityUnit"]=Text(template,"capacityUnit")==""?"ton":Text(template,"capacityUnit"),["truckCapacity"]=template["truckCapacity"]?.DeepClone(),["running"]=Flag(template,"running")});
        if(calculation.Error!=null)return Resultado.Mal(calculation.Error);var plan=calculation.Plan!;
        var total=await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job WHERE id_order=@o AND data->>'status'<>'Cancelled' AND COALESCE(data->>'vendorId','')<>@v",ct,("o",orderId),("v",vendor.ToString()));
        if(total+plan.Trucks>100)return Resultado.Mal("The complete order cannot exceed 100 trucks.");
        var otherLoads=await Scalar(cn,tx,"SELECT COALESCE(sum((data->>'plannedLoads')::int),0) FROM dispatch.job WHERE id_order=@o AND data->>'status'<>'Cancelled' AND COALESCE(data->>'vendorId','')<>@v",ct,("o",orderId),("v",vendor.ToString()));
        if(otherLoads+plan.TotalLoads>10000)return Resultado.Mal("The complete order cannot exceed 10,000 planned loads.");
        var removals=active.Where(j=>Text(j,"status")=="Unassigned"&&Number(j,"driverId")==null&&Text(j,"startAt")==""&&Text(j,"releasedAt")=="").OrderByDescending(j=>Id(j)).Take(Math.Max(0,active.Count-plan.Trucks)).ToArray();
        if(active.Count>plan.Trucks&&removals.Length!=active.Count-plan.Trucks)return Resultado.Mal("Only empty jobs in your Vendor Fleet can be removed. Unassign drivers first.");
        foreach(var job in active){
            var occupied=await Scalar(cn,tx,"SELECT GREATEST(count(*),COALESCE(max(load_no),0)) FROM dispatch.ticket WHERE id_job=@j AND status<>'Voided'",ct,("j",Id(job)));
            if(removals.Contains(job)&&occupied>0||!removals.Contains(job)&&plan.LoadsPerTruck<occupied)return Resultado.Mal("The allocation must preserve existing tickets and their load sequence.");
        }
        foreach(var before in removals){
            var after=Merge("job",before,new(){["status"]="Cancelled"});await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,token=@t,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("t",Guid.NewGuid().ToString("N")),("u",actor),("j",Id(before)));await Audit(cn,tx,"job",Id(before),before,after,actor,ip,ct,order:orderId,job:Id(before));active.Remove(before);
        }
        while(active.Count<plan.Trucks){
            var after=Merge("job",template,new(){["driverId"]=null,["status"]="Unassigned",["truckId"]=null,["trailerId"]=null,["truck"]="",["trailer"]="",["vendorId"]=vendor,["vendor"]=Text(template,"vendor"),["startAt"]=null,["endAt"]=null,["releasedAt"]=null,["releasedBy"]=null,["workApproved"]=false,["payableApproved"]=false,["receivableApproved"]=false,["phaseHours"]=new JsonArray(),["breakMinutes"]=0,["pauseMinutes"]=0,["pausedAt"]=null,["releaseVersion"]=0});
            var id=await Scalar(cn,tx,"INSERT INTO dispatch.job(id_order,id_driver,token,data,is_legacy,created_by,updated_by) VALUES(@o,NULL,@t,@d::jsonb,false,@u,@u) RETURNING id_job",ct,("o",orderId),("t",Guid.NewGuid().ToString("N")),("d",after.ToJsonString()),("u",actor));
            await Audit(cn,tx,"job",id,null,after,actor,ip,ct,order:orderId,job:id);after["id"]=id;active.Add(after);
        }
        foreach(var before in active){
            var after=Merge("job",before,new(){["requestedQuantity"]=plan.PerTruck,["plannedLoads"]=plan.LoadsPerTruck,["requestedLoads"]=plan.LoadsPerTruck});
            await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j AND data->>'vendorId'=@v",ct,("d",after.ToJsonString()),("u",actor),("j",Id(before)),("v",vendor.ToString()));
            await Execute(cn,tx,"DELETE FROM dispatch.planned_load WHERE id_job=@j AND sequence>@n AND id_ticket IS NULL",ct,("j",Id(before)),("n",plan.LoadsPerTruck));
            await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @j,n FROM generate_series(1,@n) n ON CONFLICT DO NOTHING",ct,("j",Id(before)),("n",plan.LoadsPerTruck));
            await Audit(cn,tx,"job",Id(before),before,after,actor,ip,ct,order:orderId,job:Id(before));
        }
        await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET workspace_data=workspace_data||jsonb_build_object('truckCount',0) WHERE id_order=@o AND NOT (workspace_data ? 'truckCount')",ct,("o",orderId));
        await RecalculatePlannedTotals(cn,tx,orderId,actor,ct);await tx.CommitAsync(ct);return Resultado.Bien("Your Vendor Fleet truck count and quantity were updated.");
    }
}
