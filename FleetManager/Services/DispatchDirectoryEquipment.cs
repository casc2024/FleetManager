using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static async Task<string?> PrepareDirectoryEquipment(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject data,JsonObject? before,CancellationToken ct){
        var equipment=await ReadEquipment(cn,tx,ct);var accounts=await ReadAccounts(cn,tx,ct);
        var assigning=Text(data,"status")!="Inactive"&&(data["roles"] as JsonArray)?.Any(r=>r?.ToString() is "Driver" or "Payroll Driver")==true;
        data["vendorName"]="";
        if(Number(data,"vendorId") is {} vendor){var account=accounts.OfType<JsonObject>().SingleOrDefault(a=>Id(a)==vendor&&!Flag(a,"deleted")&&DispatchAccount.IsFleet(a)&&(!assigning||Text(a,"status")!="Inactive"));if(account==null)return "Select an active Vendor account.";data["vendorName"]=Text(account,"name");}
        foreach(var (key,kind) in new[]{("truckId","Truck"),("trailerId","Trailer")})if(Number(data,key) is {} id){
            var item=equipment.OfType<JsonObject>().SingleOrDefault(e=>Id(e)==id);
            if(item==null||!Flag(item,"ownershipVerified")||assigning&&Text(item,"status")!="Active"||DispatchEquipment.Kind(item)!=kind)return "Select an active "+kind.ToLowerInvariant()+" from Equipment.";
            if(Number(data,"vendorId")!=Number(item,"vendorId"))return "The selected equipment must belong to this driver's company or Vendor.";
            var assigned=await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE is_active AND id_driver<>@id AND profile->>@field=@equipment",ct,("id",Number(before??new(),"driverId")??Number(data,"linkDriverId")??0),("field",key),("equipment",id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if(assigning&&assigned>0)return "This equipment is already assigned to another active driver.";
            data[kind.ToLowerInvariant()]=Text(item,"number");data[kind.ToLowerInvariant()+"Type"]=Text(item,"group");
        }
        return null;
    }
    static async Task<string?> ApplyDriverDirectoryDefaults(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject after,JsonObject input,JsonObject? before,CancellationToken ct){
        var driver=(await Rows(cn,tx,"SELECT (profile||jsonb_build_object('id',id_driver,'tenantId',company_id,'name',name,'active',is_active))::text FROM dispatch.driver WHERE id_driver=@id",ct,("id",Id(after,"driverId")))).OfType<JsonObject>().SingleOrDefault();
        if(driver==null||!Flag(driver,"active"))return "Select an active driver.";
        var equipment=await ReadEquipment(cn,tx,ct);var accounts=await ReadAccounts(cn,tx,ct);var owner=Number(driver,"vendorId");
        var vendor=owner==null?null:accounts.OfType<JsonObject>().FirstOrDefault(a=>Id(a)==owner&&!Flag(a,"deleted")&&Text(a,"status")=="Active"&&DispatchAccount.IsFleet(a));
        if(owner!=null&&vendor==null)return "Select a driver from an active Vendors Fleet account.";
        var registered=equipment.OfType<JsonObject>().FirstOrDefault(e=>Id(e)==Number(driver,"truckId"));
        if(registered==null||!Flag(registered,"ownershipVerified")||Text(registered,"status")!="Active"||DispatchEquipment.Kind(registered)!="Truck"||Number(registered,"vendorId")!=owner)return "Assign an active registered truck owned by the driver's sending company before dispatch.";
        if(input.ContainsKey("truck")&&Text(input,"truck")!=""&&!Text(input,"truck").Equals(Text(registered,"number"),StringComparison.OrdinalIgnoreCase)||Number(input,"truckId") is {} explicitTruck&&explicitTruck!=Id(registered))return "Select the driver's registered truck, or edit the driver equipment assignment first.";
        if(Number(after,"truckId") is {} savedTruck&&savedTruck!=Id(registered))return "The job truck differs from the driver's current equipment. Review the assignment explicitly.";
        if(Number(after,"vendorId") is {} selectedVendor&&selectedVendor!=owner)return "The driver belongs to another sending company.";
        if(Text(input,"vendor")!=""&&Text(input,"vendor")!=Text(vendor??new(),"name")&&Text(input,"vendor")!=Text(before??new(),"vendor"))return "The selected vendor does not own this driver's fleet.";
        after["truckId"]=Id(registered);after["truck"]=Text(registered,"number");after["equipmentType"]=Text(registered,"group");after["vendorId"]=owner;
        foreach(var key in new[]{"trailer"})if(Number(after,key+"Id") is {} trailer){var item=equipment.OfType<JsonObject>().FirstOrDefault(e=>Id(e)==trailer&&Text(e,"status")=="Active"&&DispatchEquipment.Kind(e)=="Trailer"&&Number(e,"vendorId")==owner);if(item==null)return "Select an active trailer owned by the sending company.";after[key]=Text(item,"number");}
        var company=Text(await ReadCompany(cn,tx,ct),"company");
        if(before?["historicalSnapshot"]==null){after["vendor"]=vendor==null?"":Text(vendor,"name");after["tenantId"]=driver["tenantId"]!.DeepClone();after["equipmentId"]=Id(registered);after["carrierAccountId"]=owner;
            after["historicalSnapshot"]=new JsonObject{["driverName"]=Text(driver,"name"),["truck"]=Text(registered,"number"),["equipmentType"]=Text(registered,"group"),["sendingCompany"]=vendor==null?company:Text(vendor,"name")};}
        else after["vendor"]=before["vendor"]?.DeepClone();
        return null;
    }
}
