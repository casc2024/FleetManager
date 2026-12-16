using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    async Task<JsonObject> ReadConfiguration(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)
    {
        var rows=await Rows(cn,tx,"SELECT ((detail::jsonb->'after')||jsonb_build_object('revision',id,'updatedAt',created_at,'updatedBy',username))::text FROM dispatch.change_log WHERE entity='workspace_configuration' AND entity_id=1 ORDER BY id DESC LIMIT 1",ct);return rows.OfType<JsonObject>().FirstOrDefault() is {} row?(JsonObject)row.DeepClone():DispatchConfiguration.Defaults(defaultGeofenceDelay);
    }
    public async Task<JsonObject> Configuration(CancellationToken ct){await using var cn=await Open(ct);return await ReadConfiguration(cn,null,ct);}
    public async Task<Resultado> SaveConfiguration(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchConfiguration.Parse(request.Data);if(error!=null)return Resultado.Mal(error);await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var before=await ReadConfiguration(cn,tx,ct);if(Number(before,"revision")!=request.Revision)return Resultado.Mal("Configuration changed. Close and reopen Configuration before saving.");await Audit(cn,tx,"configuration",1,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch configuration saved.");
    }
    static Task<JsonArray> ReadSites(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log WHERE entity='workspace_site' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> Sites(CancellationToken ct){await using var cn=await Open(ct);return await ReadSites(cn,null,ct);}
    static string SiteName(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
    async Task ApplyConfiguredFences(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject? before,JsonObject data,JsonObject config,CancellationToken ct)
    {
        if(!Flag(config,"autoFence"))return;var sites=await ReadSites(cn,tx,ct);foreach(var key in new[]{"pickup","delivery"}){
            if(data[key+"Fence"]!=null||before!=null&&SiteName(Text(before,key))==SiteName(Text(data,key)))continue;var name=Text(data,key);if(name=="")continue;
            var fence=DispatchConfiguration.CoordinateFence(name,(int)(Number(config,"radius")??150));if(fence==null){var site=sites.OfType<JsonObject>().FirstOrDefault(s=>SiteName(Text(s,"name"))==SiteName(name));if(site?["fence"]!=null){var stored=DispatchTracking.Fence(site["fence"]);if(stored!=null)fence=stored with{RadiusMeters=(int)(Number(config,"radius")??150)};}}
            if(fence!=null)data[key+"Fence"]=new JsonObject{["latitude"]=fence.Latitude,["longitude"]=fence.Longitude,["radiusMeters"]=fence.RadiusMeters};
        }
    }
    static async Task RegisterSites(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject data,string source,long sourceId,string user,string? ip,CancellationToken ct)
    {
        var rows=await ReadSites(cn,tx,ct);foreach(var key in new[]{"pickup","delivery"}){
            var name=Text(data,key);if(name=="")continue;var before=rows.OfType<JsonObject>().FirstOrDefault(s=>SiteName(Text(s,"name"))==SiteName(name));var fence=data[key+"Fence"]??before?["fence"];
            var after=new JsonObject{["name"]=name,["fence"]=fence?.DeepClone(),["source"]=source,["sourceId"]=sourceId,["siteType"]=key};
            if(before!=null&&Text(before,"name")==name&&JsonNode.DeepEquals(before["fence"],after["fence"]))continue;
            var id=before==null?rows.OfType<JsonObject>().Select(s=>Id(s)).DefaultIfEmpty(0).Max()+1:Id(before);await Audit(cn,tx,"site",id,before,after,user,ip,ct);var updated=(JsonObject)after.DeepClone();updated["id"]=id;if(before!=null)rows.Remove(before);rows.Add(updated);
        }
    }
    public async Task<Resultado> RefreshSites(string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);foreach(var (sql,source) in new[]{(ProjectSelect,"project"),(OrderSelect,"order")}){var rows=await Rows(cn,tx,sql,ct);foreach(var row in rows.OfType<JsonObject>())await RegisterSites(cn,tx,row,source,Id(row),user,ip,ct);}await tx.CommitAsync(ct);return Resultado.Bien("Dispatch sites refreshed.");
    }
    async Task AutoCompleteOrder(NpgsqlConnection cn,NpgsqlTransaction tx,long orderId,string user,string? ip,CancellationToken ct)
    {
        if(!Flag(await ReadConfiguration(cn,tx,ct),"autoEnd"))return;var before=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@id FOR UPDATE",ct,("id",orderId))).OfType<JsonObject>().FirstOrDefault();if(before==null||Text(before,"status") is "Completed" or "Cancelled"||Number(before,"requestedLoads") is not >0)return;
        var jobs=await Rows(cn,tx,JobSelect+" WHERE j.id_order=@id",ct,("id",orderId));if(jobs.Count==0||jobs.OfType<JsonObject>().Any(j=>Text(j,"status")!="Completed"))return;
        var tickets=await Rows(cn,tx,TicketSelect+" WHERE t.id_order=@id AND t.status<>'Voided'",ct,("id",orderId));if(tickets.Count<(Number(before,"requestedLoads")??0)||tickets.OfType<JsonObject>().Any(t=>Text(t,"status")!="Approved"))return;
        var after=Merge("order",before,new(){["status"]="Completed"});await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status='Completed',workspace_data=@data::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@user WHERE id_order=@id",ct,("data",after.ToJsonString()),("user",user),("id",orderId));await Audit(cn,tx,"order",orderId,before,after,user,ip,ct,project:(long?)Number(before,"projectId"),order:orderId);
    }
}
