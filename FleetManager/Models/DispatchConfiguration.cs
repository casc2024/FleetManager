using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Globalization;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Models;
public static class DispatchConfiguration
{
    public static JsonObject Defaults(int delay=300)=>new(){["exitDelay"]=delay,["autoEnd"]=false,["autoFence"]=true,["radius"]=150,["dateFormat"]="MM/DD/YYYY",["revision"]=0};
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();if(input.Any(p=>!new[]{"exitDelay","autoEnd","autoFence","radius","dateFormat"}.Contains(p.Key)))return(data,"Unknown Dispatch configuration field.");
        foreach(var key in new[]{"exitDelay","radius"}){var n=Number(input,key);if(n==null||n!=decimal.Truncate(n.Value)||n<(key=="radius"?50:0)||n>(key=="radius"?2000:86400))return(data,key=="radius"?"Circle radius must be a whole number from 50 to 2000 meters.":"Geofence timer must be a whole number from 0 to 86400 seconds.");data[key]=n.Value;}
        foreach(var key in new[]{"autoEnd","autoFence"}){if(input[key] is not JsonValue v||!v.TryGetValue<bool>(out var flag))return(data,"Invalid order/site default.");data[key]=flag;}
        if(Text(input,"dateFormat")!="MM/DD/YYYY")return(data,"Dispatch uses the US date format MM/DD/YYYY.");data["dateFormat"]="MM/DD/YYYY";return(data,null);
    }
    public static DispatchFence? CoordinateFence(string text,int radius)
    {
        var m=Regex.Match(text,@"^\s*([-+]?\d+(?:\.\d+)?)\s*,\s*([-+]?\d+(?:\.\d+)?)\s*$");if(!m.Success)return null;
        var fence=new DispatchFence(double.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture),double.Parse(m.Groups[2].Value,CultureInfo.InvariantCulture),radius);return DispatchTracking.Valid(fence)?fence:null;
    }
}
