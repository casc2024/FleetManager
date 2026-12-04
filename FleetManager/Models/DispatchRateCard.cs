using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Models;
public record DispatchRateCardCommand(long? Id,int Revision,JsonObject Data,int FuelRevision,decimal FuelPct);
public static class DispatchRateCard
{
    public static readonly string[] Bases=["Ton","Load","Yard","Mile","Hour"];
    public static bool ValidFuel(decimal value)=>value is >=0 and <=1000&&value==decimal.Round(value,2);
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();var texts=new[]{"name","side","equipment","service","basis","status","addon"};var numbers=new[]{"rate","minimum","increment","addonAmount"};
        if(input.Any(p=>!texts.Concat(numbers).Concat(["accountId","projectId","primary","fuel"]).Contains(p.Key)))return(data,"Unknown Dispatch rate card field.");
        foreach(var key in texts){if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<string>(out _)))return(data,"Enter text for "+key+".");var text=Text(input,key).Trim();if(text.Length>(key=="name"?180:120)||text.Any(c=>char.IsControl(c)||c is '<' or '>'))return(data,"Invalid characters or length in "+key+".");data[key]=text;}
        if(Text(data,"name")==""||!Regex.IsMatch(Text(data,"name"),@"^[\p{L}\p{M}\p{N} &.,'’()#/+_%-]+$")||!Regex.IsMatch(Text(data,"name"),@"[\p{L}\p{N}]"))return(data,"Enter a valid rate name.");
        if(Text(data,"side") is not ("Customer" or "Vendor")||!Bases.Contains(Text(data,"basis"))||Text(data,"status") is not ("Active" or "Inactive"))return(data,"Select a valid side, basis and status.");
        if(!new[]{"","Pneumatic","End Dump","Bumper Trailer"}.Contains(Text(data,"equipment")))return(data,"Select a valid equipment scope.");
        foreach(var key in numbers){var n=input[key]==null&&key!="rate"?0:Number(input,key);var precision=key=="rate"?4:2;if(n==null||n<0||n>(key is "minimum" or "increment"?10000:99999999)||n!=decimal.Round(n.Value,precision))return(data,"Enter a valid nonnegative "+key+" with up to "+precision+" decimal places.");data[key]=n.Value;}
        if(Text(data,"basis")!="Hour"&&(Number(data,"minimum")>0||Number(data,"increment")>0))return(data,"Hourly minimum and increment apply only to Hour rate cards.");
        if(Number(data,"addonAmount")>0&&Text(data,"addon")=="")return(data,"Enter the default add-on name when its amount is greater than zero.");
        foreach(var key in new[]{"accountId","projectId"}){var id=Number(input,key);if(input[key]!=null&&(id==null||id<=0||id>long.MaxValue||id!=decimal.Truncate(id.Value)))return(data,"Select a valid "+key+" scope.");data[key]=id;}
        foreach(var key in new[]{"primary","fuel"}){if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<bool>(out _)))return(data,"Invalid rate card option.");data[key]=Flag(input,key);}
        return(data,null);
    }
}
