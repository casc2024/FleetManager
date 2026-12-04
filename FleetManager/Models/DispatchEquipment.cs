using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Models;
public static class DispatchEquipment
{
    public static readonly string[] Groups=["TRUCK CT","TRAILER CT","TRUCK T","TRAILER T","TRUCK BUMPER","TRAILER BUMPER","TRUCK OTHER","TRAILER OTHER"];
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();if(input.Any(p=>!new[]{"number","group","ownership","vendorId","external","status","notes"}.Contains(p.Key)))return(data,"Unknown Dispatch equipment field.");
        foreach(var key in new[]{"number","group","ownership","external","status","notes"}){
            if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<string>(out _)))return(data,"Enter text for "+key+".");var text=Text(input,key).Trim();
            if(text.Length>(key=="notes"?1600:key=="external"?120:40)||text.Any(c=>char.IsControl(c)&&!(key=="notes"&&c is '\n' or '\r' or '\t')||c is '<' or '>'))return(data,"Invalid characters or length in "+key+".");data[key]=text;
        }
        var number=Text(data,"number");if(number==""||!Regex.IsMatch(number,@"^[\p{L}\p{N}][\p{L}\p{N} ._/#-]*$"))return(data,"Enter a valid equipment number using letters, numbers and standard separators.");data["number"]=number.ToUpperInvariant();
        if(!Groups.Contains(Text(data,"group")))return(data,"Select a valid equipment type.");
        if(Text(data,"ownership") is not ("Internal" or "External"))return(data,"Select Internal or External ownership.");
        if(Text(data,"status") is not ("Active" or "Inactive"))return(data,"Select Active or Inactive status.");
        if(Text(data,"external")!=""&&!Regex.IsMatch(Text(data,"external"),@"^[\p{L}\p{N} ._:/#-]+$"))return(data,"Enter a valid external ID.");
        var vendor=Number(input,"vendorId");if(input["vendorId"]!=null&&(vendor==null||vendor<=0||vendor>long.MaxValue||vendor!=decimal.Truncate(vendor.Value)))return(data,"Select a valid Dispatch vendor account.");data["vendorId"]=vendor;return(data,null);
    }
}
