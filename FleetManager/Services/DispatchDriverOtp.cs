using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
namespace FleetManager.Services;

public record DriverOtpRequest(string Phone);
public record DriverOtpVerify(Guid Challenge,string Code);
public partial class DispatchWorkspaceRepository
{
    public async Task<(Guid? Challenge,string? Error)> RequestDriverOtp(string phone,string? ip,IServicioSms sms,string pepper,CancellationToken ct)
    {
        if(!sms.Configurado||pepper.Length<32)return(null,"SMS sign-in is not configured. Ask Dispatch for a one-time activation link.");
        var normalized=sms.Normalizar(phone);if(normalized==null)return(null,"Enter a valid US phone number, including country code +1.");
        await using var cn=await OpenForSecret("phone",normalized,ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var phoneHash=HashSecret(normalized);var ipHash=HashSecret(ip??"unknown");
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.driver_otp WHERE (phone_hash=@phone AND created_at>now()-interval '1 minute') OR (phone_hash=@phone AND created_at>now()-interval '1 hour') OR (ip_hash=@ip AND created_at>now()-interval '1 hour')",ct,("phone",phoneHash),("ip",ipHash))>=5)return(null,"Too many requests. Wait before requesting another code.");
        var matches=await Rows(cn,tx,"SELECT jsonb_build_object('id',id_driver)::text FROM dispatch.driver WHERE is_active AND regexp_replace(phone,'[^0-9]','','g') IN (@digits,@local)",ct,("digits",normalized[1..]),("local",normalized[2..]));
        var challenge=Guid.NewGuid();var code=RandomNumberGenerator.GetInt32(0,1_000_000).ToString("D6");var hash=OtpHash(pepper,challenge,code);
        await Execute(cn,tx,"INSERT INTO dispatch.driver_otp(id_challenge,id_driver,phone_hash,ip_hash,code_hash,expires_at) VALUES(@id,@driver,@phone,@ip,@hash,now()+interval '5 minutes')",ct,("id",challenge),("driver",matches.Count==1?Id((JsonObject)matches[0]!):null),("phone",phoneHash),("ip",ipHash),("hash",hash));
        await tx.CommitAsync(ct);
        if(matches.Count==1){
            var sent=await sms.EnviarAsync(normalized,$"TERVOX sign-in code: {code}. Expires in 5 minutes. Do not share this code.",ct);
            if(!sent.Ok){await using var revoke=Command(cn,null,"UPDATE dispatch.driver_otp SET consumed_at=now() WHERE id_challenge=@id",("id",challenge));await revoke.ExecuteNonQueryAsync(ct);}
        }
        return(challenge,null); // Same response for unknown, duplicate and valid phone numbers.
    }
    static string OtpHash(string pepper,Guid challenge,string code)=>Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(pepper),Encoding.UTF8.GetBytes(challenge.ToString("D")+":"+code))).ToLowerInvariant();
    public async Task<string?> VerifyDriverOtp(DriverOtpVerify req,string pepper,CancellationToken ct)
    {
        if(pepper.Length<32||req.Code==null||!System.Text.RegularExpressions.Regex.IsMatch(req.Code,"^[0-9]{6}$"))return null;
        await using var cn=await OpenForSecret("challenge",req.Challenge.ToString(),ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var row=(await Rows(cn,tx,"SELECT jsonb_build_object('driver',p.id_driver,'hash',p.code_hash)::text FROM dispatch.driver_otp p JOIN dispatch.driver d USING(id_driver) WHERE id_challenge=@id AND p.consumed_at IS NULL AND p.expires_at>now() AND p.attempts<5 AND d.is_active FOR UPDATE OF p",ct,("id",req.Challenge))).OfType<JsonObject>().FirstOrDefault();
        if(row==null)return null;
        await Execute(cn,tx,"UPDATE dispatch.driver_otp SET attempts=attempts+1 WHERE id_challenge=@id",ct,("id",req.Challenge));
        if(!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(row["hash"]!.ToString()),Encoding.ASCII.GetBytes(OtpHash(pepper,req.Challenge,req.Code)))){await tx.CommitAsync(ct);return null;}
        var token=PairingCode();
        await Execute(cn,tx,"UPDATE dispatch.driver_otp SET consumed_at=now() WHERE id_challenge=@id",ct,("id",req.Challenge));
        await Execute(cn,tx,"INSERT INTO dispatch.driver_pairing(token_hash,id_driver,expires_at,created_by) VALUES(@hash,@driver,now()+interval '5 minutes','driver:otp')",ct,("hash",HashSecret(token)),("driver",(long)row["driver"]!));
        await tx.CommitAsync(ct);return token;
    }
}
