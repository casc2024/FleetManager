using System.Text.Json.Nodes;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    public async Task RecordProjectQuoteEmail(long project,int revision,string[] to,string subject,string file,bool sent,string user,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);
        await Audit(cn,tx,"project_email",project,null,new JsonObject{["projectCode"]="PROJ-"+project.ToString("D6"),["projectRevision"]=revision,["recipients"]=new JsonArray(to.Select(x=>(JsonNode?)JsonValue.Create(x)).ToArray()),["subject"]=subject,["fileName"]=file,["sent"]=sent},user,ip,ct,project:project);await tx.CommitAsync(ct);
    }
}
