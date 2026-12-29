using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    internal static JsonObject VendorAllocationLimit(JsonObject order,long vendor,IEnumerable<JsonObject> jobs)=>order["vendorAllocationLimits"]?[vendor.ToString()] as JsonObject ?? new JsonObject{["loads"]=jobs.Where(j=>Text(j,"status")!="Cancelled").Sum(j=>Number(j,"plannedLoads")??Number(j,"requestedLoads")??0),["quantity"]=jobs.Where(j=>Text(j,"status")!="Cancelled").Sum(j=>Number(j,"requestedQuantity")??Number(j,"requestedLoads")??0)};
    // Older allocations have no stored ceiling. Recover the owner's assignment snapshot,
    // excluding rooms cloned by a vendor redistribution (those have no before snapshot).
    static async Task<JsonObject> ReadVendorAllocationLimit(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject order,long vendor,IEnumerable<JsonObject> own,CancellationToken ct){
        if(order["vendorAllocationLimits"]?[vendor.ToString()] is JsonObject stored)return stored;
        var snapshots=await Rows(cn,tx,"""
            SELECT (detail::jsonb->'after')::text FROM (
              SELECT DISTINCT ON(entity_id) entity_id,detail,id FROM dispatch.change_log
              WHERE entity='workspace_job' AND order_id=@o AND EXISTS(SELECT 1 FROM dispatch.job j WHERE j.id_job=entity_id AND j.id_order=@o AND j.data->>'vendorId'=@v) AND jsonb_typeof(detail::jsonb->'before')='object'
                AND detail::jsonb->'after'->>'vendorId'=@v AND COALESCE(detail::jsonb->'before'->>'vendorId','')<>@v
              ORDER BY entity_id,id DESC) assigned
            """,ct,("o",Id(order)),("v",vendor.ToString()));
        return snapshots.Count>0?VendorAllocationLimit(new(),vendor,snapshots.OfType<JsonObject>()):VendorAllocationLimit(order,vendor,own);
    }
    static async Task RefreshFleetAllocationLimits(NpgsqlConnection cn,NpgsqlTransaction tx,long orderId,IEnumerable<long>? vendors,CancellationToken ct){
        var rows=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@o",ct,("o",orderId))).OfType<JsonObject>().ToArray();
        var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o",ct,("o",orderId))).OfType<JsonObject>().Single();
        var limits=order["vendorAllocationLimits"]?.DeepClone() as JsonObject??new();
        foreach(var vendor in (vendors??rows.Select(j=>(long)(Number(j,"vendorId")??0))).Where(v=>v>0).Distinct())limits[vendor.ToString()]=VendorAllocationLimit(new(),vendor,rows.Where(j=>Number(j,"vendorId")==vendor));
        await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET workspace_data=jsonb_set(workspace_data,'{vendorAllocationLimits}',@limits::jsonb) WHERE id_order=@o",ct,("o",orderId),("limits",limits.ToJsonString()));
    }
    public async Task<Resultado> VendorPlanning(long orderId,WorkspaceCommand request,string actor,string? ip,CancellationToken ct){
        if(tenant?.VendorId is not {} vendor)return Resultado.Mal("This planning action is only available in the Vendor Fleet workspace.");
        if(!request.Data.ContainsKey("truckCount")||!request.Data.ContainsKey("quantityPerTruck")||request.Data.Any(p=>p.Key is not ("truckCount" or "quantityPerTruck" or "quantities")))return Resultado.Mal("Only truck count and the quantities allocated to your trucks can be changed.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o FOR UPDATE OF o",ct,("o",orderId))).OfType<JsonObject>().SingleOrDefault();
        var own=(await Rows(cn,tx,JobSelect+" WHERE j.id_order=@o AND j.data->>'vendorId'=@v ORDER BY j.id_job FOR UPDATE OF j",ct,("o",orderId),("v",vendor.ToString()))).OfType<JsonObject>().ToList();
        if(order==null||own.Count==0)return Resultado.Mal("Order not found in this Vendor Fleet.");
        if(Id(order,"revision")!=request.Revision)return Resultado.Mal("Order changed. Refresh before updating your fleet allocation.");
        if(Text(order,"status") is "Completed" or "Cancelled" or "Ended")return Resultado.Mal("This order is closed.");
        var active=own.Where(j=>Text(j,"status")!="Cancelled").ToList();var template=active.FirstOrDefault();if(template==null)return Resultado.Mal("This fleet allocation is cancelled.");
        var count=Number(request.Data,"truckCount");if(count is not >0 or >100||count!=decimal.Truncate(count.Value))return Resultado.Mal("Number of Trucks must be a whole number from 1 to 100.");var trucks=(int)count.Value;
        if(request.Data.ContainsKey("quantities")&&(request.Data["quantities"] is not JsonArray quantities||quantities.Count!=trucks))return Resultado.Mal("Provide exactly one quantity for each truck.");
        var plans=new List<TruckPlan>();
        for(var index=0;index<trucks;index++){
            var quantity=request.Data["quantities"] is JsonArray entries?entries[index]:request.Data["quantityPerTruck"];
            var calculation=DispatchTruckPlan.Calculate(new(){["truckCount"]=1,["quantityPerTruck"]=quantity?.DeepClone(),["orderUnit"]=Text(template,"orderUnit")==""?"load":Text(template,"orderUnit"),["capacityUnit"]=Text(template,"capacityUnit")==""?"ton":Text(template,"capacityUnit"),["truckCapacity"]=template["truckCapacity"]?.DeepClone(),["running"]=Flag(template,"running")});
            if(calculation.Error!=null)return Resultado.Mal($"Truck {index+1}: {calculation.Error}");plans.Add(calculation.Plan!);
        }
        var totalLoads=plans.Sum(p=>p.TotalLoads);var totalQuantity=plans.Sum(p=>p.TotalQuantity);
        var limit=await ReadVendorAllocationLimit(cn,tx,order,vendor,own,ct);
        if(totalLoads>(Number(limit,"loads")??0)||totalQuantity>(Number(limit,"quantity")??0))return Resultado.Mal($"Your Vendor Fleet was allocated {Number(limit,"loads")??0} loads. The sum of all truck quantities must not exceed the allocated total.");
        var total=await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job WHERE id_order=@o AND data->>'status'<>'Cancelled' AND COALESCE(data->>'vendorId','')<>@v",ct,("o",orderId),("v",vendor.ToString()));
        if(total+trucks>100)return Resultado.Mal("The complete order cannot exceed 100 trucks.");
        var otherLoads=await Scalar(cn,tx,"SELECT COALESCE(sum((data->>'plannedLoads')::int),0) FROM dispatch.job WHERE id_order=@o AND data->>'status'<>'Cancelled' AND COALESCE(data->>'vendorId','')<>@v",ct,("o",orderId),("v",vendor.ToString()));
        if(otherLoads+totalLoads>10000)return Resultado.Mal("The complete order cannot exceed 10,000 planned loads.");
        // Reducing a plan removes unused slots, not actual driver jobs. Preserve
        // execution/assignment history even if a driver was later unassigned.
        var unusedIds=(await Rows(cn,tx,"""
            SELECT jsonb_build_object('id',j.id_job)::text FROM dispatch.job j
            WHERE j.id_order=@o AND j.data->>'vendorId'=@v AND j.id_driver IS NULL
              AND j.data->>'status'='Unassigned'
              AND COALESCE(j.data->>'startAt','')='' AND COALESCE(j.data->>'endAt','')=''
              AND COALESCE(j.data->>'releasedAt','')=''
              AND NOT EXISTS(SELECT 1 FROM dispatch.fleet_dispatch_assignment f WHERE f.job_id=j.id_job)
              AND NOT EXISTS(SELECT 1 FROM dispatch.ticket t WHERE t.id_job=j.id_job)
              AND NOT EXISTS(SELECT 1 FROM dispatch.message m WHERE m.id_job=j.id_job)
              AND NOT EXISTS(SELECT 1 FROM dispatch.location l WHERE l.id_job=j.id_job)
              AND NOT EXISTS(SELECT 1 FROM dispatch.driver_assignment_event e WHERE e.id_job=j.id_job)
              AND NOT EXISTS(SELECT 1 FROM dispatch.change_log h WHERE h.entity='workspace_job' AND h.entity_id=j.id_job
                  AND (COALESCE(h.detail::jsonb->'before'->>'driverId','') NOT IN ('','0')
                    OR COALESCE(h.detail::jsonb->'after'->>'driverId','') NOT IN ('','0')))
            """,ct,("o",orderId),("v",vendor.ToString()))).OfType<JsonObject>().Select(j=>Id(j)).ToHashSet();
        var removals=active.Where(j=>unusedIds.Contains(Id(j))).OrderByDescending(j=>Id(j)).Take(Math.Max(0,active.Count-trucks)).ToArray();
        if(active.Count>trucks&&removals.Length!=active.Count-trucks)return Resultado.Mal("Only unused planning slots can be removed. Assigned, released or historical jobs must be preserved.");
        var retained=active.Except(removals).ToArray();
        foreach(var job in active){
            var occupied=await Scalar(cn,tx,"SELECT GREATEST(count(*),COALESCE(max(load_no),0)) FROM dispatch.ticket WHERE id_job=@j AND status<>'Voided'",ct,("j",Id(job)));
            if(removals.Contains(job)&&occupied>0||!removals.Contains(job)&&plans[Array.IndexOf(retained,job)].LoadsPerTruck<occupied)return Resultado.Mal("The allocation must preserve existing tickets and their load sequence.");
        }
        foreach(var before in removals){
            await Audit(cn,tx,"job",Id(before),before,null,actor,ip,ct,order:orderId,job:Id(before));
            await Execute(cn,tx,"DELETE FROM dispatch.job WHERE id_job=@j AND id_order=@o AND data->>'vendorId'=@v",ct,("j",Id(before)),("o",orderId),("v",vendor.ToString()));
            active.Remove(before);
        }
        while(active.Count<trucks){
            var after=Merge("job",template,new(){["driverId"]=null,["status"]="Unassigned",["truckId"]=null,["trailerId"]=null,["truck"]="",["trailer"]="",["vendorId"]=vendor,["vendor"]=Text(template,"vendor"),["startAt"]=null,["endAt"]=null,["releasedAt"]=null,["releasedBy"]=null,["workApproved"]=false,["payableApproved"]=false,["receivableApproved"]=false,["phaseHours"]=new JsonArray(),["breakMinutes"]=0,["pauseMinutes"]=0,["pausedAt"]=null,["releaseVersion"]=0});
            after["historicalSnapshot"]=null;after["equipmentId"]=null;after["carrierAccountId"]=null;
            var id=await Scalar(cn,tx,"INSERT INTO dispatch.job(id_order,id_driver,token,data,is_legacy,created_by,updated_by) VALUES(@o,NULL,@t,@d::jsonb,false,@u,@u) RETURNING id_job",ct,("o",orderId),("t",Guid.NewGuid().ToString("N")),("d",after.ToJsonString()),("u",actor));
            await Audit(cn,tx,"job",id,null,after,actor,ip,ct,order:orderId,job:id);after["id"]=id;active.Add(after);
        }
        for(var index=0;index<active.Count;index++){
            var before=active[index];var plan=plans[index];
            var after=Merge("job",before,new(){["requestedQuantity"]=plan.PerTruck,["plannedLoads"]=plan.LoadsPerTruck,["requestedLoads"]=plan.LoadsPerTruck});
            await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j AND data->>'vendorId'=@v",ct,("d",after.ToJsonString()),("u",actor),("j",Id(before)),("v",vendor.ToString()));
            await Execute(cn,tx,"DELETE FROM dispatch.planned_load WHERE id_job=@j AND sequence>@n AND id_ticket IS NULL",ct,("j",Id(before)),("n",plan.LoadsPerTruck));
            await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @j,n FROM generate_series(1,@n) n ON CONFLICT DO NOTHING",ct,("j",Id(before)),("n",plan.LoadsPerTruck));
            await Audit(cn,tx,"job",Id(before),before,after,actor,ip,ct,order:orderId,job:Id(before));
        }
        await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET workspace_data=workspace_data||jsonb_build_object('truckCount',0) WHERE id_order=@o AND NOT (workspace_data ? 'truckCount')",ct,("o",orderId));
        var limits=order["vendorAllocationLimits"]?.DeepClone() as JsonObject??new();limits[vendor.ToString()]=limit.DeepClone();
        await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET workspace_data=jsonb_set(workspace_data,'{vendorAllocationLimits}',@limits::jsonb) WHERE id_order=@o",ct,("o",orderId),("limits",limits.ToJsonString()));
        await RecalculatePlannedTotals(cn,tx,orderId,actor,ct);await tx.CommitAsync(ct);return Resultado.Bien("Your Vendor Fleet truck count and quantity were updated.");
    }
}
