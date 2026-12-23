using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadMaterials(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'createdAt',(SELECT min(created_at) FROM dispatch.change_log origin WHERE origin.entity='workspace_material' AND origin.entity_id=latest.entity_id),'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_material' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    static async Task<string?> ValidateOrderMaterialCatalog(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject? before,JsonObject after,CancellationToken ct){
        var active=(await ReadMaterials(cn,tx,ct)).OfType<JsonObject>().Where(m=>Text(m,"status")=="Active").Select(m=>Text(m,"name")).ToHashSet(StringComparer.Ordinal);
        var historical=new HashSet<string>(StringComparer.Ordinal);if(before!=null){historical.Add(Text(before,"material"));if(before["orderMaterials"] is JsonArray oldRows)foreach(var row in oldRows.OfType<JsonObject>())historical.Add(Text(row,"material"));}
        var selected=new List<string>{Text(after,"material")};if(after["orderMaterials"] is JsonArray rows)selected.AddRange(rows.OfType<JsonObject>().Select(row=>Text(row,"material")));
        if(selected.Any(name=>name!=""&&!active.Contains(name)&&!historical.Contains(name)))return "Select an active registered material. Create materials in Settings / Materials before using them on an order.";
        return null;
    }
    public async Task<JsonArray> Materials(CancellationToken ct){await using var cn=await Open(ct);return await ReadMaterials(cn,null,ct);}
    public async Task<Resultado> SaveMaterial(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchMaterial.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadMaterials(cn,tx,ct);
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==request.Id):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Material changed. Refresh Materials before saving.");
        if(data["typeId"]!=null){
            var type=(await ReadMaterialTypes(cn,tx,ct)).OfType<JsonObject>().SingleOrDefault(t=>Id(t)==Number(data,"typeId"));
            if(type==null||Text(type,"status")=="Inactive"&&Number(before??new(),"typeId")!=Id(type))return Resultado.Mal("Select an active registered material type.");
            data["type"]=Text(type,"name");
        }else if(before==null||Text(before,"type")!=Text(data,"type"))return Resultado.Mal("Select a registered material type before saving the material.");
        data["company"]=Text(await ReadCompany(cn,tx,ct),"company");
        string Normalize(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        if(rows.OfType<JsonObject>().Any(r=>Id(r)!=request.Id&&(Normalize(Text(r,"name"))==Normalize(Text(data,"name"))||Text(data,"external")!=""&&Normalize(Text(r,"external"))==Normalize(Text(data,"external")))))return Resultado.Mal("Material name or accounting ID already exists, including inactive materials.");
        var id=request.Id??rows.OfType<JsonObject>().Select(r=>Id(r)).DefaultIfEmpty(0).Max()+1;await Audit(cn,tx,"material",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch material saved.",new{id});
    }
}
