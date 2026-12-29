using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public sealed record DriverPairExchange(string PairingToken,Guid InstallationId,string Platform);
public sealed record DriverDevicePush(string RegistrationToken);
public partial class DispatchWorkspaceRepository
{
    static string Secret()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
    static string HashSecret(string secret)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();
    // Human-shared pairing code: 12 unambiguous base32 chars (Crockford, no I/L/O/U) = 60 bits, single-use, 15-min expiry.
    const string PairingAlphabet="0123456789ABCDEFGHJKMNPQRSTVWXYZ";
    static string PairingCode(){var b=RandomNumberGenerator.GetBytes(12);var c=new char[12];for(int i=0;i<12;i++)c[i]=PairingAlphabet[b[i]&31];return new string(c);}
    static string NormalizeCode(string? s)=>new string((s??"").ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());
    public async Task<Resultado> CreateDriverPairing(long driver,string user,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver WHERE id_driver=@id AND is_active AND (@v::bigint=0 OR profile->>'vendorId'=@vendor)",ct,("id",driver),("v",tenant?.VendorId??0),("vendor",(tenant?.VendorId??0).ToString()))==0)return Resultado.Mal("Select an active driver.");
        var token=PairingCode();
        await Execute(cn,tx,"UPDATE dispatch.driver_pairing SET consumed_at=now() WHERE id_driver=@id AND consumed_at IS NULL",ct,("id",driver));
        await Execute(cn,tx,"INSERT INTO dispatch.driver_pairing(token_hash,id_driver,expires_at,created_by) VALUES(@hash,@id,now()+interval '15 minutes',@user)",ct,("hash",HashSecret(token)),("id",driver),("user",user));
        await tx.CommitAsync(ct);return Resultado.Bien("Driver pairing created.",new {pairingToken=token,expiresInMinutes=15});
    }
    public async Task<JsonObject?> ExchangeDriverPairing(DriverPairExchange req,CancellationToken ct)
    {
        var code=NormalizeCode(req.PairingToken);
        if(Regex.IsMatch(code,"^[0-9A-F]{64}$"))code=code.ToLowerInvariant(); // Existing native activation/OTP credentials.
        if(req.InstallationId==Guid.Empty||req.Platform is not ("android" or "ios" or "web")||!Regex.IsMatch(code,"^(?:[0-9A-Z]{12}|[0-9a-f]{64})$"))return null;
        await using var cn=await OpenForSecret("pairing",HashSecret(code),ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var pairing=(await Rows(cn,tx,"SELECT jsonb_build_object('driver',p.id_driver,'review',COALESCE((to_jsonb(p)->>'is_store_review')::boolean,false))::text FROM dispatch.driver_pairing p JOIN dispatch.driver d USING(id_driver) WHERE token_hash=@hash AND consumed_at IS NULL AND expires_at>now() AND d.is_active FOR UPDATE OF p",ct,("hash",HashSecret(code)))).OfType<JsonObject>().FirstOrDefault();
        if(pairing==null)return null;
        var driver=Id(pairing,"driver");var review=Flag(pairing,"review");
        if(review&&(!storeReviewEnabled||!await IsStoreReviewDriver(cn,tx,driver,ct)))return null;
        if(req.Platform=="web")await EnsureDriverWebPlatform(cn,tx,ct);
        var id=Guid.NewGuid();var credential=Secret();
        await Execute(cn,tx,"UPDATE dispatch.driver_device SET revoked_at=now(),registration_token=NULL WHERE installation_id=@install AND revoked_at IS NULL",ct,("install",req.InstallationId));
        await Execute(cn,tx,"INSERT INTO dispatch.driver_device(id_device,installation_id,id_driver,credential_hash,platform) VALUES(@id,@install,@driver,@hash,@platform)",ct,("id",id),("install",req.InstallationId),("driver",driver),("hash",HashSecret(credential)),("platform",req.Platform));
        if(!review)await Execute(cn,tx,"UPDATE dispatch.driver_pairing SET consumed_at=now() WHERE token_hash=@hash",ct,("hash",HashSecret(code)));
        if(review)await EnsureStoreReviewJob(cn,tx,driver,ct);
        var name=(await Rows(cn,tx,"SELECT jsonb_build_object('name',name)::text FROM dispatch.driver WHERE id_driver=@id",ct,("id",driver))).OfType<JsonObject>().Single()["name"]!.ToString();
        await tx.CommitAsync(ct);return new(){["deviceId"]=id.ToString(),["deviceToken"]=credential,["driverId"]=driver,["driverName"]=name};
    }
    async Task<JsonObject?> DriverDevice(NpgsqlConnection cn,NpgsqlTransaction? tx,string credential,CancellationToken ct)
    {
        if(!Regex.IsMatch(credential??"","^[a-f0-9]{64}$"))return null;
        return (await Rows(cn,tx,"SELECT jsonb_build_object('deviceId',v.id_device,'driverId',v.id_driver,'driverName',d.name,'platform',v.platform)::text FROM dispatch.driver_device v JOIN dispatch.driver d USING(id_driver) WHERE credential_hash=@hash AND revoked_at IS NULL AND d.is_active",ct,("hash",HashSecret(credential!)))).OfType<JsonObject>().FirstOrDefault();
    }
    public async Task<JsonObject?> DriverDeviceJobs(string credential,long after,CancellationToken ct)
    {
        await using var cn=await Open(ct);var device=await DriverDevice(cn,null,credential,ct);if(device==null)return null;
        var rows=await Rows(cn,null,"SELECT jsonb_build_object('id',j.id_job,'token',j.token,'status',j.data->>'status','eventId',(SELECT max(e.id_event) FROM dispatch.driver_assignment_event e WHERE e.id_job=j.id_job))::text FROM dispatch.job j JOIN dispatch.dispatch_order o ON o.id_order=j.id_order WHERE j.id_driver=@driver AND j.id_job>@after AND j.data->>'status' IN ('Sent','Accepted','In progress','In Transit','Paused','Completed','Declined','Cancelled') ORDER BY j.id_job LIMIT 100",ct,("driver",Id(device,"driverId")),("after",Math.Max(0,after)));
        // Job links are returned only over the authenticated device channel and never in push payloads.
        return new(){["deviceId"]=device["deviceId"]!.DeepClone(),["driverId"]=Id(device,"driverId"),["jobs"]=rows,["hasMore"]=rows.Count==100};
    }
    public async Task<bool> RegisterDriverDevicePush(string credential,string? registration,CancellationToken ct)
    {
        if(registration!=null&&!Regex.IsMatch(registration,"^[A-Za-z0-9_:\\-]{20,4096}$"))return false;
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var device=await DriverDevice(cn,tx,credential,ct);if(device==null)return false;
        if(registration!=null&&device["platform"]?.ToString()=="web")return false; // Native push registration is Android/iOS only.
        if(registration!=null&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver_device WHERE registration_token=@token AND revoked_at IS NULL AND id_device<>@id",ct,("token",registration),("id",Guid.Parse(device["deviceId"]!.ToString())))>0)return false;
        await Execute(cn,tx,"UPDATE dispatch.driver_device SET registration_token=@token,updated_at=now() WHERE id_device=@id",ct,("token",registration),("id",Guid.Parse(device["deviceId"]!.ToString())));
        await tx.CommitAsync(ct);return true;
    }
    public async Task<bool> RevokeDriverDevice(string credential,CancellationToken ct)
    {
        await using var cn=await Open(ct);var device=await DriverDevice(cn,null,credential,ct);if(device==null)return false;
        await using var cmd=Command(cn,null,"UPDATE dispatch.driver_device SET revoked_at=now(),registration_token=NULL WHERE id_device=@id",("id",Guid.Parse(device["deviceId"]!.ToString())));await cmd.ExecuteNonQueryAsync(ct);return true;
    }
    public async Task<JsonArray> WebNotifications(string user,bool admin,CancellationToken ct)
    {
        await using var cn=await Open(ct);return await Rows(cn,null,"""
          SELECT jsonb_build_object('id',n.id_notification,'jobId',n.id_job,'orderId',j.id_order,'driverId',n.id_driver,
          'driverName',d.name,'orderNo',o.order_no,'kind',n.kind,'createdAt',n.created_at,'read',r.read_at IS NOT NULL)::text
          FROM dispatch.web_notification n JOIN dispatch.job j ON j.id_job=n.id_job
          JOIN dispatch.driver d ON d.id_driver=n.id_driver JOIN dispatch.dispatch_order o ON o.id_order=j.id_order
          LEFT JOIN dispatch.web_notification_read r ON r.id_notification=n.id_notification AND r.username=@user
          WHERE n.recipient=@user OR @admin ORDER BY n.id_notification DESC LIMIT 100
          """,ct,("user",user),("admin",admin));
    }
    public async Task<Resultado> ReadWebNotification(long id,string user,bool admin,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);
        await Execute(cn,tx,"INSERT INTO dispatch.web_notification_read(id_notification,username) SELECT id_notification,@user FROM dispatch.web_notification WHERE (id_notification=@id OR @id=0) AND (recipient=@user OR @admin) ON CONFLICT DO NOTHING",ct,("id",id),("user",user),("admin",admin));
        await tx.CommitAsync(ct);return Resultado.Bien("Notifications marked read.");
    }
}
