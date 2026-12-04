using System.Globalization;
using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;

public static class DispatchOrderForm
{
    public static readonly string[] JobFields=["customerRateCard","vendorRateCard","vendorRatePending","driverRatePending"];
    public static readonly string[] Fields=["orderQuantity","haulMode","geofenceDelaySeconds","useProjectRates",..JobFields];
    public static readonly string[] NumericFields=["orderQuantity","geofenceDelaySeconds"];
    public static readonly string[] BooleanFields=["useProjectRates","vendorRatePending","driverRatePending"];
    public static int DefaultDelay(string? text)=>int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var n)&&n is >=0 and <=86400?n:300;

    public static string? Validate(JsonObject data)
    {
        if(data["orderQuantity"]!=null&&(Number(data,"orderQuantity")==null||Number(data,"orderQuantity")<0||Number(data,"orderQuantity")>1_000_000_000))return "Enter a valid nonnegative order quantity.";
        if(Number(data,"orderQuantity") is {} qty&&RateBasis(data,"customerRate")=="load"&&qty!=decimal.Truncate(qty))return "Order quantity in loads must be a whole number.";
        if(data["haulMode"]!=null&&Text(data,"haulMode") is not ("fixed" or "standing"))return "Select Fixed or Standing / Running haul mode.";
        if(data["geofenceDelaySeconds"]!=null&&(Number(data,"geofenceDelaySeconds") is not {} seconds||seconds<0||seconds>86400||seconds!=decimal.Truncate(seconds)))return "Geofence delay must be a whole number from 0 to 86400 seconds.";
        foreach(var key in BooleanFields)if(data[key]!=null&&(data[key] is not JsonValue v||!v.TryGetValue<bool>(out _)))return "Invalid "+key+".";
        foreach(var key in new[]{"customerRateCard","vendorRateCard"})if(data[key]!=null){
            if(data[key] is not JsonObject card||Text(card,"name").Length is <1 or >180||Text(card,"source") is not ("project" or "site")||Number(card,"projectId") is not >0||Number(card,"revision") is not >0||!new[]{"ton","load","hour"}.Contains(Text(card,"basis"))||Number(card,"rate") is not >=0 or >99_999_999)return "Invalid saved rate card.";
        }
        return null;
    }

    public static string? Prepare(JsonObject project,JsonObject? before,JsonObject input,JsonObject patch,int defaultDelay)
    {
        if(input.ContainsKey("geofenceDelaySeconds")){
            var seconds=input["geofenceDelaySeconds"]==null?defaultDelay:Number(input,"geofenceDelaySeconds");
            if(seconds==null||seconds<0||seconds>86400||seconds!=decimal.Truncate(seconds.Value))return "Geofence delay must be a whole number from 0 to 86400 seconds.";
            patch["geofenceDelaySeconds"]=(int)seconds.Value;
        }
        foreach(var side in new[]{"customer","vendor"}){
            string idKey=side+"RateCardId",snapshotKey=side+"RateCard";
            if(!input.ContainsKey(idKey)){
                if(input[snapshotKey]!=null)return "Select a rate card rather than submitting a card snapshot.";
                continue;
            }
            if(input[idKey] is not JsonValue value||!value.TryGetValue<string>(out var id))return "Invalid rate card selection.";
            if(id==""){patch[snapshotKey]=null;continue;}
            if(id=="saved"){
                if(before?[snapshotKey] is not JsonObject old||Number(before,"projectId")!=Number(project,"id"))return "The saved rate card is unavailable for this project.";
                patch[snapshotKey]=old.DeepClone();continue;
            }
            if(Number(input,"rateProjectRevision")!=Number(project,"revision"))return "Project rate cards changed. Refresh the selection before saving.";
            JsonObject source;string name;
            if(id=="project"){source=project;name="Project default";}
            else if(id.StartsWith("site:",StringComparison.Ordinal)&&int.TryParse(id[5..],out var index)&&project["siteRates"] is JsonArray rows&&index>=0&&index<rows.Count&&rows[index] is JsonObject row){
                var site=input.ContainsKey("pickup")?Text(input,"pickup"):before==null?Text(project,"pickup"):Text(before,"pickup");
                if(DispatchProjectDetails.Normalize(Text(row,"site"))!=DispatchProjectDetails.Normalize(site))return "The selected site rate does not match the pickup.";
                source=row;name="Pickup: "+Text(row,"site");
            }else return "Rate card not found on this project.";
            var rateKey=side+"Rate";patch[rateKey]=source[rateKey]?.DeepClone()??JsonValue.Create(0);
            patch[rateKey+"Type"]=RateBasis(source,rateKey);
            patch[snapshotKey]=new JsonObject{["name"]=name,["source"]=id=="project"?"project":"site",["projectId"]=project["id"]!.DeepClone(),["revision"]=project["revision"]!.DeepClone(),["basis"]=RateBasis(source,rateKey),["rate"]=patch[rateKey]!.DeepClone()};
            if(side=="vendor")patch["vendorRatePending"]=false;
        }
        if(input.ContainsKey("useProjectRates")){
            if(input["useProjectRates"] is not JsonValue flag||!flag.TryGetValue<bool>(out var enabled))return "Invalid project/manual rate option.";
            var card=patch.ContainsKey("vendorRateCard")?patch["vendorRateCard"]:before?["vendorRateCard"];
            patch["vendorRatePending"]=!enabled&&card==null;
            patch["driverRatePending"]=!enabled;
        }
        if(input.ContainsKey("orderQuantity")){
            var qty=Number(input,"orderQuantity");
            var basis=patch["customerRateType"]?.ToString()??(before==null?RateBasis(project,"customerRate"):RateBasis(before,"customerRate"));
            if(basis=="ton")patch["requestedTons"]=qty??0;
            if(basis=="load"&&qty!=null)patch["requestedLoads"]=qty.Value;
        }
        return null;
    }

    public static void NormalizeSnapshots(JsonObject after,JsonObject patch)
    {
        foreach(var side in new[]{"customer","vendor"}){
            string key=side+"Rate",cardKey=key+"Card";
            if(after[cardKey] is JsonObject card&&(Text(card,"basis")!=RateBasis(after,key)||Number(card,"rate")!=Number(after,key)))after[cardKey]=null;
        }
        foreach(var side in new[]{"vendor","driver"})if(patch.ContainsKey(side+"Rate")&&!patch.ContainsKey(side+"RatePending"))after[side+"RatePending"]=false;
    }
    public static decimal? Forecast(JsonObject data,string side)
    {
        if(Flag(data,side+"RatePending")||Number(data,"orderQuantity") is not {} qty)return null;
        var basis=RateBasis(data,side+"Rate");
        if(basis!=RateBasis(data,"customerRate"))return null;
        return Math.Round(qty*(Number(data,side+"Rate")??0),2,MidpointRounding.AwayFromZero);
    }
}
