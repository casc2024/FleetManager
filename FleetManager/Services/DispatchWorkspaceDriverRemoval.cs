using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> RemoveFleetDriver(long driver,int revision,string actor,string? ip,CancellationToken ct){
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await ReadDriverContacts(cn,tx,ct)).OfType<JsonObject>().SingleOrDefault(d=>Id(d)==driver);
        if(before==null||Id(before,"revision")!=revision)return Resultado.Mal("Driver changed. Refresh Drivers before deleting.");
        if(await HasActiveFleetJobs(cn,tx,driver,ct))return Resultado.Mal("This driver has open dispatch jobs. Complete, cancel or reassign those jobs before deleting the driver.");
        var profile=(JsonObject)before.DeepClone();foreach(var key in new[]{"id","name","active"})profile.Remove(key);profile["status"]="Inactive";profile["revision"]=revision+1;
        await Execute(cn,tx,"UPDATE dispatch.driver SET is_active=false,profile=@profile::jsonb WHERE id_driver=@id",ct,("profile",profile.ToJsonString()),("id",driver));
        await SyncDriverEquipment(cn,tx,driver,profile,false,actor,ct);
        await Execute(cn,tx,"UPDATE dispatch.driver_device SET revoked_at=now(),registration_token=NULL WHERE id_driver=@id AND revoked_at IS NULL",ct,("id",driver));
        await Execute(cn,tx,"UPDATE dispatch.driver_pairing SET consumed_at=now() WHERE id_driver=@id AND consumed_at IS NULL",ct,("id",driver));
        foreach(var job in (await Rows(cn,tx,"SELECT jsonb_build_object('id',id_job)::text FROM dispatch.job WHERE id_driver=@id",ct,("id",driver))).OfType<JsonObject>())await Execute(cn,tx,"UPDATE dispatch.job SET token=@token,revision=revision+1 WHERE id_job=@id",ct,("token",Secret()),("id",Id(job)));
        var users=(await ReadModuleUsers(cn,tx,ct)).OfType<JsonObject>().Where(u=>!Flag(u,"deleted")&&Number(u,"driverId")==driver);
        foreach(var user in users){
            var after=(JsonObject)user.DeepClone();var roles=user["roles"]!.AsArray().Where(r=>r!.ToString() is not ("Driver" or "Payroll Driver")).Select(r=>r!.DeepClone()).ToArray();
            if(roles.Length>0)after["roles"]=new JsonArray(roles);else after["status"]="Inactive";
            after["truckId"]=null;after["trailerId"]=null;
            if(roles.Length==0&&Number(user,"authUserId") is {} auth){
                await Execute(cn,tx,"UPDATE seguridad.app_user SET is_active=false WHERE id_user=@id",ct,("id",auth));
                await Execute(cn,tx,"UPDATE dispatch.user_access SET token_hash=NULL,consumed_at=now() WHERE auth_user_id=@id",ct,("id",auth));
            }
            await Audit(cn,tx,"module_user",Id(user),user,after,actor,ip,ct);
        }
        await Audit(cn,tx,"driver_profile",driver,before,profile,actor,ip,ct);await tx.CommitAsync(ct);
        return Resultado.Bien("Driver removed from active drivers. Jobs and tickets have been preserved.");
    }
}
