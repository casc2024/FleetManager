using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FleetManager.Models;
using Npgsql;

namespace FleetManager.Services;

public sealed record MobilePushRegistration(Guid InstallationId, string RegistrationToken, string SessionId, string Platform);
public sealed record MobilePushRemoval(Guid InstallationId);

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> RegisterMobilePush(string token, MobilePushRegistration req, CancellationToken ct)
    {
        if (req.InstallationId == Guid.Empty || req.Platform is not ("android" or "ios") ||
            !Regex.IsMatch(req.SessionId ?? "", "^[0-9a-f]{64}$") ||
            !Regex.IsMatch(req.RegistrationToken ?? "", "^[A-Za-z0-9_:\\-]{20,4096}$"))
            return Resultado.Mal("Invalid notification registration.");
        await using var cn = await Open(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        await Lock(cn, tx, ct);
        var job = await Scalar(cn, tx, "SELECT COALESCE((SELECT id_job FROM dispatch.job WHERE token=@token),0)", ct, ("token",token));
        if (job == 0) return Resultado.Mal("Job not found.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(req.RegistrationToken!))).ToLowerInvariant();
        // A device token must not be claimed using a different installation ID.
        var other = await Scalar(cn, tx, "SELECT count(*) FROM dispatch.mobile_push_subscription WHERE token_hash=@hash AND installation_id<>@install AND NOT disabled", ct, ("hash",hash),("install",req.InstallationId));
        if (other > 0) return Resultado.Mal("Notification token is already registered on another installation.");
        await Execute(cn, tx, """
            INSERT INTO dispatch.mobile_push_subscription(id_job,installation_id,session_id,registration_token,platform,token_hash,last_change_id)
            VALUES(@job,@install,@session,@registration,@platform,@hash,(SELECT COALESCE(max(id),0) FROM dispatch.change_log))
            ON CONFLICT(id_job,installation_id) DO UPDATE SET registration_token=EXCLUDED.registration_token,
              token_hash=EXCLUDED.token_hash,session_id=EXCLUDED.session_id,platform=EXCLUDED.platform,
              updated_at=now(),disabled=false,failure_count=0,next_attempt_at=now()
            """,ct,("job",job),("install",req.InstallationId),("session",req.SessionId),("registration",req.RegistrationToken),("platform",req.Platform),("hash",hash));
        await tx.CommitAsync(ct);
        return Resultado.Bien("Notifications registered.");
    }
    public async Task<Resultado> UnregisterMobilePush(string token, MobilePushRemoval req, CancellationToken ct)
    {
        await using var cn = await Open(ct);
        await using var cmd = Command(cn,null,"DELETE FROM dispatch.mobile_push_subscription s USING dispatch.job j WHERE s.id_job=j.id_job AND j.token=@token AND s.installation_id=@install",("token",token),("install",req.InstallationId));
        await cmd.ExecuteNonQueryAsync(ct);
        return Resultado.Bien("Notifications disconnected.");
    }
}
