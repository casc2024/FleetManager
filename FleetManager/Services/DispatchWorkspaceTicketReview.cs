using System.Text.Json.Nodes;
using FleetManager.Models;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> CorrectTicket(long id,WorkspaceTicketReview req,string user,string? ip,CancellationToken ct)
    {
        if(req.Action is not ("save" or "approve" or "unapprove" or "flag" or "unflag" or "ocr"))return Resultado.Mal("Invalid review action.");
        if(req.OcrText?.Length>30000||req.OcrText?.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t')==true)return Resultado.Mal("OCR text contains unsupported characters or exceeds 30,000 characters.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var before=(await Rows(cn,tx,TicketSelect+" WHERE t.id_ticket=@id AND t.id_order=@o FOR UPDATE OF t",ct,("id",id),("o",req.OrderId))).OfType<JsonObject>().FirstOrDefault();
        if(before==null)return Resultado.Mal("Ticket not found on this order.");
        if(Text(before,"status")=="Voided")return Resultado.Mal("Voided tickets are historical and cannot be approved or edited.");
        if(Id(before,"revision")!=req.Revision)return Resultado.Mal("Ticket changed. Reload the ticket before saving.");
        var after=(JsonObject)before.DeepClone();var review=after["review"] as JsonObject??new JsonObject();if(after["review"]==null)after["review"]=review;
        var changed=false;
        if(req.Action is "save" or "approve"){
            var number=req.TicketNumber?.Trim()??"";
            if(number.Length is <1 or >40||!System.Text.RegularExpressions.Regex.IsMatch(number,@"^[A-Za-z0-9][A-Za-z0-9 ./_-]*$"))return Resultado.Mal("Enter a valid ticket number (letters, digits, spaces, periods, slashes, underscores or hyphens).");
            if(req.NetTons<=0||req.NetTons>250||decimal.Round(req.NetTons,3)!=req.NetTons)return Resultado.Mal("Net short tons must be greater than zero and at most 250, with up to three decimals.");
            if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE status<>'Voided' AND id_ticket<>@id AND lower(regexp_replace(ticket_number,'[^A-Za-z0-9]','','g'))=lower(regexp_replace(@n,'[^A-Za-z0-9]','','g'))",ct,("id",id),("n",number))>0)return Resultado.Mal("Duplicate ticket number. Review the original records before saving.");
            changed=Text(before,"ticketNumber")!=number||Number(before,"netTons")!=req.NetTons;
            if(changed){
                after["ticketNumber"]=number;after["netTons"]=req.NetTons;after["netLb"]=req.NetTons*2000;after["grossLb"]=null;after["tareLb"]=null;review["verifiedBy"]=null;review["verifiedAt"]=null;
                after["status"]=Text(before,"status")=="Flagged"?"Flagged":"Captured";
                var job=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j",ct,("j",Number(before,"jobId")))).OfType<JsonObject>().FirstOrDefault();
                if(job!=null){after["rate"]=Number(job,"vendorRate");after["freight"]=Flag(job,"vendorRatePending")?null:Charge(RateBasis(job,"vendorRate"),Number(job,"vendorRate")??0,req.NetTons,1,Hours(job));}
            }
            if(req.Action=="save"&&req.Verified&&Flag(before,"hasPhoto")){review["verifiedBy"]=user;review["verifiedAt"]=DateTimeOffset.UtcNow.ToString("O");}
            if(req.Action=="approve"){
                if(Text(before,"status")=="Flagged")return Resultado.Mal("Resolve the flag before approving this ticket.");
                if(!Flag(before,"hasPhoto")||!req.Verified)return Resultado.Mal("Verify the ticket number and net short tons against the original image before approval.");
                after["status"]="Approved";review["verifiedBy"]=user;review["verifiedAt"]=DateTimeOffset.UtcNow.ToString("O");
            }
        }
        if(req.Action=="unapprove"){after["status"]="Captured";review["verifiedBy"]=null;review["verifiedAt"]=null;}
        if(req.Action is "flag" or "unflag"){after["status"]=req.Action=="flag"?"Flagged":"Captured";review["verifiedBy"]=null;review["verifiedAt"]=null;}
        if(req.Action=="ocr"){review["ocrText"]=req.OcrText??"";review["ocrAt"]=DateTimeOffset.UtcNow.ToString("O");review["ocrBy"]=user;}
        var mutated=changed||Text(before,"status")!=Text(after,"status");
        await Execute(cn,tx,"UPDATE dispatch.ticket SET ticket_number=@n,net_tons=@q,net_lb=@lb,gross_lb=@g,tare_lb=@tare,rate=@rate,freight=@freight,status=@s,review_data=@r::jsonb,revision=revision+1 WHERE id_ticket=@id",ct,("n",Text(after,"ticketNumber")),("q",Number(after,"netTons")),("lb",Number(after,"netLb")),("g",Number(after,"grossLb")),("tare",Number(after,"tareLb")),("rate",Number(after,"rate")),("freight",Number(after,"freight")),("s",Text(after,"status")),("r",review.ToJsonString()),("id",id));
        if(mutated)await Invalidate(cn,tx,(long?)Number(before,"jobId"),user,ip,ct);
        after["revision"]=req.Revision+1;
        await Audit(cn,tx,"ticket",id,before,after,user,ip,ct,order:req.OrderId,job:(long?)Number(before,"jobId"));
        await AutoCompleteOrder(cn,tx,req.OrderId,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien(req.Action=="approve"?"Ticket verified and approved.":"Ticket review saved.");
    }
}
