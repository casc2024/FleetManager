using System.Globalization;
using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;

public static class DispatchOrderForm
{
    public static readonly string[] JobFields=["customerRateCard","vendorRateCard","vendorRatePending","driverRatePending","running","etaEnabled"];
    public static readonly string[] PlanningFields=["projectQuantity","pickupOnsiteMinutes","deliveryOnsiteMinutes","routeTimeMinutes","distanceMiles","cycleTimeMinutes","truckTimeHours"];
    public static readonly string[] Fields=["requestorUserId","orderQuantity","haulMode","geofenceDelaySeconds","useProjectRates","projectCode","department","phaseName","phaseCode","projectMaterial","projectUnit","dispatchNumber","orderPo","orderZone","externalId","chargeToAccount","projectNotes","orderMaterials",..PlanningFields,..JobFields,..DispatchTruckPlan.Fields];
    public static readonly string[] NumericFields=["requestorUserId","orderQuantity","geofenceDelaySeconds",..PlanningFields,..DispatchTruckPlan.Numeric];
    public static readonly string[] BooleanFields=["useProjectRates","vendorRatePending","driverRatePending","running","etaEnabled"];
    public static int DefaultDelay(string? text)=>int.TryParse(text,NumberStyles.Integer,CultureInfo.InvariantCulture,out var n)&&n is >=0 and <=86400?n:300;

    public static string? Validate(JsonObject data)
    {
        if(data["orderMaterials"]!=null){
            if(data["orderMaterials"] is not JsonArray rows||rows.Count is <1 or >100)return "Enter 1 to 100 order materials.";
            foreach(var row in rows){
                if(row is not JsonObject material||material.Any(p=>!new[]{"material","quantity","unit","buyPrice","sellPrice"}.Contains(p.Key)))return "Invalid order material fields.";
                if(material["material"] is not JsonValue name||!name.TryGetValue<string>(out var text)||string.IsNullOrWhiteSpace(text)||text.Length>120||text.Any(char.IsControl))return "Enter a valid material name for each row.";
                if(!DispatchProjectDetails.Units.Contains(Text(material,"unit")))return "Select a valid unit for every material.";
                if(material["quantity"]!=null&&(Number(material,"quantity") is not {} materialQuantity||materialQuantity<0||materialQuantity>1_000_000_000))return "Enter a valid ordered material quantity.";
                if(Text(material,"unit")=="load"&&Number(material,"quantity") is {} loads&&loads!=decimal.Truncate(loads))return "Ordered material loads must be a whole number.";
                foreach(var key in new[]{"buyPrice","sellPrice"})if(Number(material,key) is not {} price||price<0||price>99_999_999)return "Enter valid material buy and sell prices.";
            }
        }
        foreach(var key in PlanningFields)if(data[key]!=null&&(Number(data,key) is not {} n||n<0||n>1_000_000_000))return "Enter a valid nonnegative "+key+".";
        foreach(var (key,max) in new[]{("projectCode",80),("department",200),("phaseName",160),("phaseCode",80),("projectMaterial",120)})if(Text(data,key).Length>max)return key+" is too long.";
        if(Text(data,"projectUnit")!=""&&!DispatchProjectDetails.Units.Contains(Text(data,"projectUnit")))return "Select a valid project unit.";
        if(data["orderQuantity"]!=null&&(Number(data,"orderQuantity")==null||Number(data,"orderQuantity")<0||Number(data,"orderQuantity")>1_000_000_000))return "Enter a valid nonnegative order quantity.";
        if(Number(data,"orderQuantity") is {} qty&&RateBasis(data,"customerRate")=="load"&&qty!=decimal.Truncate(qty))return "Order quantity in loads must be a whole number.";
        if(data["haulMode"]!=null&&Text(data,"haulMode") is not ("fixed" or "standing"))return "Select Fixed or Standing / Running haul mode.";
        if(data["geofenceDelaySeconds"]!=null&&(Number(data,"geofenceDelaySeconds") is not {} seconds||seconds<0||seconds>86400||seconds!=decimal.Truncate(seconds)))return "Geofence delay must be a whole number from 0 to 86400 seconds.";
        foreach(var key in BooleanFields)if(data[key]!=null&&(data[key] is not JsonValue v||!v.TryGetValue<bool>(out _)))return "Invalid "+key+".";
        foreach(var key in new[]{"customerRateCard","vendorRateCard"})if(data[key]!=null){
            if(data[key] is not JsonObject card||Text(card,"name").Length is <1 or >180||Text(card,"source") is not ("project" or "site")||Number(card,"projectId") is not >0||Number(card,"revision") is not >0||!RateTypes.Contains(Text(card,"basis"))||Number(card,"rate") is not >=0 or >99_999_999)return "Invalid saved rate card.";
        }
        return null;
    }

    public static string? Prepare(JsonObject project,JsonObject? before,JsonObject input,JsonObject patch,int defaultDelay)
    {
        // Addresses belong to the selected site; changing sites must not reuse an old address.
        foreach(var site in new[]{"pickup","delivery"}){
            var address=site+"Address";
            if(input.ContainsKey(address))continue;
            var source=before??project;
            if(input.ContainsKey(site)&&DispatchProjectDetails.Normalize(Text(input,site))!=DispatchProjectDetails.Normalize(Text(source,site)))patch[address]="";
        }
        // Keep the first ordered material compatible with existing job and ticket fields.
        if(input["orderMaterials"]!=null){
            if(Validate(new(){["orderMaterials"]=input["orderMaterials"]!.DeepClone()}) is {} materialError)return materialError;
            var first=(JsonObject)input["orderMaterials"]![0]!;
            foreach(var (target,source) in new[]{("material","material"),("materialUnit","unit"),("materialBuyPrice","buyPrice"),("materialSellPrice","sellPrice")})patch[target]=first[source]?.DeepClone();
        }
        if(before==null||Number(before,"projectId")!=Number(project,"id"))
            foreach(var (target,source) in new[]{("projectCode","code"),("department","department"),("phaseName","phaseName"),("phaseCode","phaseCode"),("projectMaterial","material"),("projectQuantity","totalQuantity"),("projectUnit","materialUnit"),("projectNotes","instructions")})
                if(!input.ContainsKey(target))patch[target]=project[source]?.DeepClone();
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
        if(after["orderMaterials"] is JsonArray rows&&rows.FirstOrDefault() is JsonObject first)
            foreach(var (target,source) in new[]{("material","material"),("unit","materialUnit"),("buyPrice","materialBuyPrice"),("sellPrice","materialSellPrice")})first[target]=after[source]?.DeepClone();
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
