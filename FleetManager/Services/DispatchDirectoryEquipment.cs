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
        if(Number(data,"vendorId") is {} vendor){var account=accounts.OfType<JsonObject>().SingleOrDefault(a=>Id(a)==vendor&&!Flag(a,"deleted")&&DispatchAccount.IsVendor(a)&&(!assigning||Text(a,"status")!="Inactive"));if(account==null)return "Select an active Vendor account.";data["vendorName"]=Text(account,"name");}
        foreach(var (key,kind) in new[]{("truckId","Truck"),("trailerId","Trailer")})if(Number(data,key) is {} id){
            var item=equipment.OfType<JsonObject>().SingleOrDefault(e=>Id(e)==id);
            if(item==null||assigning&&Text(item,"status")!="Active"||DispatchEquipment.Kind(item)!=kind)return "Select an active "+kind.ToLowerInvariant()+" from Equipment.";
            if(Number(data,"vendorId")!=Number(item,"vendorId"))return "The selected equipment must belong to this driver's company or Vendor.";
            var assigned=await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE is_active AND id_driver<>@id AND profile->>@field=@equipment",ct,("id",Number(before??new(),"driverId")??Number(data,"linkDriverId")??0),("field",key),("equipment",id.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            if(assigning&&assigned>0)return "This equipment is already assigned to another active driver.";
            data[kind.ToLowerInvariant()]=Text(item,"number");data[kind.ToLowerInvariant()+"Type"]=Text(item,"group");
        }
        return null;
    }
    static async Task<string?> ApplyDriverDirectoryDefaults(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject after,JsonObject input,JsonObject? before,CancellationToken ct){
        var driver=(await Rows(cn,tx,"SELECT (profile||jsonb_build_object('id',id_driver,'active',is_active))::text FROM dispatch.driver WHERE id_driver=@id",ct,("id",Id(after,"driverId")))).OfType<JsonObject>().SingleOrDefault();
        if(driver==null||!Flag(driver,"active"))return "Select an active driver.";
        var equipment=await ReadEquipment(cn,tx,ct);after["vendorId"]=null;
        if(Text(after,"vendor")==""&&Text(driver,"vendorName")!="")after["vendor"]=Text(driver,"vendorName");
        if(Text(after,"vendor")!=""&&Text(driver,"vendorName")!=""&&Text(after,"vendor")!=Text(driver,"vendorName"))return "This driver is not authorized for the selected Vendor.";
        foreach(var key in new[]{"truck","trailer"}){
            if(input.ContainsKey(key)&&Text(input,key)=="")after[key+"Id"]=null;
            if(Text(input,key)==""&&Text(before??new(),key)==""&&Number(driver,key+"Id") is {} linked){
                var item=equipment.OfType<JsonObject>().SingleOrDefault(e=>Id(e)==linked);
                if(item==null||Text(item,"status")!="Active")return "The driver's linked equipment is inactive. Update Internal Drivers first.";
                after[key]=Text(item,"number");after[key+"Id"]=linked;
            }
            if(Number(input,key+"Id") is {} selected){
                var item=equipment.OfType<JsonObject>().SingleOrDefault(e=>Id(e)==selected&&Text(e,"status")=="Active"&&DispatchEquipment.Kind(e)==(key=="truck"?"Truck":"Trailer"));
                if(item==null)return "Select active, compatible equipment.";after[key]=Text(item,"number");after[key+"Id"]=selected;
            }
            var matches=equipment.OfType<JsonObject>().Where(e=>Text(e,"number").Equals(Text(after,key),StringComparison.OrdinalIgnoreCase)).ToArray();
            if(Text(after,key)!=""&&matches.Length==0&&Number(driver,"directoryUserId")>0)return "Select registered equipment from Settings / Equipment.";
            if(Text(after,key)!=""&&matches.Length>0){var item=matches.SingleOrDefault(e=>Text(e,"vendorName")==Text(after,"vendor"))??(matches.Length==1?matches[0]:null);if(item==null)return "Select equipment using its owner and number.";
                if(Text(item,"status")!="Active"||DispatchEquipment.Kind(item)!=(key=="truck"?"Truck":"Trailer"))return "Select active, compatible equipment.";
                if(Number(item,"vendorId")!=null&&Text(item,"vendorName")!=Text(after,"vendor"))return "Equipment is not authorized for this Vendor.";
                after[key+"Id"]=Id(item);
            }
        }
        if(Text(after,"vendor")!=""){
            var accounts=await ReadAccounts(cn,tx,ct);var vendor=accounts.OfType<JsonObject>().SingleOrDefault(a=>!Flag(a,"deleted")&&DispatchAccount.IsVendor(a)&&Text(a,"name")==Text(after,"vendor"));
            if(vendor!=null&&Text(vendor,"status")=="Inactive")return "The selected Vendor is inactive.";
            if(vendor!=null&&Flag(vendor,"restrictEquipment")&&Text(driver,"vendorName")!=Text(vendor,"name"))return "Select an authorized driver for this Vendor.";
            if(vendor!=null&&Flag(vendor,"restrictEquipment"))foreach(var key in new[]{"truck","trailer"})if(Text(after,key)!=""&&!equipment.OfType<JsonObject>().Any(e=>Id(e)==Number(after,key+"Id")&&Number(e,"vendorId")==Id(vendor)))return "Select equipment authorized for the selected Vendor.";
            if(vendor!=null)after["vendorId"]=Id(vendor);
        }
        return null;
    }
}
