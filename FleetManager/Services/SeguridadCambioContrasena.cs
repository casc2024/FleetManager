using Npgsql;

namespace FleetManager.Services;

public partial class SeguridadRepositorioPostgres
{
    public async Task<(bool Ok,string? Error,string? Email,string? Name)> CambiarContrasenaAsync(long idUser,string actual,string nueva,string confirmacion,string? ip,CancellationToken ct=default)
    {
        if(string.IsNullOrEmpty(actual)||actual.Length>1024)return(false,"Enter your current password.",null,null);
        if(nueva.Length is <12 or >128)return(false,"Use a new password with 12–128 characters.",null,null);
        if(nueva!=confirmacion)return(false,"New passwords must match.",null,null);
        if(nueva==actual)return(false,"Choose a password different from your current password.",null,null);
        await using var cn=await AbrirAsync(ct);
        await using var tx=await cn.BeginTransactionAsync(ct);
        string hash,email,name,username;
        await using(var read=new NpgsqlCommand("SELECT password_hash,email,first_name,last_name,username FROM seguridad.app_user WHERE id_user=@id AND is_active FOR UPDATE",cn,tx)){
            read.Parameters.AddWithValue("id",idUser);
            await using var rd=await read.ExecuteReaderAsync(ct);
            if(!await rd.ReadAsync(ct))return(false,"Your account is unavailable.",null,null);
            hash=rd.GetString(0);email=rd.GetString(1);name=(rd.GetString(2)+" "+rd.GetString(3)).Trim();username=rd.GetString(4);
        }
        if(!HashContrasena.Verificar(actual,hash))return(false,"Your current password is incorrect.",null,null);
        await ContextoAsync(cn,tx,username,ip,ct);
        await using(var update=new NpgsqlCommand("UPDATE seguridad.app_user SET password_hash=@hash WHERE id_user=@id",cn,tx)){
            update.Parameters.AddWithValue("hash",HashContrasena.Crear(nueva));update.Parameters.AddWithValue("id",idUser);await update.ExecuteNonQueryAsync(ct);
        }
        await using(var installed=new NpgsqlCommand("SELECT to_regclass('dispatch.user_access') IS NOT NULL",cn,tx)){
            if((bool)(await installed.ExecuteScalarAsync(ct))!){
                await using var invalidate=new NpgsqlCommand("UPDATE dispatch.user_access SET token_hash=NULL,consumed_at=now() WHERE auth_user_id=@id AND consumed_at IS NULL",cn,tx);
                invalidate.Parameters.AddWithValue("id",idUser);await invalidate.ExecuteNonQueryAsync(ct);
            }
        }
        await tx.CommitAsync(ct);
        return(true,null,email,name);
    }
}
