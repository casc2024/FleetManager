using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> VoidDriverTicket(string token,long id,int revision,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+" WHERE j.token=@token FOR UPDATE OF j",ct,("token",token))).OfType<JsonObject>().FirstOrDefault();
        if(job==null||Text(job,"status") is not ("In progress" or "In Transit" or "Completed")||Text(job,"orderStatus")=="Cancelled")return Resultado.Mal("This job is not available for ticket correction.");
        var before=(await Rows(cn,tx,TicketSelect+" WHERE t.id_ticket=@id AND COALESCE(t.id_job,legacy.id_job)=@job FOR UPDATE OF t",ct,("id",id),("job",Id(job)))).OfType<JsonObject>().FirstOrDefault();
        if(before==null)return Resultado.Mal("Ticket not found on this driver job.");
        if(Text(before,"status")=="Voided"){await tx.CommitAsync(ct);return Resultado.Bien("Ticket already voided.");}
        if(Id(before,"revision")!=revision)return Resultado.Mal("Ticket changed. Refresh before correcting it.");
        var after=(JsonObject)before.DeepClone();after["status"]="Voided";var review=after["review"] as JsonObject??new();after["review"]=review;
        var user="driver:"+Text(job,"driverName");review["voidedBy"]=user;review["voidedAt"]=DateTimeOffset.UtcNow.ToString("O");review["voidedFromStatus"]=Text(before,"status");
        await Execute(cn,tx,"UPDATE dispatch.ticket SET status='Voided',review_data=@review::jsonb,revision=revision+1 WHERE id_ticket=@id",ct,("review",review.ToJsonString()),("id",id));
        await Execute(cn,tx,"UPDATE dispatch.planned_load SET id_ticket=NULL WHERE id_job=@job AND id_ticket=@id",ct,("job",Id(job)),("id",id));
        await Invalidate(cn,tx,Id(job),user,ip,ct);
        await Audit(cn,tx,"ticket",id,before,after,user,ip,ct,order:Id(job,"orderId"),job:Id(job));
        await tx.CommitAsync(ct);return Resultado.Bien("Ticket voided. The original image and history are kept; a new ticket can be submitted for this load.");
    }
}
