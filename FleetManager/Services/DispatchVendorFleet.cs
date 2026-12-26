using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static async Task SyncFleetAccount(NpgsqlConnection cn,NpgsqlTransaction tx,long id,JsonObject data,CancellationToken ct){
        await Execute(cn,tx,"INSERT INTO dispatch.fleet_account(account_id,name,status) VALUES(@id,@n,@s) ON CONFLICT(company_id,account_id) DO UPDATE SET name=excluded.name,status=excluded.status",ct,("id",id),("n",Text(data,"name")),("s",Flag(data,"deleted")?"Inactive":Text(data,"status")));
        await Execute(cn,tx,"INSERT INTO dispatch.fleet_vendor_profile(account_id,enabled,committed_capacity) VALUES(@id,@e,@c) ON CONFLICT(company_id,account_id) DO UPDATE SET enabled=excluded.enabled,committed_capacity=excluded.committed_capacity",ct,("id",id),("e",DispatchAccount.IsFleet(data)),("c",(int)(Number(data,"committedCapacity")??0)));
        await Execute(cn,tx,"INSERT INTO dispatch.material_vendor_profile(account_id,enabled,material_ids) VALUES(@id,@e,@m::jsonb) ON CONFLICT(company_id,account_id) DO UPDATE SET enabled=excluded.enabled,material_ids=excluded.material_ids",ct,("id",id),("e",DispatchAccount.IsMaterial(data)),("m",(data["materialIds"]??new JsonArray()).ToJsonString()));
    }
    static async Task SyncFleetEquipment(NpgsqlConnection cn,NpgsqlTransaction tx,long id,JsonObject data,CancellationToken ct)=>await Execute(cn,tx,"INSERT INTO dispatch.fleet_equipment(equipment_id,owner_account_id,unit_number,kind,equipment_type,status,capacity,capacity_unit) VALUES(@id,@owner,@n,@k,@t,@s,@c,@u) ON CONFLICT(company_id,equipment_id) DO UPDATE SET unit_number=excluded.unit_number,kind=excluded.kind,equipment_type=excluded.equipment_type,status=excluded.status,capacity=excluded.capacity,capacity_unit=excluded.capacity_unit",ct,("id",id),("owner",(long?)Number(data,"vendorId")),("n",Text(data,"number")),("k",DispatchEquipment.Kind(data)),("t",Text(data,"group")),("s",Text(data,"status")),("c",Number(data,"capacity")),("u",Text(data,"capacityUnit")));
    static async Task<bool> HasActiveFleetJobs(NpgsqlConnection cn,NpgsqlTransaction tx,long driver,CancellationToken ct)=>await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job j JOIN dispatch.dispatch_order o ON o.id_order=j.id_order WHERE j.id_driver=@id AND j.data->>'status' NOT IN ('Completed','Cancelled','Declined','Ended') AND o.status NOT IN ('Completed','Cancelled')",ct,("id",driver))>0;
    static async Task<string?> ValidateFleetDriverChange(NpgsqlConnection cn,NpgsqlTransaction tx,long driver,JsonObject before,JsonObject after,bool keepsDriverRole,CancellationToken ct)
    {
        var ownerChanged=Number(before,"vendorId")!=Number(after,"vendorId");
        var truckChanged=Number(before,"truckId")!=Number(after,"truckId");
        var trailerChanged=Number(before,"trailerId")!=Number(after,"trailerId");
        var disabling=Text(after,"status")=="Inactive"||!keepsDriverRole;
        if(!ownerChanged&&!truckChanged&&!trailerChanged&&!disabling)return null;
        if(!await HasActiveFleetJobs(cn,tx,driver,ct))return null;
        // Registering a missing default truck is not a correction of an existing
        // dispatch assignment. Job equipment and historical snapshots stay intact.
        if(!ownerChanged&&!trailerChanged&&!disabling&&Number(before,"truckId") is not >0&&Number(after,"truckId") is >0)return null;
        return "This driver has open dispatch jobs. You may register their first truck, but replacing equipment, changing company or deactivating the driver requires resolving those jobs first. Existing job equipment and history are preserved.";
    }
    static async Task SyncDriverEquipment(NpgsqlConnection cn,NpgsqlTransaction tx,long driver,JsonObject profile,bool active,string actor,CancellationToken ct){
        var equipment=active?(long?)Number(profile,"truckId"):null;
        await Execute(cn,tx,"UPDATE dispatch.driver_equipment_assignment SET end_at=clock_timestamp() WHERE driver_id=@id AND end_at IS NULL AND (@equipment::bigint IS NULL OR equipment_id<>@equipment)",ct,("id",driver),("equipment",equipment));
        if(equipment!=null)await Execute(cn,tx,"INSERT INTO dispatch.driver_equipment_assignment(driver_id,equipment_id,actor) SELECT @id,@e,@u WHERE NOT EXISTS(SELECT 1 FROM dispatch.driver_equipment_assignment WHERE driver_id=@id AND equipment_id=@e AND end_at IS NULL)",ct,("id",driver),("e",equipment),("u",actor));
    }
    internal static async Task SyncFleetDispatch(NpgsqlConnection cn,NpgsqlTransaction tx,long job,JsonObject? data,CancellationToken ct){
        if(data==null)return;
        if(Number(data,"driverId") is not >0||data["historicalSnapshot"]==null){await Execute(cn,tx,"UPDATE dispatch.fleet_dispatch_assignment SET status=@s WHERE job_id=@id",ct,("id",job),("s",Text(data,"status")));return;}
        await Execute(cn,tx,"INSERT INTO dispatch.fleet_dispatch_assignment(company_id,job_id,driver_id,equipment_id,carrier_account_id,status,snapshot) SELECT company_id,id_job,@d,@e,@a,@s,@snapshot::jsonb FROM dispatch.job WHERE id_job=@id ON CONFLICT(company_id,job_id) DO UPDATE SET driver_id=excluded.driver_id,equipment_id=excluded.equipment_id,carrier_account_id=excluded.carrier_account_id,status=excluded.status,snapshot=excluded.snapshot",ct,("id",job),("d",Id(data,"driverId")),("e",Id(data,"equipmentId")),("a",(long?)Number(data,"carrierAccountId")),("s",Text(data,"status")),("snapshot",data["historicalSnapshot"]!.ToJsonString()));
    }
    public async Task<JsonArray> FleetDrivers(CancellationToken ct){await using var cn=await Open(ct);return await ReadFleetDrivers(cn,null,ct);}
    static async Task<JsonArray> ReadFleetDrivers(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct){
        var drivers=await Rows(cn,tx,"SELECT (profile||jsonb_build_object('id',id_driver,'tenantId',company_id,'name',name,'phone',phone,'active',is_active,'revision',COALESCE(profile->'revision','0'::jsonb),'createdAt',created_at))::text FROM dispatch.driver ORDER BY name",ct);
        var equipment=await ReadEquipment(cn,tx,ct);var accounts=await ReadAccounts(cn,tx,ct);var company=Text(await ReadCompany(cn,tx,ct),"company");
        foreach(var d in drivers.OfType<JsonObject>()){
            var account=accounts.OfType<JsonObject>().FirstOrDefault(a=>Id(a)==Number(d,"vendorId")&&!Flag(a,"deleted"));
            var truck=equipment.OfType<JsonObject>().FirstOrDefault(e=>Id(e)==Number(d,"truckId"));
            d["vendorName"]=Number(d,"vendorId")==null?company:account==null?"Unresolved vendor":Text(account,"name");d["driverType"]=Number(d,"vendorId")==null?"Internal":"External";
            d["truck"]=truck==null?"":Text(truck,"number");d["truckType"]=truck==null?"":Text(truck,"group");
            d["dispatchEligible"]=Flag(d,"active")&&truck!=null&&Flag(truck,"ownershipVerified")&&Text(truck,"status")=="Active"&&DispatchEquipment.Kind(truck)=="Truck"&&Number(truck,"vendorId")==Number(d,"vendorId")&&(Number(d,"vendorId")==null||account!=null&&DispatchAccount.IsFleet(account)&&Text(account,"status")=="Active");
        }
        return drivers;
    }
    public async Task<Resultado> SaveFleetDriver(WorkspaceCommand request,string actor,string? ip,CancellationToken ct){
        if(tenant?.VendorId is {} vendorScope && Number(request.Data,"vendorId")!=vendorScope)return Resultado.Mal("Select your own Vendor Fleet.");
        var input=(JsonObject)request.Data.DeepClone();input["roles"]??=new JsonArray("Driver");input["noInvite"]??=true;input["timeZone"]??="America/Chicago";
        var (data,error)=DispatchModuleUser.Parse(input);if(error!=null)return Resultado.Mal(error);
        if(!(data["roles"] as JsonArray)!.All(r=>r!.ToString() is "Driver" or "Payroll Driver"))return Resultado.Mal("Use Users to manage sign-in permissions.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=request.Id is >0?(await Rows(cn,tx,"SELECT (profile||jsonb_build_object('id',id_driver,'active',is_active,'name',name,'phone',phone))::text FROM dispatch.driver WHERE id_driver=@id FOR UPDATE",ct,("id",request.Id))).OfType<JsonObject>().SingleOrDefault():null;
        if(request.Id!=null&&(before==null||Id(before,"revision")!=request.Revision))return Resultado.Mal("Driver changed. Refresh Drivers before saving.");
        if(tenant?.VendorId is {} ownVendor && before!=null && Number(before,"vendorId")!=ownVendor)return Resultado.Mal("This driver does not belong to your Vendor Fleet.");
        if(Number(before??new(),"directoryUserId") is {} linkedUser){
            var user=(await ReadModuleUsers(cn,tx,ct)).OfType<JsonObject>().SingleOrDefault(u=>Id(u)==linkedUser&&!Flag(u,"deleted"));if(user==null)return Resultado.Mal("The linked user is unavailable. Refresh Drivers.");
            if(tenant?.VendorId is {} linkedVendor && Number(user,"vendorId")!=linkedVendor)return Resultado.Mal("The linked user does not belong to your Vendor Fleet.");
            var merged=new JsonObject();foreach(var key in new[]{"firstName","lastName","email","phone","timeZone","external","accountingId","labels","compliance","status","roles","hideRates","truckId","trailerId","vendorId","notes","address"})if(user[key]!=null)merged[key]=user[key]!.DeepClone();
            foreach(var pair in request.Data)if(pair.Key is not ("roles" or "resetAccess" or "linkDriverId" or "inviteEmail" or "inviteSms" or "noInvite"))merged[pair.Key]=pair.Value?.DeepClone();merged["noInvite"]=true;merged["inviteEmail"]=false;merged["inviteSms"]=false;
            await tx.RollbackAsync(ct);var saved=await SaveModuleUser(new((long)linkedUser,(int)Id(user,"revision"),merged),actor,ip,ct);return saved.Ok?Resultado.Bien("Driver and linked user saved.",new{id=request.Id!.Value}):saved;
        }
        if(before!=null&&await ValidateFleetDriverChange(cn,tx,Id(before),before,data,true,ct) is {} changeError)return Resultado.Mal(changeError);
        var directoryBefore=before==null?null:new JsonObject{["driverId"]=Id(before)};
        if(await PrepareDirectoryEquipment(cn,tx,data,directoryBefore,ct) is {} equipmentError)return Resultado.Mal(equipmentError);
        var contacts=(await ReadDriverContacts(cn,tx,ct)).OfType<JsonObject>();
        if(DriverContactConflict(contacts,data,request.Id) is {} contactError)return Resultado.Mal(contactError);
        var directoryUsers=(await ReadModuleUsers(cn,tx,ct)).OfType<JsonObject>().Where(u=>!Flag(u,"deleted")&&(request.Id==null||Number(u,"driverId")!=request.Id));
        foreach(var key in new[]{"email","phone"})if(directoryUsers.Any(u=>DispatchModuleUser.SameContact(u,data,key)))return Resultado.Mal($"{(key=="email"?"Email address":"Phone number")} already belongs to a user. Assign the Driver role in Users to link that person instead of creating a duplicate.");
        data["revision"]=request.Revision+1;data["invitationStatus"]=Flag(data,"noInvite")?"Not requested":"Pending";
        var id=await Scalar(cn,tx,before==null?"INSERT INTO dispatch.driver(name,phone,is_active,profile) VALUES(@n,@p,@a,@d::jsonb) RETURNING id_driver":"UPDATE dispatch.driver SET name=@n,phone=@p,is_active=@a,profile=@d::jsonb WHERE id_driver=@id RETURNING id_driver",ct,("n",Text(data,"firstName")+" "+Text(data,"lastName")),("p",Text(data,"phone")),("a",Text(data,"status")=="Active"),("d",data.ToJsonString()),("id",request.Id??0));
        await SyncDriverEquipment(cn,tx,id,data,Text(data,"status")=="Active",actor,ct);
        await Audit(cn,tx,"driver_profile",id,before,data,actor,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Driver saved.",new{id});
    }
    public async Task RecordFleetInvitation(long driver,string channel,bool accepted,string? error,string actor,CancellationToken ct){await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Execute(cn,tx,"INSERT INTO dispatch.fleet_invitation(driver_id,channel,status,sent_at,error) VALUES(@id,@c,@s,CASE WHEN @ok THEN now() END,@e)",ct,("id",driver),("c",channel),("s",accepted?"Accepted":"Failed"),("ok",accepted),("e",error));await Execute(cn,tx,"UPDATE dispatch.driver SET profile=jsonb_set(profile,'{invitationStatus}',to_jsonb(@s::text)) WHERE id_driver=@id",ct,("s",accepted?"Accepted by provider":"Failed"),("id",driver));await Audit(cn,tx,"driver_invitation",driver,null,new(){["channel"]=channel,["acceptedByProvider"]=accepted,["error"]=error},actor,null,ct);await tx.CommitAsync(ct);}
    static async Task<string?> ValidateMaterialVendor(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject data,JsonObject? before,CancellationToken ct){
        if(data["materialVendorId"]==null)return null;var id=Number(data,"materialVendorId");if(id==null||id<=0||id!=decimal.Truncate(id.Value))return "Select a valid material supplier.";
        var account=(await ReadAccounts(cn,tx,ct)).OfType<JsonObject>().FirstOrDefault(a=>Id(a)==id&&!Flag(a,"deleted")&&DispatchAccount.IsMaterial(a));
        if(account==null||Text(account,"status")!="Active"&&Number(before??new(),"materialVendorId")!=id)return "Select an active Vendor Material account.";return null;
    }
    internal static async Task<(JsonObject Data,string? Error)> LegacyFleetAssignment(NpgsqlConnection cn,NpgsqlTransaction tx,long driver,string? truck,string? trailer,string? start,CancellationToken ct){
        await Lock(cn,tx,ct);var data=new JsonObject{["driverId"]=driver,["scheduledStart"]=start??""};var patch=new JsonObject{["truck"]=truck??""};
        var error=await ApplyDriverDirectoryDefaults(cn,tx,data,patch,null,ct);if(error!=null)return(data,error);
        if(!string.IsNullOrWhiteSpace(trailer))return(data,"Select a registered trailer through Orders & Dispatch.");
        var date=TimeZoneInfo.ConvertTimeBySystemTimeZoneId(DateTimeOffset.UtcNow,OperatingSystem.IsWindows()?"Central Standard Time":"America/Chicago").ToString("yyyy-MM-dd");
        data["serviceDate"]=date;data["status"]="Assigned";error=await AssignmentConflict(cn,tx,new(){["serviceDate"]=date},data,0,ct);return(data,error);
    }

}
