using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadMaterials(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_material' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> Materials(CancellationToken ct){await using var cn=await Open(ct);return await ReadMaterials(cn,null,ct);}
    public async Task<Resultado> SaveMaterial(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchMaterial.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadMaterials(cn,tx,ct);
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==request.Id):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Material changed. Refresh Materials before saving.");
        string Normalize(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        if(rows.OfType<JsonObject>().Any(r=>Id(r)!=request.Id&&(Normalize(Text(r,"name"))==Normalize(Text(data,"name"))||Text(data,"external")!=""&&Normalize(Text(r,"external"))==Normalize(Text(data,"external")))))return Resultado.Mal("Material name or accounting ID already exists, including inactive materials.");
        var id=request.Id??rows.OfType<JsonObject>().Select(r=>Id(r)).DefaultIfEmpty(0).Max()+1;await Audit(cn,tx,"material",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch material saved.",new{id});
    }
}
