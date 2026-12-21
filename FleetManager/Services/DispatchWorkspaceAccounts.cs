using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadAccounts(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'createdAt',(SELECT min(created_at) FROM dispatch.change_log origin WHERE origin.entity='workspace_account' AND origin.entity_id=latest.entity_id),'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_account' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> Accounts(CancellationToken ct){await using var cn=await Open(ct);var rows=await ReadAccounts(cn,null,ct);return new JsonArray(rows.OfType<JsonObject>().Where(r=>!Flag(r,"deleted")).Select(r=>r.DeepClone()).ToArray());}
    public async Task<Resultado> SaveAccount(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchAccount.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadAccounts(cn,tx,ct);
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==request.Id&&!Flag(r,"deleted")):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Account changed or was removed. Refresh Accounts before saving.");
        string Normalize(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        if(rows.OfType<JsonObject>().Any(r=>!Flag(r,"deleted")&&Id(r)!=request.Id&&((DispatchAccount.IsVendor(r)&&DispatchAccount.IsVendor(data))||(DispatchAccount.IsCustomer(r)&&DispatchAccount.IsCustomer(data)))&&Normalize(Text(r,"name"))==Normalize(Text(data,"name"))))return Resultado.Mal("An account with this name and type already exists.");
        var materialCatalog=await ReadMaterials(cn,tx,ct);
        foreach(var material in (data["materialIds"] as JsonArray)??new())if(!materialCatalog.OfType<JsonObject>().Any(m=>Id(m)==long.Parse(material!.ToString())&&(Text(m,"status")=="Active"||(before?["materialIds"] as JsonArray)?.Any(v=>v?.ToString()==material.ToString())==true)))return Resultado.Mal("Select active materials from the material catalog.");
        if(before!=null&&(!DispatchAccount.IsFleet(data)||Text(data,"status")=="Inactive")&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE is_active AND profile->>'vendorId'=@id",ct,("id",Id(before).ToString()))>0)return Resultado.Mal("Resolve active vendor drivers before disabling this fleet profile.");
        if(before!=null&&(!DispatchAccount.IsFleet(data)||Text(data,"status")=="Inactive")&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.fleet_equipment WHERE owner_account_id=@id AND status='Active'",ct,("id",Id(before)))>0)return Resultado.Mal("Resolve active vendor equipment before disabling this fleet profile.");
        if(before!=null&&DispatchAccount.IsMaterial(before)&&!DispatchAccount.IsMaterial(data)&&await Scalar(cn,tx,"SELECT (SELECT count(*) FROM dispatch.project WHERE data->>'materialVendorId'=@id)+(SELECT count(*) FROM dispatch.dispatch_order WHERE workspace_data->>'materialVendorId'=@id)",ct,("id",Id(before).ToString()))>0)return Resultado.Mal("This material supplier profile is referenced by projects or orders. Deactivate the account instead of removing its profile.");
        var id=request.Id??rows.OfType<JsonObject>().Select(r=>Id(r)).DefaultIfEmpty(0).Max()+1;
        data["fleetManagerId"]=before?["fleetManagerId"]?.DeepClone()??JsonValue.Create("FM-"+Guid.NewGuid().ToString("N"));
        await SyncFleetAccount(cn,tx,id,data,ct);await Audit(cn,tx,"account",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch account saved.",new{id});
    }
    public async Task RecordDirectoryInvitation(long id,bool delivered,string actor,string? ip,CancellationToken ct){await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Audit(cn,tx,"account_invitation",id,null,new(){["acceptedByProvider"]=delivered},actor,ip,ct);await tx.CommitAsync(ct);}
    public async Task<Resultado> RemoveAccount(long id,int revision,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadAccounts(cn,tx,ct);var before=rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==id&&!Flag(r,"deleted"));
        if(before==null||Number(before,"revision")!=revision)return Resultado.Mal("Account changed or was removed. Refresh Accounts.");
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.fleet_equipment WHERE owner_account_id=@id",ct,("id",id))>0||await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE profile->>'vendorId'=@id",ct,("id",id.ToString()))>0)return Resultado.Mal("This account is referenced by equipment or drivers. Deactivate it after resolving active assignments.");
        if(await Scalar(cn,tx,"SELECT (SELECT count(*) FROM dispatch.project WHERE data->>'materialVendorId'=@id OR data->>'customerAccountId'=@id)+(SELECT count(*) FROM dispatch.dispatch_order WHERE workspace_data->>'materialVendorId'=@id)+(SELECT count(*) FROM dispatch.job WHERE data->>'vendorId'=@id OR data->>'carrierAccountId'=@id)",ct,("id",id.ToString()))>0)return Resultado.Mal("This account is referenced by project or dispatch history. Deactivate it instead.");
        var after=(JsonObject)before.DeepClone();after["deleted"]=true;await SyncFleetAccount(cn,tx,id,after,ct);await Audit(cn,tx,"account",id,before,after,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Account removed from the Dispatch directory.");
    }
}
