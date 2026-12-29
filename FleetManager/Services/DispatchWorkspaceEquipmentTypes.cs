using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadEquipmentTypes(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'createdAt',created_at))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at FROM dispatch.change_log
          WHERE entity='workspace_equipment_type' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> EquipmentTypes(CancellationToken ct){await using var cn=await Open(ct);return await ReadEquipmentTypes(cn,null,ct);}
    public async Task<Resultado> SaveEquipmentType(WorkspaceCommand request,string actor,string? ip,CancellationToken ct){
        var input=request.Data;var data=new JsonObject();
        if(input.Any(p=>!new[]{"name","external","accountingId","status","defaultGrossCapacity","capacityUnit","materialIds","grossCapacities"}.Contains(p.Key)))return Resultado.Mal("Unknown equipment type field.");
        foreach(var key in new[]{"name","external","accountingId","status"}){
            if(input[key]!=null&&(input[key] is not JsonValue value||!value.TryGetValue<string>(out _)))return Resultado.Mal("Enter text for "+key+".");
            var text=Text(input,key).Trim();if(text.Length>120||text.Any(c=>char.IsControl(c)||c is '<' or '>'))return Resultado.Mal("Invalid text for "+key+".");data[key]=text;
        }
        if(Text(data,"name")=="")return Resultado.Mal("Enter an equipment type name.");
        if(Text(data,"status")=="")data["status"]="Active";if(Text(data,"status") is not ("Active" or "Inactive"))return Resultado.Mal("Select Active or Inactive status.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var rows=await ReadEquipmentTypes(cn,tx,ct);var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==request.Id):null;
        if(request.Id!=null&&(before==null||Id(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Equipment type changed. Refresh Equipment Types before saving.");
        if(rows.OfType<JsonObject>().Any(r=>Id(r)!=request.Id&&(CatalogKey(Text(r,"name"))==CatalogKey(Text(data,"name"))||Text(data,"external")!=""&&CatalogKey(Text(r,"external"))==CatalogKey(Text(data,"external")))))return Resultado.Mal("Equipment type name or External ID already exists.");
        var materials=(await ReadMaterials(cn,tx,ct)).OfType<JsonObject>().ToArray();
        var previousMaterials=(before?["materialIds"] as JsonArray??new()).Select(n=>n?.ToString()).Concat((before?["grossCapacities"] as JsonArray??new()).OfType<JsonObject>().SelectMany(r=>(r["materialIds"] as JsonArray??new()).Select(n=>n?.ToString()))).ToHashSet();
        string? Capacity(JsonObject source,JsonObject target,string key,JsonObject? old){
            var capacity=Number(source,key);if(source[key]!=null&&(capacity is not >0 or >100000||capacity!=decimal.Truncate(capacity.Value)))return "Gross Capacity must be a whole number between 1 and 100000.";
            var unit=Text(source,"capacityUnit").ToLowerInvariant();if(unit=="")unit="ton";if(unit is not ("ton" or "yard" or "load" or "lb"))return "Select a valid capacity unit.";
            if(source["materialIds"]!=null&&source["materialIds"] is not JsonArray)return "Select registered allowed materials.";
            var ids=source["materialIds"] as JsonArray??new();if(ids.Count>500)return "Select at most 500 allowed materials.";
            var allowedOld=previousMaterials;var seen=new HashSet<long>();
            foreach(var node in ids){if(node is not JsonValue v||!v.TryGetValue<long>(out var id)||id<=0||!seen.Add(id)||!materials.Any(m=>Id(m)==id&&(Text(m,"status")=="Active"||allowedOld.Contains(id.ToString()))))return "Select active registered materials without duplicates.";}
            target[key]=capacity;target["capacityUnit"]=unit;target["materialIds"]=ids.DeepClone();return null;
        }
        if(Capacity(input,data,"defaultGrossCapacity",before) is {} capacityError)return Resultado.Mal(capacityError);
        if(input["grossCapacities"]!=null&&input["grossCapacities"] is not JsonArray)return Resultado.Mal("Enter valid additional gross capacities.");
        var extra=input["grossCapacities"] as JsonArray??new();if(extra.Count>20)return Resultado.Mal("Add at most 20 gross capacities.");var capacities=new JsonArray();
        foreach(var node in extra){if(node is not JsonObject row||row.Any(p=>p.Key is not ("capacity" or "capacityUnit" or "materialIds"))||row["capacity"]==null)return Resultado.Mal("Each additional gross capacity requires a capacity and unit.");var parsed=new JsonObject();if(Capacity(row,parsed,"capacity",null) is {} error)return Resultado.Mal(error);capacities.Add(parsed);}
        data["grossCapacities"]=capacities;data["company"]=Text(await ReadCompany(cn,tx,ct),"company");
        var id=request.Id??rows.OfType<JsonObject>().Select(r=>Id(r)).DefaultIfEmpty(0).Max()+1;await Audit(cn,tx,"equipment_type",id,before,data,actor,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Equipment type saved.",new{id});
    }
}
