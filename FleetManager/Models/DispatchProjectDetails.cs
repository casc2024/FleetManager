using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;

public static class DispatchProjectDetails
{
    public static readonly string[] SharedFields=["materialVendorId","pickupAddress","deliveryAddress","supplier","pickupContact","deliveryContact","serviceClass","unitsPerHour","jobTimeHours","grossCapacity","loadsPerTruck","trucks","materialUnit","materialBuyPrice","materialSellPrice","documentUrl","driverNotes","orderNotes","internalNotes"];
    public static readonly string[] ProjectFields=[..SharedFields,"totalQuantity","siteRates","materialRates"];
    public static readonly string[] NumericFields=["unitsPerHour","jobTimeHours","grossCapacity","loadsPerTruck","trucks","totalQuantity","materialBuyPrice","materialSellPrice"];
    public static readonly string[] RateKeys=["customerRateType","vendorRateType","driverRateType","customerRate","vendorRate","driverRate"];
    public static readonly string[] MaterialKeys=["materialUnit","materialBuyPrice","materialSellPrice"];
    public static readonly string[] Units=["ton","load","yard","mile","hour","tonne","meter","foot","liter","bushel"];
    public static string Normalize(string text)=>Regex.Replace(text.Trim(),@"\s+"," ").ToUpperInvariant();
    public static bool SafeUrl(string value)=>Uri.TryCreate(value,UriKind.Absolute,out var url)&&url.Scheme is "https" or "http"&&string.IsNullOrEmpty(url.UserInfo);

    public static string? Validate(JsonObject data)
    {
        foreach(var key in NumericFields)if(data[key]!=null&&(Number(data,key)==null||Number(data,key)<0||Number(data,key)>(key=="trucks"?10000:1_000_000_000)))return "Enter a valid nonnegative "+key+".";
        if(Number(data,"trucks") is {} trucks&&decimal.Truncate(trucks)!=trucks)return "Trucks must be a whole number.";
        foreach(var key in new[]{"materialBuyPrice","materialSellPrice"})if(Number(data,key)>99_999_999)return key+" exceeds the allowed amount.";
        if(data["materialUnit"]!=null&&!Units.Contains(Text(data,"materialUnit")))return "Select a valid material unit.";
        if(Text(data,"documentUrl")!=""&&!SafeUrl(Text(data,"documentUrl")))return "Document URL must be an HTTP or HTTPS link without credentials.";
        foreach(var collection in new[]{"siteRates","materialRates"}){
            if(data[collection]==null)continue;
            if(data[collection] is not JsonArray rows||rows.Count>100)return "Maximum 100 "+collection+" rows.";
            var keys=new HashSet<string>(StringComparer.Ordinal);
            foreach(var node in rows){
                if(node is not JsonObject row||string.IsNullOrWhiteSpace(Text(row,"site"))||Text(row,"site").Length>160)return "Enter a pickup site for every rate row.";
                var material=collection=="materialRates";
                string[] allowed=material?["site","material","materialUnit","totalQuantity","materialBuyPrice","materialSellPrice"]:["site",..RateKeys];
                if(row.Any(p=>!allowed.Contains(p.Key)))return "Invalid fields in "+collection+".";
                foreach(var key in material?new[]{"site","material","materialUnit"}:new[]{"site","customerRateType","vendorRateType","driverRateType"})if(row[key] is not JsonValue value||!value.TryGetValue<string>(out var text)||text.Length>160||text.Any(char.IsControl))return "Invalid "+key+" in "+collection+".";
                if(material){
                    if(string.IsNullOrWhiteSpace(Text(row,"material"))||Text(row,"material").Length>120||!Units.Contains(Text(row,"materialUnit")))return "Enter a material and valid unit for every material rate.";
                    if(row["totalQuantity"]!=null&&(Number(row,"totalQuantity")==null||Number(row,"totalQuantity")<0||Number(row,"totalQuantity")>1_000_000_000))return "Invalid material quantity.";
                }else if(RateKeys.Where(k=>k.EndsWith("Type")).Any(k=>!RateTypes.Contains(Text(row,k))))return "Select Ton, Load, Yard, Mile or Hour for each site rate tier.";
                foreach(var key in material?new[]{"materialBuyPrice","materialSellPrice"}:new[]{"customerRate","vendorRate","driverRate"})if(Number(row,key)==null||Number(row,key)<0||Number(row,key)>99_999_999)return "Enter valid nonnegative rate amounts.";
                if(!keys.Add(Normalize(Text(row,"site"))+(material?"\u001f"+Normalize(Text(row,"material")):"")))return "Duplicate pickup site or site/material rate.";
            }
        }
        return null;
    }

    public static (JsonObject Defaults,bool SiteMatch,bool MaterialMatch) ForOrder(JsonObject project,JsonObject input)
    {
        var result=(JsonObject)project.DeepClone();
        var site=Normalize(input.ContainsKey("pickup")?Text(input,"pickup"):Text(project,"pickup"));
        var material=Normalize(input.ContainsKey("material")?Text(input,"material"):Text(project,"material"));
        var siteRow=(project["siteRates"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r=>Normalize(Text(r,"site"))==site);
        var materialRow=(project["materialRates"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(r=>Normalize(Text(r,"site"))==site&&Normalize(Text(r,"material"))==material);
        if(siteRow!=null)foreach(var key in RateKeys)result[key]=siteRow[key]?.DeepClone();
        if(materialRow!=null)foreach(var key in MaterialKeys)result[key]=materialRow[key]?.DeepClone();
        // Contract quantities are targets, never automatically repeated as an order's tonnage.
        return (result,siteRow!=null,materialRow!=null);
    }
}
