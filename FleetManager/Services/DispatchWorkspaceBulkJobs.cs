using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> BulkJobs(WorkspaceBulkJobs req,string user,string? ip,CancellationToken ct)
    {
        if(req.Jobs==null||req.Jobs.Length is <1 or >100||req.Jobs.Any(j=>j==null||j.Id<=0)||req.Jobs.Select(j=>j.Id).Distinct().Count()!=req.Jobs.Length||req.Action is not ("cancel" or "unassign" or "edit"))return Resultado.Mal("Select 1–100 distinct jobs and a valid action.");
        if(req.Action=="edit"&&(req.Data==null||req.Data.Count==0||req.Data.Any(p=>!new[]{"customerRate","vendorRate","driverRate","rateType","customerRateType","vendorRateType","driverRateType","vendor","truck","trailer","scheduledStart","requestedQuantity","running","material","driverNotes","pickup","delivery","equipmentType"}.Contains(p.Key))))return Resultado.Mal("Select the rates or equipment fields to change.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        JsonObject? selectedVendor=null;
        if(req.Action=="edit"&&Text(req.Data!,"vendor")!=""){
            var accounts=await ReadAccounts(cn,tx,ct);
            selectedVendor=accounts.OfType<JsonObject>().SingleOrDefault(a=>!Flag(a,"deleted")&&Text(a,"status")=="Active"&&DispatchAccount.IsFleet(a)&&Text(a,"name")==Text(req.Data!,"vendor"));
            if(selectedVendor==null)return Resultado.Mal("Select an active Vendors Fleet account from Settings / Vendors Fleet.");
        }
        var changes=new List<(JsonObject Before,JsonObject After)>();
        foreach(var target in req.Jobs){
            var before=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j FOR UPDATE OF j",ct,("j",target.Id))).OfType<JsonObject>().FirstOrDefault();
            if(before==null||Id(before,"revision")!=target.Revision)return Resultado.Mal("A selected job changed. Refresh and select the jobs again. No changes were saved.");
            if(Number(before,"assignedCompanyId")>0)return Resultado.Mal(CompanyAssignedError);
            if(req.Action=="unassign"&&Text(before,"orderStatus") is ("Completed" or "Cancelled")||req.Action=="edit"&&Text(before,"orderStatus")=="Cancelled")return Resultado.Mal("Closed orders cannot be changed by a bulk action.");
            if(req.Action=="cancel"&&Text(before,"status")=="Cancelled")continue;
            if(req.Action=="unassign"){
                if(Text(before,"status") is not ("Unassigned" or "Assigned" or "Sent" or "Accepted" or "Declined")||Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",target.Id))>0)return Resultado.Mal("Started, completed or ticketed jobs cannot be unassigned in bulk. No changes were saved.");
            }
            var keepExecutionState=req.Action=="edit"&&(Text(before,"status") is "Completed" or "Cancelled" or "Ended" or "Declined"||Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE id_job=@j",ct,("j",target.Id))>0);
            var patch=req.Action=="edit"?(JsonObject)req.Data!.DeepClone():new JsonObject{["status"]=req.Action=="unassign"?"Unassigned":"Cancelled"};
            if(req.Action=="unassign"){patch["driverId"]=null;patch["truckId"]=null;patch["trailerId"]=null;patch["vendorId"]=null;patch["vendor"]="";patch["truck"]="";patch["trailer"]="";}
            if(req.Action=="unassign"||req.Action=="edit"&&!keepExecutionState&&DispatchTruckPlan.Released(before)){patch["releasedAt"]=null;patch["releasedBy"]=null;if(req.Action=="edit")patch["status"]="Assigned";}
            patch["workApproved"]=false;patch["payableApproved"]=false;patch["receivableApproved"]=false;
            var after=Merge("job",before,patch);
            if(req.Action=="edit"&&req.Data!.ContainsKey("vendor"))after["vendorId"]=selectedVendor==null?null:JsonValue.Create(Id(selectedVendor));
            if(req.Action=="edit"&&req.Data!.ContainsKey("requestedQuantity")&&Text(after,"orderUnit")!=""){
                var calculation=DispatchTruckPlan.Calculate(new(){["truckCount"]=1,["quantityPerTruck"]=after["requestedQuantity"]?.DeepClone(),["truckCapacity"]=after["truckCapacity"]?.DeepClone(),["orderUnit"]=Text(after,"orderUnit"),["capacityUnit"]=Text(after,"capacityUnit")});
                if(calculation.Error!=null)return Resultado.Mal(calculation.Error);
                var occupied=await Scalar(cn,tx,"SELECT GREATEST(count(*),COALESCE(max(load_no),0)) FROM dispatch.ticket WHERE id_job=@j AND status<>'Voided'",ct,("j",target.Id));
                if(calculation.Plan!.LoadsPerTruck<occupied)return Resultado.Mal("The load target cannot be below the number or sequence of existing active tickets.");
                after["plannedLoads"]=calculation.Plan.LoadsPerTruck;after["requestedLoads"]=calculation.Plan.LoadsPerTruck;
            }
            if(Validate("job",after) is {} error)return Resultado.Mal(error);
            changes.Add((before,after));
        }
        foreach(var (before,after) in changes){
            await Execute(cn,tx,"UPDATE dispatch.job SET id_driver=CASE WHEN @clear THEN NULL ELSE id_driver END,is_legacy=false,data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u,token=CASE WHEN @revoke THEN @token ELSE token END WHERE id_job=@j",ct,("clear",req.Action=="unassign"),("d",after.ToJsonString()),("u",user),("j",Id(before)),("revoke",req.Action is "unassign" or "cancel"),("token",Guid.NewGuid().ToString("N")));
            if(req.Action=="edit"&&Number(after,"plannedLoads")!=Number(before,"plannedLoads")){
                await Execute(cn,tx,"DELETE FROM dispatch.planned_load WHERE id_job=@j AND id_ticket IS NULL",ct,("j",Id(before)));
                await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @j,n FROM generate_series(1,@n) n ON CONFLICT DO NOTHING",ct,("j",Id(before)),("n",(int)(Number(after,"plannedLoads")??0)));
            }
            if(Flag(before,"legacy"))await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status=@s,token=CASE WHEN @revoke THEN @token ELSE token END WHERE id_order=@o",ct,("s",req.Action=="unassign"?"Assigned":Text(after,"status")),("o",Id(before,"orderId")),("revoke",req.Action is "unassign" or "cancel"),("token",Guid.NewGuid().ToString("N")));
            await Audit(cn,tx,"job",Id(before),before,after,user,ip,ct,order:Id(before,"orderId"),job:Id(before));
        }
        if(req.Action=="edit")foreach(var (before,after) in changes){
            var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o",ct,("o",Id(before,"orderId")))).OfType<JsonObject>().Single();
            if(Number(after,"driverId")>0&&await ApplyDriverDirectoryDefaults(cn,tx,after,req.Data??new(),before,ct) is {} directoryError)return Resultado.Mal(directoryError);
            if(await AssignmentConflict(cn,tx,order,after,Id(before),ct) is {} conflictError)return Resultado.Mal(conflictError);
        }
        foreach(var order in changes.Select(c=>Id(c.Before,"orderId")).Distinct()){
            if(req.Action!="edit"||req.Data!.ContainsKey("vendor")||req.Data.ContainsKey("requestedQuantity"))await RefreshFleetAllocationLimits(cn,tx,order,changes.Where(c=>Id(c.Before,"orderId")==order).SelectMany(c=>new[]{(long)(Number(c.Before,"vendorId")??0),(long)(Number(c.After,"vendorId")??0)}),ct);
            await RecalculatePlannedTotals(cn,tx,order,user,ct);
        }
        await tx.CommitAsync(ct);return Resultado.Bien($"{changes.Count} job(s) updated. Previous assignments and changes remain in history.");
    }
}
