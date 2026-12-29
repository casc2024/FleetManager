using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Models;
public static class DispatchEquipment
{
    public static readonly string[] Groups=["TRUCK CT","TRAILER CT","TRUCK T","TRAILER T","TRUCK BUMPER","TRAILER BUMPER","TRUCK OTHER","TRAILER OTHER","End Dump","Live Bottom","Other","Pneumatic","Semi Truck/Trailer","Side Dump","Single Axle","Tandem","Tandem Pup","Tri-Axle Dump Truck","Truck and Pup","Bumper Truck","Bumper Trailer"];
    public static string Kind(JsonObject d)=>Text(d,"kind") is "Truck" or "Trailer"?Text(d,"kind"):Text(d,"group").StartsWith("TRAILER")||Text(d,"group")=="Bumper Trailer"?"Trailer":"Truck";
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();if(input.Any(p=>!new[]{"number","group","ownership","vendorId","external","status","notes","kind","homeBase","licensePlate","accountingId","zone","labels","compliance","share","capacity","capacityUnit","equipmentTypeId"}.Contains(p.Key)))return(data,"Unknown Dispatch equipment field.");
        foreach(var key in new[]{"number","group","ownership","external","status","notes","kind","homeBase","licensePlate","accountingId","zone","labels","compliance","capacityUnit"}){
            if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<string>(out _)))return(data,"Enter text for "+key+".");var text=Text(input,key).Trim();
            if(text.Length>(key=="notes"?1600:new[]{"homeBase","labels","compliance"}.Contains(key)?500:new[]{"external","accountingId","zone","group"}.Contains(key)?120:40)||text.Any(c=>char.IsControl(c)&&!(key=="notes"&&c is '\n' or '\r' or '\t')||c is '<' or '>'))return(data,"Invalid characters or length in "+key+".");data[key]=text;
        }
        var number=Text(data,"number");if(number==""||!Regex.IsMatch(number,@"^[\p{L}\p{N}][\p{L}\p{N} ._/#-]*$"))return(data,"Enter a valid equipment number using letters, numbers and standard separators.");data["number"]=number.ToUpperInvariant();
        if(Text(data,"kind")!=""&&Text(data,"kind") is not ("Truck" or "Trailer"))return(data,"Select Truck or Trailer.");data["kind"]=Kind(data);
        if(input["share"]!=null&&(input["share"] is not JsonValue share||!share.TryGetValue<bool>(out _)))return(data,"Invalid equipment sharing option.");data["share"]=Flag(input,"share");
        if(Text(data,"group")=="")return(data,"Select a valid equipment type.");
        if(Text(data,"group").StartsWith("TRUCK")&&Text(data,"kind")!="Truck"||Text(data,"group").StartsWith("TRAILER")&&Text(data,"kind")!="Trailer")return(data,"Equipment kind must match the registered truck or trailer type.");
        if(Text(data,"ownership") is not ("Internal" or "External"))return(data,"Select Internal or External ownership.");
        if(Text(data,"status") is not ("Active" or "Inactive" or "Down"))return(data,"Select Active or Inactive status.");
        if(Text(data,"external")!=""&&!Regex.IsMatch(Text(data,"external"),@"^[\p{L}\p{N} ._:/#-]+$"))return(data,"Enter a valid external ID.");
        var capacity=Number(input,"capacity");if(input["capacity"]!=null&&(capacity==null||capacity<=0||capacity>100000||capacity!=decimal.Truncate(capacity.Value)))return(data,"Capacity must be a whole number between 1 and 100000.");data["capacity"]=capacity;
        data["capacityUnit"]=Text(input,"capacityUnit")==""?"ton":Text(input,"capacityUnit");if(Text(data,"capacityUnit") is not ("ton" or "yard" or "load" or "lb"))return(data,"Select a valid capacity unit.");
        var vendor=Number(input,"vendorId");if(input["vendorId"]!=null&&(vendor==null||vendor<=0||vendor>long.MaxValue||vendor!=decimal.Truncate(vendor.Value)))return(data,"Select a valid Dispatch vendor account.");data["vendorId"]=vendor;return(data,null);
    }
}
