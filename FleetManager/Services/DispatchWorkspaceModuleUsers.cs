using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    // Dispatch-only directory aggregates. No security repository, login account or driver mutation.
    static Task<JsonArray> ReadModuleUsers(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_module_user' ORDER BY entity_id,id DESC) latest
        ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> ModuleUsers(CancellationToken ct){await using var cn=await Open(ct);var users=await ReadModuleUsers(cn,null,ct);return new JsonArray(users.OfType<JsonObject>().Where(u=>!Flag(u,"deleted")).Select(u=>u.DeepClone()).ToArray());}
    public async Task<Resultado> SaveModuleUser(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchModuleUser.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadModuleUsers(cn,tx,ct);
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(u=>Id(u)==request.Id&&!Flag(u,"deleted")):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Dispatch user changed or was removed. Refresh the directory before saving.");
        if(rows.OfType<JsonObject>().Any(u=>!Flag(u,"deleted")&&Id(u)!=request.Id&&((Text(data,"email")!=""&&Text(u,"email").Equals(Text(data,"email"),StringComparison.OrdinalIgnoreCase))||(Text(data,"phone")!=""&&Text(u,"phone")==Text(data,"phone")))))return Resultado.Mal("Email or phone already exists in the Dispatch directory.");
        var id=request.Id??(rows.OfType<JsonObject>().Select(u=>Id(u)).DefaultIfEmpty(0).Max()+1);
        await Audit(cn,tx,"module_user",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch user saved.",new{id});
    }
    public async Task<Resultado> RemoveModuleUser(long id,int revision,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadModuleUsers(cn,tx,ct);var before=rows.OfType<JsonObject>().SingleOrDefault(u=>Id(u)==id&&!Flag(u,"deleted"));
        if(before==null||Number(before,"revision")!=revision)return Resultado.Mal("Dispatch user changed or was removed. Refresh the directory.");
        var after=(JsonObject)before.DeepClone();after["deleted"]=true;await Audit(cn,tx,"module_user",id,before,after,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch user removed from the directory.");
    }
}
