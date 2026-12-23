using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static string CatalogKey(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    static Task<JsonArray> ReadMaterialTypes(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'createdAt',(SELECT min(created_at) FROM dispatch.change_log origin WHERE origin.entity='workspace_material_type' AND origin.entity_id=latest.entity_id),'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_material_type' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> MaterialTypes(CancellationToken ct){await using var cn=await Open(ct);return await ReadMaterialTypes(cn,null,ct);}
    public async Task<Resultado> SaveMaterialType(WorkspaceCommand request,string actor,string? ip,CancellationToken ct){
        if(request.Data.Any(p=>!new[]{"name","external","status"}.Contains(p.Key)))return Resultado.Mal("Unknown material type field.");
        var input=(JsonObject)request.Data.DeepClone();input["type"]="Other";input["unit"]="TON";input["status"]??="Active";
        var (parsed,error)=DispatchMaterial.Parse(input);if(error!=null)return Resultado.Mal(error);
        var data=new JsonObject();foreach(var key in new[]{"name","external","status"})data[key]=parsed[key]?.DeepClone();
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var rows=await ReadMaterialTypes(cn,tx,ct);var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(t=>Id(t)==request.Id):null;
        if(request.Id!=null&&(before==null||Id(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Material type changed. Refresh Material Types before saving.");
        if(rows.OfType<JsonObject>().Any(t=>Id(t)!=request.Id&&(CatalogKey(Text(t,"name"))==CatalogKey(Text(data,"name"))||Text(data,"external")!=""&&CatalogKey(Text(t,"external"))==CatalogKey(Text(data,"external")))))return Resultado.Mal("Material type name or External ID already exists.");
        data["company"]=Text(await ReadCompany(cn,tx,ct),"company");
        var id=request.Id??rows.OfType<JsonObject>().Select(t=>Id(t)).DefaultIfEmpty(0).Max()+1;
        await Audit(cn,tx,"material_type",id,before,data,actor,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Material type saved.",new{id});
    }
}
