using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Models;

public sealed record TruckPlan(int Trucks,decimal PerTruck,string Unit,decimal? Capacity,string CapacityUnit,int LoadsPerTruck,int TotalLoads,decimal TotalQuantity,decimal? EstimatedTons,bool Running);
public static class DispatchTruckPlan
{
    public static readonly string[] Units=["load","tonne","ton","yard","meter","foot","liter","hour","bushel"];
    public static readonly string[] TruckTypes=["Tri-Axle Dump Truck","End Dump","Side Dump","Live-Bottom","Truck and Pup","Semi Truck/Trailer","Other","Triaxle/Triaxle Pup","Triaxle/Tandem Pup","Pneumatic Tanker","Bumper Trailer"];
    public static readonly string[] Fields=["truckCount","quantityPerTruck","orderUnit","truckCapacity","capacityUnit","running","etaEnabled","plannedLoads","plannedQuantity"];
    public static readonly string[] Numeric=["truckCount","quantityPerTruck","truckCapacity","plannedLoads","plannedQuantity"];
    // Derived totals and display-only ETA preferences are not allocation edits.
    // JSON number representations and absent unchecked flags are equivalent.
    public static string[] ChangedAllocationFields(JsonObject before,JsonObject after)=>new[]{"quantityPerTruck","orderUnit","truckCapacity","capacityUnit","running"}.Where(key=>key=="running"?Flag(before,key)!=Flag(after,key):key is "quantityPerTruck" or "truckCapacity"?Number(before,key)!=Number(after,key):Text(before,key)!=Text(after,key)).ToArray();
    public static (TruckPlan? Plan,string? Error) Calculate(JsonObject data)
    {
        var n=Number(data,"truckCount");var q=Number(data,"quantityPerTruck");var c=Number(data,"truckCapacity");var unit=Text(data,"orderUnit");var capacityUnit=Text(data,"capacityUnit");
        if(n is not >0 or >100||n!=decimal.Truncate(n.Value))return(null,"Number of Trucks must be a whole number from 1 to 100.");
        if(q is not >0 or >1_000_000_000)return(null,"Quantity per Truck must be greater than zero and at most 1,000,000,000.");
        if(!Units.Contains(unit)||!Units.Contains(capacityUnit))return(null,"Select valid order and capacity units. Ton and Tonne are different units.");
        if(c!=null&&c is not >0 or >1_000_000_000)return(null,"Truck Capacity must be positive.");
        decimal loads;
        if(unit=="load"){if(q!=decimal.Truncate(q.Value))return(null,"Loads per truck must be a whole number.");loads=q.Value;}
        else if(unit=="hour")loads=0;
        else {if(unit!=capacityUnit||c==null)return(null,"Physical planning requires a positive capacity in the same unit. Ton and Tonne are not interchangeable.");loads=decimal.Ceiling(q.Value/c.Value);}
        if(loads*n>10000)return(null,"A plan may contain at most 10,000 loads. Reduce the quantity or split the order.");
        decimal? tons=unit=="ton"?n*q:unit=="load"&&capacityUnit=="ton"&&c!=null?n*loads*c:null;
        return(new((int)n.Value,q.Value,unit,c,capacityUnit,(int)loads,(int)(n.Value*loads),n.Value*q.Value,tons,Flag(data,"running")),null);
    }
    public static bool Released(JsonObject job)=>Text(job,"releasedAt")!=""&&Text(job,"status") is not ("Assigned" or "Unassigned" or "Declined" or "Cancelled");
}
