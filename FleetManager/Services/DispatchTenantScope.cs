using System.Globalization;
using System.Security.Claims;
using Npgsql;
namespace FleetManager.Services;

// Only trusted identity claims or a verified opaque mobile credential select a tenant.
public sealed class DispatchTenantScope(IHttpContextAccessor accessor)
{
    readonly AsyncLocal<long?> overrideCompany=new();
    public long? VendorId=>accessor.HttpContext?.User.VendorFleetId();
    public long CompanyId=>overrideCompany.Value??(long.TryParse(accessor.HttpContext?.User.FindFirst("dispatch_company")?.Value,out var id)?id:accessor.HttpContext?.User.Identity?.IsAuthenticated==true?1:0);
    public IDisposable Enter(long company){var old=overrideCompany.Value;overrideCompany.Value=company;return new Restore(()=>overrideCompany.Value=old);}
    sealed class Restore(Action restore):IDisposable{public void Dispose()=>restore();}
    public async Task Apply(NpgsqlConnection cn,CancellationToken ct,string? secretKind=null,string? secret=null){
        if(accessor.HttpContext==null&&overrideCompany.Value==null&&secretKind==null)return; // Trusted scheduled workers; no user-controlled query.
        await using(var check=new NpgsqlCommand("SELECT to_regclass('dispatch.company') IS NOT NULL",cn))
            if(!(bool)(await check.ExecuteScalarAsync(ct))!)throw new DispatchSchemaUpgradeRequiredException("Install db/dispatch_v17_directory.sql before using this version.",new InvalidOperationException("Tenant migration required"));
        long company=CompanyId;
        if(secretKind!=null&&secret!=null){
            var sql=secretKind switch{"pairing"=>"SELECT company_id FROM dispatch.driver_pairing WHERE token_hash=@secret AND consumed_at IS NULL AND expires_at>now()","phone"=>"SELECT CASE WHEN count(DISTINCT company_id)=1 THEN min(company_id) ELSE 0 END FROM dispatch.driver WHERE phone=@secret AND is_active","challenge"=>"SELECT company_id FROM dispatch.driver_otp WHERE id_challenge::text=@secret AND consumed_at IS NULL AND expires_at>now()","setup"=>"SELECT company_id FROM dispatch.user_access WHERE token_hash=@secret AND consumed_at IS NULL AND expires_at>now()",_=>throw new ArgumentException("Unknown credential kind")};
            await using var lookup=new NpgsqlCommand(sql,cn);lookup.Parameters.AddWithValue("secret",secret);company=Convert.ToInt64(await lookup.ExecuteScalarAsync(ct)??0);
        }else if(accessor.HttpContext?.GetRouteValue("token")!=null||company==0||accessor.HttpContext?.Request.Path.Value?.Contains("/mobile/")==true||accessor.HttpContext?.Request.Path.Value?.Contains("/driver-device/")==true){
            var context=accessor.HttpContext;var token=context?.GetRouteValue("token")?.ToString();var header=context?.Request.Headers.Authorization.ToString()??"";
            if(!string.IsNullOrEmpty(token)){
                await using var lookup=new NpgsqlCommand("SELECT company_id FROM dispatch.job WHERE token=@token UNION SELECT company_id FROM dispatch.dispatch_order WHERE token=@token LIMIT 1",cn);lookup.Parameters.AddWithValue("token",token);company=Convert.ToInt64(await lookup.ExecuteScalarAsync(ct)??0);
            }else if(header.StartsWith("Bearer ",StringComparison.Ordinal)){
                var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(header[7..]))).ToLowerInvariant();
                await using var lookup=new NpgsqlCommand("SELECT company_id FROM dispatch.driver_device WHERE credential_hash=@hash AND revoked_at IS NULL",cn);lookup.Parameters.AddWithValue("hash",hash);company=Convert.ToInt64(await lookup.ExecuteScalarAsync(ct)??0);
            }
        }
        await using var cmd=new NpgsqlCommand("SELECT set_config('app.company_id',@company,false); SET ROLE tervox_dispatch_app",cn);cmd.Parameters.AddWithValue("company",company.ToString(CultureInfo.InvariantCulture));await cmd.ExecuteNonQueryAsync(ct);
    }
}
