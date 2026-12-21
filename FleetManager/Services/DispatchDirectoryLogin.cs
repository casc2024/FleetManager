using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    async Task<(string? Error,string? Token)> PrepareDirectoryLogin(NpgsqlConnection cn,NpgsqlTransaction tx,long directoryId,JsonObject data,JsonObject? before,string actor,CancellationToken ct){
        if(await Scalar(cn,tx,"SELECT CASE WHEN to_regclass('dispatch.user_access') IS NOT NULL AND to_regclass('seguridad.app_user') IS NOT NULL THEN 1 ELSE 0 END",ct)==0)return ("Install db/dispatch_v17_directory.sql to create individual sign-in accounts.",null);
        var email=Text(data,"email");var existingId=Number(before??new(),"authUserId");
        var existing=(await Rows(cn,tx,"SELECT jsonb_build_object('id',id_user,'username',username,'admin',is_admin)::text FROM seguridad.app_user WHERE id_user=@id OR (@email<>'' AND lower(email)=lower(@email)) FOR UPDATE",ct,("id",existingId??0),("email",email))).OfType<JsonObject>().ToArray();
        if(existing.Length>1)return ("Email belongs to another sign-in account.",null);
        var login=existing.SingleOrDefault();
        var profiles=await ReadModuleUsers(cn,tx,ct);
        if(login!=null&&profiles.OfType<JsonObject>().Any(p=>Id(p)!=directoryId&&Number(p,"authUserId")==Id(login)))return ("This sign-in account is already linked to another user.",null);
        if(login!=null&&Flag(login,"admin")&&(Text(data,"status")=="Inactive"||Text(data,"firstName")==""))return ("A global administrator cannot be deactivated from the Dispatch directory.",null);
        var roles=data["roles"]!.AsArray().Select(r=>r!.ToString()).ToArray();var web=roles.Any(r=>r is "Company Admin" or "Dispatcher" or "Biller" or "Foreman" or "Reporting");
        var company=await Scalar(cn,tx,"SELECT COALESCE(NULLIF(current_setting('app.company_id',true),'')::bigint,1)",ct);
        var requestedUsername=Text(data,"username");
        var username=login==null?requestedUsername:Text(login,"username");
        if(!Regex.IsMatch(username,@"^[A-Za-z0-9._-]{3,60}$"))return("Enter a username with 3–60 letters, numbers, dots, underscores or hyphens.",null);
        if(before==null&&login!=null&&!username.Equals(requestedUsername,StringComparison.OrdinalIgnoreCase))return("This email is already linked to a different sign-in account. Edit the existing user.",null);
        if(await Scalar(cn,tx,"SELECT count(*) FROM seguridad.app_user WHERE lower(username)=lower(@username) AND id_user<>@id",ct,("username",username),("id",login==null?0:Id(login)))>0)return("Username is unavailable. Choose a different username.",null);
        if(email=="")email=username+"@users.tervox.invalid";
        var active=Text(data,"status")=="Active";
        var sql=login==null?"INSERT INTO seguridad.app_user(username,first_name,last_name,email,phone,password_hash,is_admin,can_dispatch,is_active,company_id,directory_managed,created_by) VALUES(@username,@first,@last,@email,@phone,@hash,false,@web,@active,@company,true,@actor) RETURNING id_user":"UPDATE seguridad.app_user SET first_name=@first,last_name=@last,email=@email,phone=@phone,can_dispatch=@web,is_active=@active,directory_managed=true WHERE id_user=@id RETURNING id_user";
        await Execute(cn,tx,"SELECT set_config('app.usuario',@actor,true)",ct,("actor",actor));
        var authId=await Scalar(cn,tx,sql,ct,("id",login==null?0:Id(login)),("username",username),("first",Text(data,"firstName")),("last",Text(data,"lastName")),("email",email),("phone",Text(data,"phone")),("hash",HashContrasena.Crear(Secret())),("web",web),("active",active),("company",company),("actor",actor));
        data["authUserId"]=authId;data["username"]=username;
        var send=Flag(data,"inviteEmail")||Flag(data,"inviteSms")||Flag(data,"resetAccess");string? token=null;
        if(login==null||send){
            token=Secret();await Execute(cn,tx,"INSERT INTO dispatch.user_access(company_id,directory_user_id,auth_user_id,token_hash,expires_at) VALUES(@c,@id,@auth,@hash,now()+interval '48 hours') ON CONFLICT(company_id,directory_user_id) DO UPDATE SET token_hash=excluded.token_hash,expires_at=excluded.expires_at,consumed_at=NULL",ct,("c",company),("id",directoryId),("auth",authId),("hash",HashSecret(token)));
            data["accessStatus"]="Setup required";
        }else data["accessStatus"]=before?["accessStatus"]?.DeepClone()??JsonValue.Create("Existing sign-in");
        data.Remove("resetAccess");return(null,token);
    }
    public async Task<JsonObject?> DirectorySetupInfo(string token,CancellationToken ct){
        if(!Regex.IsMatch(token,"^[a-f0-9]{64}$"))return null;
        await using var cn=await OpenForSecret("setup",HashSecret(token),ct);
        return(await Rows(cn,null,"SELECT jsonb_build_object('username',u.username,'company',c.name)::text FROM dispatch.user_access a JOIN seguridad.app_user u ON u.id_user=a.auth_user_id JOIN dispatch.company c ON c.company_id=a.company_id WHERE a.token_hash=@hash AND a.consumed_at IS NULL AND a.expires_at>now() AND u.is_active",ct,("hash",HashSecret(token)))).OfType<JsonObject>().SingleOrDefault();
    }
    public async Task<Resultado> CompleteDirectorySetup(string token,string password,CancellationToken ct){
        if(!Regex.IsMatch(token,"^[a-f0-9]{64}$")||password.Length is <12 or >128)return Resultado.Mal("Use a password with 12–128 characters.");
        await using var cn=await OpenForSecret("setup",HashSecret(token),ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var row=(await Rows(cn,tx,"SELECT jsonb_build_object('id',a.directory_user_id,'auth',a.auth_user_id)::text FROM dispatch.user_access a JOIN seguridad.app_user u ON u.id_user=a.auth_user_id WHERE token_hash=@hash AND consumed_at IS NULL AND expires_at>now() AND u.is_active FOR UPDATE OF a",ct,("hash",HashSecret(token)))).OfType<JsonObject>().SingleOrDefault();
        if(row==null)return Resultado.Mal("This setup link is invalid, expired, or already used.");
        await Execute(cn,tx,"UPDATE seguridad.app_user SET password_hash=@password WHERE id_user=@id",ct,("password",HashContrasena.Crear(password)),("id",Id(row,"auth")));
        await Execute(cn,tx,"UPDATE dispatch.user_access SET consumed_at=now(),token_hash=NULL WHERE directory_user_id=@id",ct,("id",Id(row)));
        var profile=(await ReadModuleUsers(cn,tx,ct)).OfType<JsonObject>().SingleOrDefault(p=>Id(p)==Id(row));if(profile!=null){var after=(JsonObject)profile.DeepClone();after["accessStatus"]="Ready";await Audit(cn,tx,"module_user",Id(row),profile,after,"user:setup",null,ct);}
        await tx.CommitAsync(ct);return Resultado.Bien("Password set. Sign in with your individual username.");
    }
}
