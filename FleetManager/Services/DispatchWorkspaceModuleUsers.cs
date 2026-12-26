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
    public async Task<JsonArray> ModuleUsers(CancellationToken ct){
        await using var cn=await Open(ct);var users=await ReadModuleUsers(cn,null,ct);var accounts=await ReadAccounts(cn,null,ct);
        var workspaceName=Text(await ReadCompany(cn,null,ct),"company");var result=new JsonArray();
        foreach(var stored in users.OfType<JsonObject>().Where(u=>!Flag(u,"deleted"))){
            var row=(JsonObject)stored.DeepClone();
            if(Number(row,"vendorId") is {} vendorId){
                var account=accounts.OfType<JsonObject>().FirstOrDefault(a=>Id(a)==vendorId&&!Flag(a,"deleted"));
                var name=account==null?Text(row,"vendorName"):Text(account,"name");
                row["company"]=name!=""?name:"Vendor unavailable";
            }else row["company"]=workspaceName!=""?workspaceName:Text(row,"company");
            result.Add(row);
        }
        return result;
    }
    public async Task<Resultado> SaveModuleUser(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchModuleUser.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        if(request.Id is null or 0&&Text(data,"username")=="")return Resultado.Mal("Enter a username for the new TERVOX account.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadModuleUsers(cn,tx,ct);
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(u=>Id(u)==request.Id&&!Flag(u,"deleted")):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Dispatch user changed or was removed. Refresh the directory before saving.");
        if(before!=null&&Text(data,"status")=="Inactive"&&Text(before,"username")==user)return Resultado.Mal("You cannot deactivate your own access.");
        if(before!=null&&before["roles"]!.AsArray().Any(r=>r!.ToString()=="Company Admin")&&(!data["roles"]!.AsArray().Any(r=>r!.ToString()=="Company Admin")||Text(data,"status")=="Inactive")&&!rows.OfType<JsonObject>().Any(r=>Id(r)!=Id(before)&&!Flag(r,"deleted")&&Text(r,"status")!="Inactive"&&r["roles"]!.AsArray().Any(x=>x!.ToString()=="Company Admin")))return Resultado.Mal("Keep at least one active Company Admin.");
        if(DispatchModuleUser.ContactConflict(rows.OfType<JsonObject>(),data,request.Id) is {} conflict)return Resultado.Mal(conflict);
        var id=request.Id??(rows.OfType<JsonObject>().Select(u=>Id(u)).DefaultIfEmpty(0).Max()+1);
        data["company"]=Text(await ReadCompany(cn,tx,ct),"company") is {Length:>0} company?company:"Company workspace";
        foreach(var key in new[]{"authUserId","username","driverId"})if(before?[key]!=null)data[key]=before[key]!.DeepClone();
        if(Number(data,"vendorId")!=null&&data["roles"]!.AsArray().All(r=>r!.ToString() is "Driver" or "Payroll Driver"))data["hideRates"]=true;
        var driverRole=data["roles"]!.AsArray().Any(r=>r!.ToString() is "Driver" or "Payroll Driver");
        JsonObject? currentDriver=null;
        var driverId=Number(before??new(),"driverId")??Number(data,"linkDriverId");
        if(driverRole||driverId>0){
            var drivers=(await ReadDriverContacts(cn,tx,ct)).OfType<JsonObject>().ToArray();
            if(driverId!=null){
                currentDriver=drivers.SingleOrDefault(d=>Id(d)==driverId);
                if(currentDriver==null)return Resultado.Mal("The linked driver no longer exists. Refresh Users.");
                if(DriverContactConflict(drivers,data,(long)driverId) is {} contactError)return Resultado.Mal(contactError);
            }else{
                var matches=drivers.Where(d=>DispatchModuleUser.SameContact(d,data,"email")||DispatchModuleUser.SameContact(d,data,"phone")).ToArray();
                if(matches.Length>1)return Resultado.Mal("Email address and phone number match different driver records. Correct the existing drivers before linking this user.");
                currentDriver=matches.SingleOrDefault();driverId=currentDriver==null?null:Id(currentDriver);
            }
            if(currentDriver!=null&&(Number(currentDriver,"directoryUserId") is {} owner&&owner!=id||rows.OfType<JsonObject>().Any(r=>Id(r)!=id&&!Flag(r,"deleted")&&Number(r,"driverId")==driverId)))return Resultado.Mal("This driver is already linked to another user. Edit that user instead of creating a duplicate.");
            if(driverId!=null)data["linkDriverId"]=driverId;
        }
        if(await PrepareDirectoryEquipment(cn,tx,data,before,ct) is {} equipmentError)return Resultado.Mal(equipmentError);
        if(Text(data,"vendorName")!="")data["company"]=Text(data,"vendorName");
        if(driverRole||driverId>0){
            var current=currentDriver==null?null:new JsonObject{["id"]=Id(currentDriver),["phone"]=currentDriver["phone"]?.DeepClone(),["profile"]=currentDriver.DeepClone()};
            if(!driverRole&&Text(data,"phone")==""&&current!=null)data["phone"]=Text(current,"phone");
            if(current!=null&&await ValidateFleetDriverChange(cn,tx,Id(current),current["profile"] as JsonObject??new(),data,driverRole,ct) is {} changeError)return Resultado.Mal(changeError);
            var profile=current?["profile"] is JsonObject old?(JsonObject)old.DeepClone():new JsonObject();
            foreach(var key in new[]{"firstName","lastName","email","phone","timeZone","truckId","trailerId","vendorId","vendorName","hideRates","notes","address","external","accountingId","labels","compliance","status"})profile[key]=data[key]?.DeepClone();
            foreach(var key in new[]{"id","active","name"})profile.Remove(key);
            profile["directoryUserId"]=id;profile["revision"]=Id(profile,"revision")+1;
            var active=driverRole&&Text(data,"status")=="Active";
            var sql=current==null?"INSERT INTO dispatch.driver(name,phone,is_active,profile) VALUES(@n,@p,@a,@profile::jsonb) RETURNING id_driver":"UPDATE dispatch.driver SET name=@n,phone=@p,is_active=@a,profile=@profile::jsonb WHERE id_driver=@id RETURNING id_driver";
            var saved=await Scalar(cn,tx,sql,ct,("n",Text(data,"firstName")+" "+Text(data,"lastName")),("p",Text(data,"phone")),("a",active),("profile",profile.ToJsonString()),("id",current==null?0:Id(current)));
            data["driverId"]=saved;await SyncDriverEquipment(cn,tx,saved,profile,active,user,ct);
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
        if(Number(before,"driverId") is {} linkedDriver&&await HasActiveFleetJobs(cn,tx,(long)linkedDriver,ct))return Resultado.Mal("Resolve active driver assignments before deactivating this user.");
        var after=(JsonObject)before.DeepClone();after["deleted"]=true;after["status"]="Inactive";if(Number(before,"driverId") is {} driver)await Execute(cn,tx,"UPDATE dispatch.driver SET is_active=false WHERE id_driver=@id",ct,("id",driver));if(Number(before,"driverId") is {} unlinked)await SyncDriverEquipment(cn,tx,(long)unlinked,new(),false,user,ct);await Audit(cn,tx,"module_user",id,before,after,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch user removed from the directory.");
    }
}
