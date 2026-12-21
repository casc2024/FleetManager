using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    // Company settings are an append-only aggregate in the existing audited store.
    // All dispatch users share the account; no configuration is saved in browser storage.
    static async Task<JsonObject> ReadCompany(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)
    {
        var rows=await Rows(cn,tx,"SELECT ((detail::jsonb->'after')||jsonb_build_object('revision',id,'updatedAt',created_at,'updatedBy',username))::text FROM dispatch.change_log WHERE entity='workspace_company' AND entity_id=1 ORDER BY id DESC LIMIT 1",ct);
        var saved=rows.OfType<JsonObject>().FirstOrDefault()??new JsonObject{["revision"]=0};
        if(Text(saved,"company")==""){var names=await Rows(cn,tx,"SELECT jsonb_build_object('name',name)::text FROM dispatch.company WHERE company_id=COALESCE(NULLIF(current_setting('app.company_id',true),'')::bigint,1)",ct);saved["company"]=names.OfType<JsonObject>().FirstOrDefault()?["name"]?.DeepClone();}return saved;
    }
    public async Task<JsonObject> CompanySettings(CancellationToken ct)
    {
        await using var cn=await Open(ct);var saved=await ReadCompany(cn,null,ct);var data=DispatchCompanySettings.Defaults();foreach(var pair in saved)data[pair.Key]=pair.Value?.DeepClone();return data;
    }
    public async Task<Resultado> SaveCompanySettings(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchCompanySettings.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var before=await ReadCompany(cn,tx,ct);
        if(Number(before,"revision")!=request.Revision)return Resultado.Mal("Company settings changed. Close and reopen General Settings before saving.");
        await Audit(cn,tx,"company",1,Number(before,"revision")==0?null:before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Company settings saved.");
    }
}
