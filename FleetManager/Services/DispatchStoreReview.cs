using System.Text.Json.Nodes;
using Npgsql;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    // Reusable access is provisioned outside normal company UI and is accepted
    // only inside a separate, explicitly marked tenant with synthetic records.
    async Task<bool> IsStoreReviewDriver(NpgsqlConnection cn,NpgsqlTransaction tx,long driver,CancellationToken ct)
    {
        if(tenant==null)return false; // Never run reusable access without tenant isolation.
        return await Scalar(cn,tx,"""
            SELECT count(*) FROM dispatch.driver d JOIN dispatch.company c ON c.company_id=d.company_id
            WHERE d.id_driver=@driver AND d.is_active AND d.profile->>'storeReview'='true'
              AND c.slug='tervox-store-review' AND c.status='Active'
              AND COALESCE((to_jsonb(c)->>'is_review_workspace')::boolean,false)
              AND NOT EXISTS(SELECT 1 FROM dispatch.company_connection x WHERE x.company_id=c.company_id)
            """,ct,("driver",driver))==1;
    }

    async Task EnsureStoreReviewJob(NpgsqlConnection cn,NpgsqlTransaction tx,long driver,CancellationToken ct)
    {
        // Give later reviews a current demonstration order without reopening or
        // deleting any previous ticket/history, or touching a production tenant.
        if(await Scalar(cn,tx,"""
            SELECT count(*) FROM dispatch.job j JOIN dispatch.dispatch_order o USING(id_order)
            WHERE j.id_driver=@driver AND o.workspace_data->>'storeReview'='true'
              AND o.workspace_data->>'serviceDate'=to_char(now() AT TIME ZONE 'America/Chicago','YYYY-MM-DD')
              AND o.status NOT IN ('Completed','Cancelled')
              AND j.data->>'status' IN ('Sent','Accepted','In progress','In Transit','Paused')
              AND (SELECT count(*) FROM dispatch.ticket t WHERE t.id_job=j.id_job AND t.status<>'Voided')<10
            """,ct,("driver",driver))>0)return;
        var data=new JsonObject{
            ["storeReview"]=true,["name"]="TERVOX demonstration delivery",["customer"]="Demonstration customer",
            ["serviceDate"]=DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTime.UtcNow,"America/Chicago")).ToString("yyyy-MM-dd"),
            ["scheduledStart"]="08:00",["scheduledDate"]="",["orderUnit"]="load",["loadsPerTruck"]=10,
            ["truckCount"]=1,["quantityPerTruck"]=10,["truckCapacity"]=25,["capacityUnit"]="ton",
            ["requestedTons"]=250,["equipmentType"]="End Dump",
            ["instructions"]="Synthetic review data only. Accept, start and capture a test ticket. GPS is optional. No actual delivery or payment is required."
        };
        var order=await Scalar(cn,tx,"""
            INSERT INTO dispatch.dispatch_order(pickup,delivery,material,pickup_time,scheduled_loads,rate_type,freight_rate,status,token,workspace_data,created_by,updated_by)
            VALUES('Demonstration pickup - Denton, Texas','Demonstration dropoff - Denton, Texas','Demonstration aggregate','08:00',10,'load',0,'Assigned',@token,@data::jsonb,'system:store-review','system:store-review') RETURNING id_order
            """,ct,("token",Secret()[..32]),("data",data.ToJsonString()));
        await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET order_no='REVIEW-'||id_order::text WHERE id_order=@order",ct,("order",order));
        var job=new JsonObject{
            ["storeReview"]=true,["status"]="Sent",["truck"]="DEMO-01",["equipmentType"]="End Dump",
            ["scheduledStart"]="08:00",["requestedQuantity"]=10,["requestedLoads"]=10,["plannedLoads"]=10,
            ["orderUnit"]="load",["truckCapacity"]=25,["capacityUnit"]="ton",["releasedAt"]=DateTimeOffset.UtcNow.ToString("O"),
            ["releaseVersion"]=1,["customerRate"]=0,["vendorRate"]=0,["driverRate"]=0,
            ["breakMinutes"]=0,["workApproved"]=false,["payableApproved"]=false,["receivableApproved"]=false
        };
        var id=await Scalar(cn,tx,"""
            INSERT INTO dispatch.job(id_order,id_driver,token,data,created_by,updated_by)
            VALUES(@order,@driver,@token,@data::jsonb,'system:store-review','system:store-review') RETURNING id_job
            """,ct,("order",order),("driver",driver),("token",Secret()),("data",job.ToJsonString()));
        await Execute(cn,tx,"INSERT INTO dispatch.planned_load(id_job,sequence) SELECT @job,generate_series(1,10)",ct,("job",id));
        await Audit(cn,tx,"job",id,null,job,"system:store-review",null,ct,order:order,job:id);
    }
}
