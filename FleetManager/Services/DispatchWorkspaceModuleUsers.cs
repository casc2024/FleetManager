using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    // Audited directory. Driver roles reuse a single operational driver record.
    static Task<JsonArray> ReadModuleUsers(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'createdAt',(SELECT min(created_at) FROM dispatch.change_log origin WHERE origin.entity='workspace_module_user' AND origin.entity_id=latest.entity_id),'updatedAt',created_at,'updatedBy',username))::text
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
        if(before!=null&&Text(data,"status")=="Inactive"&&Text(before,"username")==user)return Resultado.Mal("You cannot deactivate your own access.");
        if(before!=null&&before["roles"]!.AsArray().Any(r=>r!.ToString()=="Company Admin")&&(!data["roles"]!.AsArray().Any(r=>r!.ToString()=="Company Admin")||Text(data,"status")=="Inactive")&&!rows.OfType<JsonObject>().Any(r=>Id(r)!=Id(before)&&!Flag(r,"deleted")&&Text(r,"status")!="Inactive"&&r["roles"]!.AsArray().Any(x=>x!.ToString()=="Company Admin")))return Resultado.Mal("Keep at least one active Company Admin.");
        if(rows.OfType<JsonObject>().Any(u=>!Flag(u,"deleted")&&Id(u)!=request.Id&&((Text(data,"email")!=""&&Text(u,"email").Equals(Text(data,"email"),StringComparison.OrdinalIgnoreCase))||(Text(data,"phone")!=""&&Text(u,"phone")==Text(data,"phone")))))return Resultado.Mal("Email or phone already exists in the Dispatch directory.");
        var id=request.Id??(rows.OfType<JsonObject>().Select(u=>Id(u)).DefaultIfEmpty(0).Max()+1);
        data["company"]=Text(await ReadCompany(cn,tx,ct),"company") is {Length:>0} company?company:"JCK Logistics LLC";
        foreach(var key in new[]{"authUserId","username","driverId"})if(before?[key]!=null)data[key]=before[key]!.DeepClone();
        var driverRole=data["roles"]!.AsArray().Any(r=>r!.ToString() is "Driver" or "Payroll Driver");
        if(await PrepareDirectoryEquipment(cn,tx,data,before,ct) is {} equipmentError)return Resultado.Mal(equipmentError);
        if(driverRole||Number(before??new(),"driverId")>0){
            var driverId=Number(before??new(),"driverId")??Number(data,"linkDriverId");
            var existing=await Rows(cn,tx,"SELECT jsonb_build_object('id',id_driver,'phone',phone,'profile',profile)::text FROM dispatch.driver WHERE phone=@p OR id_driver=@id ORDER BY id_driver FOR UPDATE",ct,("p",Text(data,"phone")),("id",driverId??0));
            if(existing.Count>1)return Resultado.Mal("Phone is already assigned to another driver.");
            var current=existing.OfType<JsonObject>().SingleOrDefault();
            if(!driverRole&&Text(data,"phone")==""&&current!=null)data["phone"]=Text(current,"phone");
            if(current!=null&&driverId==null&&rows.OfType<JsonObject>().Any(r=>Id(r)!=id&&Number(r,"driverId")==Id(current)))return Resultado.Mal("This driver is already linked to another user.");
            if(driverId!=null&&current==null)return Resultado.Mal("The linked driver no longer exists. Refresh Users.");
            var profile=current?["profile"] is JsonObject old?(JsonObject)old.DeepClone():new JsonObject();
            foreach(var key in new[]{"firstName","lastName","email","timeZone","truckId","trailerId","vendorId","vendorName","hideRates"})profile[key]=data[key]?.DeepClone();
            profile["directoryUserId"]=id;
            var active=driverRole&&Text(data,"status")=="Active";
            var sql=current==null?"INSERT INTO dispatch.driver(name,phone,is_active,profile) VALUES(@n,@p,@a,@profile::jsonb) RETURNING id_driver":"UPDATE dispatch.driver SET name=@n,phone=@p,is_active=@a,profile=@profile::jsonb WHERE id_driver=@id RETURNING id_driver";
            var saved=await Scalar(cn,tx,sql,ct,("n",Text(data,"firstName")+" "+Text(data,"lastName")),("p",Text(data,"phone")),("a",active),("profile",profile.ToJsonString()),("id",current==null?0:Id(current)));
            data["driverId"]=saved;
        }
        data.Remove("linkDriverId");
        var login=await PrepareDirectoryLogin(cn,tx,id,data,before,user,ct);if(login.Error!=null)return Resultado.Mal(login.Error);

        await Audit(cn,tx,"module_user",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch user saved.",new{id,username=Text(data,"username"),setupToken=login.Token,inviteEmail=Flag(data,"inviteEmail"),inviteSms=Flag(data,"inviteSms"),email=Text(data,"email"),phone=Text(data,"phone")});
    }
    public async Task<Resultado> RemoveModuleUser(long id,int revision,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadModuleUsers(cn,tx,ct);var before=rows.OfType<JsonObject>().SingleOrDefault(u=>Id(u)==id&&!Flag(u,"deleted"));
        if(before==null||Number(before,"revision")!=revision)return Resultado.Mal("Dispatch user changed or was removed. Refresh the directory.");
        if(Text(before,"username")==user||before["roles"]!.AsArray().Any(r=>r!.ToString()=="Company Admin"))return Resultado.Mal("Deactivate ordinary users from Edit; retain Company Admin access.");
        if(Number(before,"authUserId") is {} auth){if(await Scalar(cn,tx,"SELECT count(*) FROM seguridad.app_user WHERE id_user=@id AND is_admin",ct,("id",auth))>0)return Resultado.Mal("Global administrators cannot be removed here.");await Execute(cn,tx,"UPDATE seguridad.app_user SET is_active=false WHERE id_user=@id",ct,("id",auth));await Execute(cn,tx,"UPDATE dispatch.user_access SET token_hash=NULL,consumed_at=now() WHERE auth_user_id=@id",ct,("id",auth));}
        var after=(JsonObject)before.DeepClone();after["deleted"]=true;after["status"]="Inactive";if(Number(before,"driverId") is {} driver)await Execute(cn,tx,"UPDATE dispatch.driver SET is_active=false WHERE id_driver=@id",ct,("id",driver));await Audit(cn,tx,"module_user",id,before,after,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch user removed from the directory.");
    }
}
