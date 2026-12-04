using System.Text.Json;
using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static JsonObject Zones(JsonObject order)=>new(){["pickupFence"]=order["pickupFence"]?.DeepClone(),["deliveryFence"]=order["deliveryFence"]?.DeepClone(),["geofenceDelaySeconds"]=order["geofenceDelaySeconds"]?.DeepClone()};
    static async Task SaveZones(NpgsqlConnection cn,NpgsqlTransaction tx,long order,JsonObject? before,JsonObject after,string user,CancellationToken ct){
        if(before!=null&&JsonNode.DeepEquals(Zones(before),Zones(after)))return;
        await Execute(cn,tx,"INSERT INTO dispatch.tracking_zone_version(id_order,zones,actor) VALUES(@o,@z::jsonb,@u)",ct,("o",order),("z",Zones(after).ToJsonString()),("u",user));
    }
    public async Task<Resultado> Locations(string token,IReadOnlyList<WorkspaceLocation> points,CancellationToken ct){
        if(points.Count is <1 or >500)return Resultado.Mal("Send between 1 and 500 location samples.");var now=DateTimeOffset.UtcNow;
        foreach(var p in points){if(!double.IsFinite(p.Latitude)||!double.IsFinite(p.Longitude)||Math.Abs(p.Latitude)>90||Math.Abs(p.Longitude)>180||p.Accuracy is {} a&&(!double.IsFinite(a)||a<0)||p.SpeedMps is {} speed&&(!double.IsFinite(speed)||speed<0||speed>100)||p.CapturedAt is {} at&&(at>now.AddMinutes(2)||at<now.AddDays(-7)))return Resultado.Mal("Invalid location, accuracy, speed or capture time. Offline samples are retained for up to 7 days.");}
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+" WHERE j.token=@t FOR UPDATE OF j",ct,("t",token))).OfType<JsonObject>().FirstOrDefault();if(job==null)return Resultado.Mal("Job not found.");
        if(Text(job,"status")=="Cancelled"||Text(job,"orderStatus")=="Cancelled")return Resultado.Mal("Tracking is disabled for this cancelled job.");
        var jobId=Id(job);var inserted=0;
        foreach(var p in points.OrderBy(p=>p.CapturedAt??now)){
            var captured=p.CapturedAt??now;
            if(Text(job,"status")=="Completed"&&(!DateTimeOffset.TryParse(Text(job,"endAt"),out var end)||captured>end))return Resultado.Mal("Only samples captured before job completion can be synchronized.");
            var id=await Scalar(cn,tx,"""
                WITH added AS(INSERT INTO dispatch.location(id_job,latitude,longitude,accuracy,captured_at,sample_id,speed_mps,zone_snapshot)
                VALUES(@j,@lat,@lon,@a,@at,@sample,@speed,(SELECT zones FROM dispatch.tracking_zone_version WHERE id_order=@o AND effective_at<=@at ORDER BY effective_at DESC,id DESC LIMIT 1))
                ON CONFLICT(id_job,sample_id) WHERE sample_id IS NOT NULL DO NOTHING RETURNING id_location) SELECT count(*) FROM added
                """,ct,("j",jobId),("o",Id(job,"orderId")),("lat",p.Latitude),("lon",p.Longitude),("a",p.Accuracy),("at",captured.ToUniversalTime()),("sample",p.SampleId),("speed",p.SpeedMps));inserted+=(int)id;
        }
        await tx.CommitAsync(ct);return Resultado.Bien("Location samples synchronized.",new{accepted=points.Count,inserted,duplicates=points.Count-inserted});
    }
    public async Task<DispatchTrackingReport> Tracking(long job,CancellationToken ct){
        await using var cn=await Open(ct);await using var cmd=Command(cn,null,"SELECT id_location,coalesce(captured_at,recorded_at),latitude,longitude,accuracy,speed_mps,zone_snapshot::text FROM dispatch.location WHERE id_job=@j ORDER BY coalesce(captured_at,recorded_at),id_location",("j",job));await using var reader=await cmd.ExecuteReaderAsync(ct);var samples=new List<DispatchFix>();
        while(await reader.ReadAsync(ct)){var zones=reader.IsDBNull(6)?null:JsonNode.Parse(reader.GetString(6));samples.Add(new(reader.GetInt64(0),reader.GetFieldValue<DateTimeOffset>(1),reader.GetDouble(2),reader.GetDouble(3),reader.IsDBNull(4)?null:reader.GetDouble(4),reader.IsDBNull(5)?null:reader.GetDouble(5),DispatchTracking.Fence(zones?["pickupFence"]),DispatchTracking.Fence(zones?["deliveryFence"]),zones==null?null:(int?)Number(zones.AsObject(),"geofenceDelaySeconds")));}
        return DispatchTracking.Calculate(samples);
    }
}
