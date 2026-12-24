using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    const string CompanyAssignedError="This job is assigned to another company. Manage it in that company or recall the company assignment first.";
    public async Task<JsonArray> DispatchCompanies(CancellationToken ct){
        await using var scoped=await Open(ct);var company=await Scalar(scoped,null,"SELECT COALESCE(NULLIF(current_setting('app.company_id',true),'')::bigint,1)",ct);
        // Directory projection only. No users, equipment or financial records cross this boundary.
        await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);
        return await Rows(cn,null,"SELECT jsonb_build_object('id',company_id,'name',name,'code',slug)::text FROM dispatch.company WHERE status='Active' AND company_id<>@c ORDER BY name",ct,("c",company));
    }
    public async Task<Resultado> AssignCompanyJob(long jobId,long targetCompany,int revision,string actor,string? ip,CancellationToken ct){
        await using var scoped=await Open(ct);var sourceCompany=await Scalar(scoped,null,"SELECT COALESCE(NULLIF(current_setting('app.company_id',true),'')::bigint,1)",ct);
        if(targetCompany<=0||targetCompany==sourceCompany)return Resultado.Mal("Select another active company.");
        // Resolve the source through tenant RLS before opening the limited cross-company transaction.
        if(await Scalar(scoped,null,"SELECT count(*) FROM dispatch.job WHERE id_job=@j",ct,("j",jobId))!=1)return Resultado.Mal("Job not found in this company.");
        await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        await Execute(cn,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",sourceCompany.ToString()));
        var before=(await Rows(cn,tx,JobSelect+" WHERE j.company_id=@c AND j.id_job=@j FOR UPDATE OF j",ct,("c",sourceCompany),("j",jobId))).OfType<JsonObject>().SingleOrDefault();
        if(before==null||Id(before,"revision")!=revision)return Resultado.Mal("Job changed. Refresh before assigning a company.");
        if(Number(before,"assignedCompanyId")>0)return Resultado.Mal("This job already has a company assignment.");
        if(Number(before,"driverId")>0||Text(before,"status")!="Unassigned"||Text(before,"startAt")!=""||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE company_id=@c AND id_job=@j",ct,("c",sourceCompany),("j",jobId))>0)return Resultado.Mal("Select an empty, unassigned job for the company.");
        var sourceOrder=(await Rows(cn,tx,OrderSelect+" WHERE o.company_id=@c AND o.id_order=@o FOR UPDATE OF o",ct,("c",sourceCompany),("o",Id(before,"orderId")))).OfType<JsonObject>().Single();
        if(Text(sourceOrder,"status") is "Completed" or "Cancelled" or "Ended")return Resultado.Mal("Closed orders cannot be assigned to a company.");
        if(Number(sourceOrder,"incomingSourceCompanyId")>0)return Resultado.Mal("Assign received company work to your own drivers.");
        var companies=await Rows(cn,tx,"SELECT jsonb_build_object('id',company_id,'name',name)::text FROM dispatch.company WHERE company_id IN (@s,@t) AND status='Active' FOR SHARE",ct,("s",sourceCompany),("t",targetCompany));
        var source=companies.OfType<JsonObject>().SingleOrDefault(c=>Id(c)==sourceCompany);var target=companies.OfType<JsonObject>().SingleOrDefault(c=>Id(c)==targetCompany);
        if(source==null||target==null)return Resultado.Mal("Both companies must be active.");
        // Share operational fields explicitly, without customer rates, private notes, contacts or credentials.
        var data=new JsonObject();
        foreach(var key in new[]{"name","serviceDate","scheduledStart","material","pickup","delivery","pickupAddress","deliveryAddress","pickupLatitude","pickupLongitude","deliveryLatitude","deliveryLongitude","pickupRadiusMeters","deliveryRadiusMeters","pickupFence","deliveryFence","geofenceDelaySeconds","instructions","driverNotes","equipmentType","orderUnit","capacityUnit","truckCapacity","quantityPerTruck","running","jobTimeHours","cycleTimeMinutes","distanceMiles"}){
            if((before[key]??sourceOrder[key]) is {} value)data[key]=value.DeepClone();
        }
        data["incomingSourceCompanyId"]=sourceCompany;data["incomingSourceCompanyName"]=Text(source,"name");data["incomingSourceOrderId"]=Id(sourceOrder);data["incomingSourceOrderNo"]=Text(sourceOrder,"orderNo");data["customer"]=Text(source,"name");data["status"]="Assigned";data["truckCount"]=1;
        // The receiving company's receivable is the sender's agreed vendor rate only.
        data["customerRate"]=Number(before,"vendorRate")??0;data["customerRateType"]=RateBasis(before,"vendorRate");data["vendorRate"]=0;data["driverRate"]=0;data["vendorRatePending"]=true;data["driverRatePending"]=true;data["rateType"]=RateBasis(before,"vendorRate");
        var existing=(await Rows(cn,tx,OrderSelect+" WHERE o.company_id=@c AND o.workspace_data->>'incomingSourceCompanyId'=@s AND o.workspace_data->>'incomingSourceOrderId'=@o AND o.status NOT IN ('Cancelled','Completed') ORDER BY o.id_order LIMIT 1 FOR UPDATE OF o",ct,("c",targetCompany),("s",sourceCompany.ToString()),("o",Id(sourceOrder).ToString()))).OfType<JsonObject>().SingleOrDefault();
        await Execute(cn,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",targetCompany.ToString()));
        var loads=(int)(Number(before,"plannedLoads")??Number(before,"requestedLoads")??1);long order;
        if(existing==null){
            order=await Scalar(cn,tx,"INSERT INTO dispatch.dispatch_order(company_id,pickup,delivery,material,pickup_time,scheduled_loads,rate_type,freight_rate,status,token,instructions,workspace_data,created_by,updated_by) VALUES(@c,@p,@d,@m,@time,@loads,@unit,0,'Assigned',@token,@ins,@data::jsonb,@u,@u) RETURNING id_order",ct,("c",targetCompany),("p",Text(data,"pickup")),("d",Text(data,"delivery")),("m",Text(data,"material")),("time",Text(data,"scheduledStart")),("loads",loads),("unit",RateBasis(before,"vendorRate")),("token",Guid.NewGuid().ToString("N")),("ins",Text(data,"instructions")),("data",data.ToJsonString()),("u",actor));
            await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET order_no='ORD-'||lpad(id_order::text,6,'0') WHERE company_id=@c AND id_order=@o",ct,("c",targetCompany),("o",order));
            await Audit(cn,tx,"order",order,null,data,actor,ip,ct,order:order);
        }else order=Id(existing);
        var jobData=(JsonObject)data.DeepClone();jobData["status"]="Unassigned";jobData["requestedQuantity"]=before["requestedQuantity"]?.DeepClone()??JsonValue.Create(1);jobData["plannedLoads"]=loads;jobData["requestedLoads"]=loads;jobData["incomingSourceJobId"]=jobId;
        var job=await Scalar(cn,tx,"INSERT INTO dispatch.job(company_id,id_order,id_driver,token,data,is_legacy,created_by,updated_by) VALUES(@c,@o,NULL,@token,@data::jsonb,false,@u,@u) RETURNING id_job",ct,("c",targetCompany),("o",order),("token",Guid.NewGuid().ToString("N")),("data",jobData.ToJsonString()),("u",actor));
        await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @j,n FROM generate_series(1,@n) n",ct,("j",job),("n",loads));
        await Audit(cn,tx,"job",job,null,jobData,actor,ip,ct,order:order,job:job);await RecalculatePlannedTotals(cn,tx,order,actor,ct);
        await Execute(cn,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",sourceCompany.ToString()));
        var after=(JsonObject)before.DeepClone();after["assignedCompanyId"]=targetCompany;after["assignedCompanyName"]=Text(target,"name");after["assignedCompanyOrderId"]=order;after["assignedCompanyJobId"]=job;after["status"]="Assigned";
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,is_legacy=false,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE company_id=@c AND id_job=@j",ct,("d",after.ToJsonString()),("u",actor),("c",sourceCompany),("j",jobId));
        await Audit(cn,tx,"job",jobId,before,after,actor,ip,ct,order:Id(sourceOrder),job:jobId);await tx.CommitAsync(ct);
        return Resultado.Bien("Job assigned to the company. Its dispatchers can now assign their own drivers.",new{orderId=order,jobId=job});
    }
    public async Task<Resultado> RecallCompanyJob(long jobId,int revision,string actor,string? ip,CancellationToken ct){
        await using var scoped=await Open(ct);var company=await Scalar(scoped,null,"SELECT COALESCE(NULLIF(current_setting('app.company_id',true),'')::bigint,1)",ct);
        if(await Scalar(scoped,null,"SELECT count(*) FROM dispatch.job WHERE id_job=@j",ct,("j",jobId))!=1)return Resultado.Mal("Job not found in this company.");
        await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,JobSelect+" WHERE j.company_id=@c AND j.id_job=@j FOR UPDATE OF j",ct,("c",company),("j",jobId))).OfType<JsonObject>().SingleOrDefault();
        if(before==null||Id(before,"revision")!=revision||Number(before,"assignedCompanyId") is not >0)return Resultado.Mal("Company assignment changed. Refresh before recalling it.");
        var targetCompany=Id(before,"assignedCompanyId");var targetJob=Id(before,"assignedCompanyJobId");
        var received=(await Rows(cn,tx,JobSelect+" WHERE j.company_id=@c AND j.id_job=@j AND j.data->>'incomingSourceCompanyId'=@source AND j.data->>'incomingSourceJobId'=@original FOR UPDATE OF j",ct,("c",targetCompany),("j",targetJob),("source",company.ToString()),("original",jobId.ToString()))).OfType<JsonObject>().SingleOrDefault();
        if(received==null)return Resultado.Mal("The receiving job is unavailable. Contact its company administrator.");
        if(Text(received,"startAt")!=""||Text(received,"status") is "In progress" or "Paused" or "Submitted" or "Completed" or "Ended"||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE company_id=@c AND id_job=@j",ct,("c",targetCompany),("j",targetJob))>0)return Resultado.Mal("Started or ticketed company work cannot be recalled. Coordinate with the receiving company.");
        await Execute(cn,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",targetCompany.ToString()));
        var cancelled=(JsonObject)received.DeepClone();cancelled["status"]="Cancelled";cancelled["companyAssignmentRecalled"]=true;
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,token=@token,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE company_id=@c AND id_job=@j",ct,("d",cancelled.ToJsonString()),("token",Guid.NewGuid().ToString("N")),("u",actor),("c",targetCompany),("j",targetJob));
        await Audit(cn,tx,"job",targetJob,received,cancelled,actor,ip,ct,order:Id(received,"orderId"),job:targetJob);await RecalculatePlannedTotals(cn,tx,Id(received,"orderId"),actor,ct);
        await Execute(cn,tx,"SELECT set_config('app.company_id',@c,true)",ct,("c",company.ToString()));
        var after=(JsonObject)before.DeepClone();foreach(var key in new[]{"assignedCompanyId","assignedCompanyName","assignedCompanyOrderId","assignedCompanyJobId"})after.Remove(key);after["status"]="Unassigned";
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE company_id=@c AND id_job=@j",ct,("d",after.ToJsonString()),("u",actor),("c",company),("j",jobId));
        await Audit(cn,tx,"job",jobId,before,after,actor,ip,ct,order:Id(before,"orderId"),job:jobId);await tx.CommitAsync(ct);return Resultado.Bien("Company assignment recalled. The job can be assigned again.");
    }
    async Task DecorateCompanyAssignments(JsonArray orders,JsonArray jobs,CancellationToken ct){
        var delegated=jobs.OfType<JsonObject>().Where(j=>Number(j,"assignedCompanyId")>0).ToArray();if(delegated.Length==0)return;
        await using var scoped=await Open(ct);var company=await Scalar(scoped,null,"SELECT COALESCE(NULLIF(current_setting('app.company_id',true),'')::bigint,1)",ct);
        await using var cn=new NpgsqlConnection(connection);await cn.OpenAsync(ct);
        foreach(var job in delegated){
            var progress=(await Rows(cn,null,"SELECT jsonb_build_object('status',j.data->>'status','driver',d.name,'truck',j.data->>'truck')::text FROM dispatch.job j LEFT JOIN dispatch.driver d ON d.id_driver=j.id_driver AND d.company_id=j.company_id WHERE j.company_id=@c AND j.id_job=@j AND j.data->>'incomingSourceCompanyId'=@source AND j.data->>'incomingSourceJobId'=@original",ct,("c",Id(job,"assignedCompanyId")),("j",Id(job,"assignedCompanyJobId")),("source",company.ToString()),("original",Id(job).ToString()))).OfType<JsonObject>().SingleOrDefault();
            job["driverName"]=Text(job,"assignedCompanyName");job["companyDriverName"]=progress?["driver"]?.DeepClone();
            if(progress!=null){var status=Text(progress,"status");job["status"]=status=="Unassigned"?"Assigned":status;job["truck"]=progress["truck"]?.DeepClone();}
        }
        foreach(var order in orders.OfType<JsonObject>())order["completedJobs"]=jobs.OfType<JsonObject>().Count(j=>Id(j,"orderId")==Id(order)&&Text(j,"status")=="Completed");
    }
}
