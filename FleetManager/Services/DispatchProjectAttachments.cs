using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    const int ProjectFileLimit=10*1024*1024,ProjectBatchLimit=20*1024*1024;
    record ProjectUpload(string Name,byte[] Bytes);
    static (List<ProjectUpload> Files,string? Error) ProjectUploads(JsonObject data)
    {
        var files=new List<ProjectUpload>();if(data["attachments"]==null)return(files,null);
        if(data["attachments"] is not JsonArray rows||rows.Count>10)return(files,"Attach at most 10 files per save.");
        var total=0;
        foreach(var row in rows){
            if(row is not JsonObject file)return(files,"Invalid project attachment.");
            var name=Text(file,"name").Trim();var encoded=Text(file,"base64");
            if(name.Length is <1 or >200||name.Any(c=>char.IsControl(c)||"/\\<>:\"|?*".Contains(c)))return(files,"Enter a valid attachment filename (maximum 200 characters).");
            if(encoded.Length>((ProjectFileLimit+2)/3)*4)return(files,"Each file must be 10 MB or smaller.");
            byte[] bytes;try{bytes=Convert.FromBase64String(encoded);}catch(FormatException){return(files,"Invalid attachment content.");}
            if(bytes.Length is <1 or >ProjectFileLimit)return(files,"Each file must contain data and be 10 MB or smaller.");
            total+=bytes.Length;if(total>ProjectBatchLimit)return(files,"Attach at most 20 MB per save.");
            files.Add(new(name,bytes));
        }
        return(files,null);
    }
    const string ProjectFilesSchema="""
        CREATE TABLE IF NOT EXISTS dispatch.project_attachment(
          id_attachment BIGSERIAL PRIMARY KEY,
          id_project BIGINT NOT NULL REFERENCES dispatch.project(id_project) ON DELETE CASCADE,
          file_name VARCHAR(200) NOT NULL,
          content BYTEA NOT NULL CHECK(octet_length(content) BETWEEN 1 AND 10485760),
          sha256 VARCHAR(64) NOT NULL,
          created_by TEXT NOT NULL,
          created_at TIMESTAMPTZ NOT NULL DEFAULT clock_timestamp()
        );
        CREATE INDEX IF NOT EXISTS ix_dispatch_project_attachment ON dispatch.project_attachment(id_project,id_attachment);
        """;
    static async Task SaveProjectFiles(NpgsqlConnection cn,NpgsqlTransaction tx,long project,List<ProjectUpload> files,string user,string? ip,CancellationToken ct)
    {
        if(files.Count==0)return;
        // Additive installation in the Dispatch schema, serialized by the workspace lock.
        await Execute(cn,tx,ProjectFilesSchema,ct);
        foreach(var file in files){
            var hash=Convert.ToHexString(SHA256.HashData(file.Bytes)).ToLowerInvariant();
            var id=await Scalar(cn,tx,"INSERT INTO dispatch.project_attachment(id_project,file_name,content,sha256,created_by) VALUES(@p,@name,@bytes,@hash,@u) RETURNING id_attachment",ct,("p",project),("name",file.Name),("bytes",file.Bytes),("hash",hash),("u",user));
            await Audit(cn,tx,"project_attachment",id,null,new JsonObject{["projectCode"]="PROJ-"+project.ToString("D6"),["fileName"]=file.Name,["sizeBytes"]=file.Bytes.Length,["sha256"]=hash},user,ip,ct,project:project);
        }
    }
    public async Task<JsonArray> ProjectAttachments(long project,CancellationToken ct)
    {
        await using var cn=await Open(ct);
        if(await Scalar(cn,null,"SELECT CASE WHEN to_regclass('dispatch.project_attachment') IS NULL THEN 0 ELSE 1 END",ct)==0)return new();
        return await Rows(cn,null,"SELECT jsonb_build_object('id',id_attachment,'name',file_name,'size',octet_length(content),'createdBy',created_by,'createdAt',created_at)::text FROM dispatch.project_attachment WHERE id_project=@p ORDER BY id_attachment",ct,("p",project));
    }
    public async Task<(string Name,byte[] Bytes)?> ProjectAttachment(long project,long id,CancellationToken ct)
    {
        await using var cn=await Open(ct);
        if(await Scalar(cn,null,"SELECT CASE WHEN to_regclass('dispatch.project_attachment') IS NULL THEN 0 ELSE 1 END",ct)==0)return null;
        await using var cmd=Command(cn,null,"SELECT file_name,content FROM dispatch.project_attachment WHERE id_project=@p AND id_attachment=@id",("p",project),("id",id));
        await using var rd=await cmd.ExecuteReaderAsync(ct);return await rd.ReadAsync(ct)?(rd.GetString(0),rd.GetFieldValue<byte[]>(1)):null;
    }
}
