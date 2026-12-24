using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;

public static class DispatchJobEquipment
{
    public static readonly string[] Types = DispatchTruckPlan.TruckTypes.Concat(DispatchEquipment.Groups).Distinct().ToArray();
    public static bool Editable(JsonObject job, bool hasTickets) => Number(job,"assignedCompanyId") is not >0 && !hasTickets && !Flag(job,"workApproved") && !Flag(job,"payableApproved") && !Flag(job,"receivableApproved") && Text(job,"startAt")=="" && Text(job,"endAt")=="" &&
        Text(job,"status") is "Unassigned" or "Assigned" or "Sent" or "Accepted" or "Declined";

    public static bool MatchesType(JsonObject item,string type)
    {
        string Normalize(string value)=>value.Replace("-","").Replace(" ","").ToLowerInvariant() switch {
            "pneumatictanker"=>"pneumatic", var other=>other
        };
        var group=Text(item,"group");
        // Older catalogs describe tractor classes rather than body/trailer types.
        return type is "" or "Other" || group.StartsWith("TRUCK",StringComparison.Ordinal) ||
            group=="Other" || Normalize(group)==Normalize(type);
    }

    public static (JsonObject? Data,string? Error) Apply(JsonObject before,JsonObject input,JsonArray equipment,bool hasTickets)
    {
        if(!Editable(before,hasTickets))return(null,"Equipment cannot be changed after work starts, tickets are recorded or the job is closed.");
        if(input.Count==0||input.Any(p=>p.Key is not ("equipmentType" or "truckId" or "trailerId")))return(null,"Only truck type, truck and trailer can be changed here.");
        var after=Merge("job",before,new());
        if(input.ContainsKey("equipmentType")){
            if(input["equipmentType"] is not JsonValue value||!value.TryGetValue<string>(out var type)||!Types.Contains(type))return(null,"Select a valid truck type.");
            after["equipmentType"]=type;
        }
        foreach(var (key,kind) in new[]{("truck","Truck"),("trailer","Trailer")}){
            var field=key+"Id";
            if(input.ContainsKey(field)){
                if(input[field]==null){after[field]=null;after[key]="";continue;}
                var selected=Number(input,field);
                if(selected is not >0||selected>long.MaxValue||selected!=decimal.Truncate(selected.Value))return(null,"Select a registered "+key+".");
                after[field]=selected;
            }
            if(Number(after,field) is not {} id)continue;
            var item=equipment.OfType<JsonObject>().SingleOrDefault(e=>Number(e,"id")==id);
            if(item==null||item.ContainsKey("ownershipVerified")&&!Flag(item,"ownershipVerified")||Text(item,"status")!="Active"||DispatchEquipment.Kind(item)!=kind)return(null,"Select an active "+key+" from Equipment Management.");
            if(Number(after,"vendorId") is {} vendor ? Number(item,"vendorId")!=vendor :
                Number(item,"vendorId")!=null ? Text(after,"vendor")==""||Text(item,"vendorName")!=Text(after,"vendor") : Text(after,"vendor")!="")
                return(null,"The selected equipment must belong to this job's company or Vendor.");
            if(key=="truck"&&!MatchesType(item,Text(after,"equipmentType")))return(null,"Select a truck compatible with the selected truck type.");
            after[key]=Text(item,"number");
        }
        return(after,null);
    }
}
