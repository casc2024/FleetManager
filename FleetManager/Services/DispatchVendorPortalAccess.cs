using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

// Vendor users stay in their tenant, with an additional verified fleet-account boundary.
public static class DispatchVendorPortalAccess
{
    static JsonObject Pick(JsonObject row,params string[] fields){var result=new JsonObject();foreach(var field in fields)if(row[field]!=null)result[field]=row[field]!.DeepClone();return result;}
    static JsonArray Array(JsonObject row,string key)=>row[key] as JsonArray??new();
    public static JsonObject FilterState(JsonObject state,long vendor,string name){
        var originalJobs=Array(state,"jobs").OfType<JsonObject>().Where(j=>Number(j,"vendorId")==vendor).ToArray();
        var jobIds=originalJobs.Select(j=>Number(j,"id")).ToHashSet();var orderIds=originalJobs.Select(j=>Number(j,"orderId")).ToHashSet();
        var jobs=new JsonArray(originalJobs.Select(j=>(JsonNode)Pick(j,"id","orderId","revision","driverId","driverName","status","orderStatus","vendorId","vendor","truckId","trailerId","truck","trailer","equipmentType","scheduledStart","requestedQuantity","requestedLoads","plannedLoads","orderUnit","capacityUnit","truckCapacity","running","startAt","endAt","breakMinutes","material","pickup","delivery","driverNotes","createdAt","updatedAt")).ToArray());
        var orders=new JsonArray(Array(state,"orders").OfType<JsonObject>().Where(o=>orderIds.Contains(Number(o,"id"))).Select(o=>(JsonNode)Pick(o,"id","orderNo","name","customer","material","pickup","delivery","serviceDate","scheduledStart","revision","status","equipmentType","orderUnit","capacityUnit","truckCapacity")).ToArray());
        var tickets=new JsonArray(Array(state,"tickets").OfType<JsonObject>().Where(t=>jobIds.Contains(Number(t,"jobId"))).Select(t=>(JsonNode)Pick(t,"id","jobId","orderId","loadNo","ticketNumber","truck","netTons","grossLb","tareLb","netLb","status","hasPhoto","revision","createdAt")).ToArray());
        foreach(var order in orders.OfType<JsonObject>()){
            var own=jobs.OfType<JsonObject>().Where(j=>Number(j,"orderId")==Number(order,"id")&&Text(j,"status")!="Cancelled").ToArray();var first=own.FirstOrDefault();
            var source=Array(state,"orders").OfType<JsonObject>().Single(o=>Number(o,"id")==Number(order,"id"));var limit=DispatchWorkspaceRepository.VendorAllocationLimit(source,vendor,originalJobs.Where(j=>Number(j,"orderId")==Number(order,"id")));
            order["allocatedLoads"]=limit["loads"]?.DeepClone();order["allocatedQuantity"]=limit["quantity"]?.DeepClone();
            order["truckCount"]=own.Length;order["quantityPerTruck"]=first?["requestedQuantity"]?.DeepClone();order["requestedLoads"]=own.Sum(j=>Number(j,"plannedLoads")??0);
            order["requestedTons"]=own.Sum(j=>Text(j,"orderUnit")=="ton"?Number(j,"requestedQuantity")??0:Text(j,"orderUnit")=="load"&&Text(j,"capacityUnit")=="ton"?(Number(j,"plannedLoads")??0)*(Number(j,"truckCapacity")??0):0);
        }
        DispatchWorkspaceRepository.Decorate(new(),orders,jobs,tickets);
        foreach(var row in orders.Concat(jobs).OfType<JsonObject>())DispatchPermissions.RemoveRates(row);
        return new(){["projects"]=new JsonArray(),["orders"]=orders,["jobs"]=jobs,["tickets"]=tickets,["drivers"]=Drivers(Array(state,"drivers"),vendor),["equipment"]=Equipment(Array(state,"equipment"),vendor),["locations"]=new JsonArray(),["materials"]=new JsonArray(),["accounts"]=new JsonArray(new JsonObject{["id"]=vendor,["name"]=name,["type"]="Vendor",["fleetProfile"]=true,["status"]="Active"}),["configuration"]=new JsonObject(),["dispatchCompanies"]=new JsonArray()};
    }
    static JsonArray Drivers(JsonArray rows,long vendor)=>new(rows.OfType<JsonObject>().Where(d=>Number(d,"vendorId")==vendor).Select(d=>(JsonNode)Pick(d,"id","revision","name","firstName","lastName","email","phone","timeZone","active","status","dispatchEligible","eligibilityReason","truckId","truck","truckType","trailerId","trailer","vendorId","vendorName","external","compliance","labels","createdAt")).ToArray());
    static JsonArray Equipment(JsonArray rows,long vendor)=>new(rows.OfType<JsonObject>().Where(e=>Number(e,"vendorId")==vendor).Select(e=>(JsonNode)Pick(e,"id","revision","number","kind","group","status","ownership","ownershipVerified","vendorId","vendorName","capacity","capacityUnit","equipmentTypeId","homeBase","licensePlate","external","accountingId","labels","compliance")).ToArray());
    static async Task<bool> Belongs(NpgsqlConnection cn,long company,long vendor,string table,string idColumn,long id,string ownership,CancellationToken ct){
        if(id<=0)return false;await using var cmd=new NpgsqlCommand($"SELECT EXISTS(SELECT 1 FROM dispatch.{table} WHERE company_id=@c AND {idColumn}=@id AND {ownership}=@v)",cn);
        cmd.Parameters.AddWithValue("c",company);cmd.Parameters.AddWithValue("id",id);cmd.Parameters.AddWithValue("v",vendor.ToString());return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }
    static async Task Denied(HttpContext ctx){ctx.Response.StatusCode=403;await ctx.Response.WriteAsJsonAsync(new{mensaje="This action is not available to Vendor Fleet users."},ctx.RequestAborted);}
    public static async Task Handle(HttpContext ctx,RequestDelegate next,NpgsqlConnection cn,JsonObject profile,JsonObject account,long company,CancellationToken ct){
        var vendor=(long)Number(profile,"vendorId")!;
        await using var lookup=new NpgsqlCommand("SELECT detail::jsonb->'after' FROM dispatch.change_log WHERE company_id=@c AND entity='workspace_account' AND entity_id=@v ORDER BY id DESC LIMIT 1",cn);lookup.Parameters.AddWithValue("c",company);lookup.Parameters.AddWithValue("v",vendor);
        var raw=await lookup.ExecuteScalarAsync(ct);var fleet=raw==null?null:JsonNode.Parse(raw.ToString()!)?.AsObject();
        if(fleet==null||Flag(fleet,"deleted")||Text(fleet,"status")=="Inactive"||!FleetManager.Models.DispatchAccount.IsFleet(fleet)||Flag(profile,"deleted")||Text(profile,"status")=="Inactive"){await Denied(ctx);return;}
        var name=Text(fleet,"name");var identity=(ClaimsIdentity)ctx.User.Identity!;
        foreach(var stale in identity.FindAll("dispatch_admin").Concat(identity.FindAll("dispatch_company_name")).Concat(identity.FindAll("dispatch_hide_rates")).Concat(identity.FindAll("perm").Where(c=>c.Value=="dispatch")).ToArray())identity.RemoveClaim(stale);
        identity.AddClaim(new("dispatch_vendor_id",vendor.ToString()));identity.AddClaim(new("dispatch_vendor_name",name));identity.AddClaim(new("dispatch_company_name",name));identity.AddClaim(new("dispatch_hide_rates","true"));
        if(Flag(account,"dispatch"))identity.AddClaim(new("perm","dispatch"));
        var path=(ctx.Request.Path.Value??"").TrimEnd('/').ToLowerInvariant();const string prefix="/api/dispatch/workspace/";var relative=path.StartsWith(prefix)?path[prefix.Length..]:"";
        if(path==""&&(HttpMethods.IsGet(ctx.Request.Method)||HttpMethods.IsHead(ctx.Request.Method))){ctx.Response.Redirect("/dispatch");return;}
        if(path=="/api/auth/me"||path=="/dispatch"){await next(ctx);return;}
        if(HttpMethods.IsGet(ctx.Request.Method)){
            if(relative is "config" or "configuration"){await ctx.Response.WriteAsJsonAsync(new{},ct);return;}
            if(relative is "materials" or "notifications"){await ctx.Response.WriteAsJsonAsync(new JsonArray(),ct);return;}
            if(relative=="accounts"){await ctx.Response.WriteAsJsonAsync(new JsonArray(WithId(Pick(fleet,"name","type","fleetProfile","status"),vendor)),ct);return;}
            if(relative=="company-settings"){await ctx.Response.WriteAsJsonAsync(new{company=name,timezone=Text(profile,"timeZone"),currency="USD"},ct);return;}
            if(relative=="equipment-types"){
                var types=await RowsForTypes();await ctx.Response.WriteAsJsonAsync(types,ct);return;
                async Task<JsonArray> RowsForTypes(){await using var cmd=new NpgsqlCommand("SELECT DISTINCT ON(entity_id) ((detail::jsonb->'after')||jsonb_build_object('id',entity_id))::text FROM dispatch.change_log WHERE company_id=@c AND entity='workspace_equipment_type' ORDER BY entity_id,id DESC",cn);cmd.Parameters.AddWithValue("c",company);await using var reader=await cmd.ExecuteReaderAsync(ct);var result=new JsonArray();while(await reader.ReadAsync(ct))result.Add(Pick(JsonNode.Parse(reader.GetString(0))!.AsObject(),"id","name","status","defaultGrossCapacity","capacityUnit"));return result;}
            }
            if(relative is "state" or "module-users" or "fleet-drivers" or "equipment"){
                var original=ctx.Response.Body;await using var buffer=new MemoryStream();ctx.Response.Body=buffer;
                try{await next(ctx);buffer.Position=0;
                    if(ctx.Response.StatusCode<400&&ctx.Response.ContentType?.Contains("json",StringComparison.OrdinalIgnoreCase)==true){
                        var json=await JsonNode.ParseAsync(buffer,cancellationToken:ct);JsonNode filtered;
                        if(relative=="state")filtered=FilterState(json!.AsObject(),vendor,name);
                        else if(relative=="fleet-drivers")filtered=Drivers(json!.AsArray(),vendor);
                        else if(relative=="equipment")filtered=Equipment(json!.AsArray(),vendor);
                        else filtered=new JsonArray(json!.AsArray().OfType<JsonObject>().Where(u=>Number(u,"vendorId")==vendor).Select(u=>(JsonNode)Pick(u,"id","revision","username","firstName","lastName","email","phone","timeZone","vendorId","company","roles","status","truckId","trailerId","labels","compliance","createdAt")).ToArray());
                        ctx.Response.Body=original;ctx.Response.ContentLength=null;await ctx.Response.WriteAsJsonAsync(filtered,ct);
                    }else await buffer.CopyToAsync(original,ct);
                }finally{ctx.Response.Body=original;}return;
            }
            var photo=Regex.Match(path,@"^/api/dispatch/ticket/(\d+)/photo$");
            if(photo.Success){
                await using var ticket=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM dispatch.ticket t JOIN dispatch.job j ON j.id_job=t.id_job AND j.company_id=t.company_id WHERE t.company_id=@c AND t.id_ticket=@t AND j.data->>'vendorId'=@v)",cn);ticket.Parameters.AddWithValue("c",company);ticket.Parameters.AddWithValue("t",long.Parse(photo.Groups[1].Value));ticket.Parameters.AddWithValue("v",vendor.ToString());if((bool)(await ticket.ExecuteScalarAsync(ct))!){await next(ctx);return;}
            }
            await Denied(ctx);return;
        }
        var roles=(profile["roles"] as JsonArray)?.Select(r=>r!.ToString()).ToArray()??[];
        if(!HttpMethods.IsPost(ctx.Request.Method)||!roles.Any(r=>r is "Dispatcher" or "Company Admin" or "Foreman")){await Denied(ctx);return;}
        var ownPairing=Regex.Match(relative,@"^drivers/(\d+)/pairing$");
        if(ownPairing.Success&&await Belongs(cn,company,vendor,"driver","id_driver",long.Parse(ownPairing.Groups[1].Value),"profile->>'vendorId'",ct)){await next(ctx);return;}
        if(ctx.Request.ContentLength>65536){ctx.Response.StatusCode=413;return;}
        ctx.Request.EnableBuffering();JsonObject body;try{body=(await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct))!.AsObject();}catch(Exception ex)when(ex is System.Text.Json.JsonException or InvalidOperationException or NullReferenceException){ctx.Response.StatusCode=400;return;}finally{ctx.Request.Body.Position=0;}
        if(relative is "fleet-drivers" or "equipment" && body["data"] is JsonObject record && Number(record,"vendorId")==vendor){
            var fields=relative=="fleet-drivers"?new[]{"vendorId","firstName","lastName","email","phone","timeZone","truckId","trailerId","external","compliance","labels","address","notes","status","roles","inviteEmail","inviteSms","noInvite"}:new[]{"vendorId","ownership","number","kind","group","status","capacity","capacityUnit","homeBase","licensePlate","external","accountingId","zone","labels","compliance","notes","share","equipmentTypeId"};
            if(record.Any(p=>!fields.Contains(p.Key))){await Denied(ctx);return;}
            var id=Number(body,"id");var own=id==null;
            if(id is >0 && id==decimal.Truncate(id.Value)){
                if(relative=="fleet-drivers")own=await Belongs(cn,company,vendor,"driver","id_driver",(long)id,"profile->>'vendorId'",ct);
                else {await using var equipment=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM dispatch.fleet_equipment WHERE company_id=@c AND equipment_id=@id AND owner_account_id=@v)",cn);equipment.Parameters.AddWithValue("c",company);equipment.Parameters.AddWithValue("id",(long)id);equipment.Parameters.AddWithValue("v",vendor);own=(bool)(await equipment.ExecuteScalarAsync(ct))!;}
            }
            if(own){await next(ctx);return;}
        }
        async Task<bool> Job(long id)=>await Belongs(cn,company,vendor,"job","id_job",id,"data->>'vendorId'",ct);
        var assign=Regex.Match(relative,@"^job/(\d+)/assign$");
        if(assign.Success&&body["data"] is JsonObject data&&data.Count==1&&Number(data,"driverId") is {} driver&&Number(body,"id") is {} job&&await Job((long)job)){
            await using var parent=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM dispatch.job WHERE company_id=@c AND id_job=@j AND id_order=@o)",cn);parent.Parameters.AddWithValue("c",company);parent.Parameters.AddWithValue("j",(long)job);parent.Parameters.AddWithValue("o",long.Parse(assign.Groups[1].Value));
            if((bool)(await parent.ExecuteScalarAsync(ct))!&&await Belongs(cn,company,vendor,"driver","id_driver",(long)driver,"profile->>'vendorId'",ct)){await next(ctx);return;}
        }
        var planning=Regex.Match(relative,@"^order/(\d+)/vendor-planning$");
        if(planning.Success&&body["data"] is JsonObject plan&&plan.ContainsKey("truckCount")&&plan.ContainsKey("quantityPerTruck")&&plan.All(p=>p.Key is "truckCount" or "quantityPerTruck" or "quantities")){
            await using var order=new NpgsqlCommand("SELECT EXISTS(SELECT 1 FROM dispatch.job WHERE company_id=@c AND id_order=@o AND data->>'vendorId'=@v)",cn);order.Parameters.AddWithValue("c",company);order.Parameters.AddWithValue("o",long.Parse(planning.Groups[1].Value));order.Parameters.AddWithValue("v",vendor.ToString());if((bool)(await order.ExecuteScalarAsync(ct))!){await next(ctx);return;}
        }
        if(relative=="jobs/send"&&body["jobs"] is JsonArray targets&&targets.Count is >0 and <=100&&Text(body,"action")=="send"&&body.All(p=>p.Key is "jobs" or "action")){
            var allowed=true;foreach(var target in targets.OfType<JsonObject>())if(!await Job((long)(Number(target,"id")??0)))allowed=false;
            if(allowed&&targets.All(t=>t is JsonObject)){await next(ctx);return;}
        }
        var transition=Regex.Match(relative,@"^job/(\d+)/transition$");
        if(transition.Success&&body["data"] is JsonObject change&&change.Count==1&&Text(change,"status")=="Unassigned"&&await Job(long.Parse(transition.Groups[1].Value))){await next(ctx);return;}
        var pairing=Regex.Match(relative,@"^drivers/(\d+)/pairing$");
        if(pairing.Success&&await Belongs(cn,company,vendor,"driver","id_driver",long.Parse(pairing.Groups[1].Value),"profile->>'vendorId'",ct)){await next(ctx);return;}
        await Denied(ctx);
    }
    static JsonObject WithId(JsonObject row,long id){row["id"]=id;return row;}
}
