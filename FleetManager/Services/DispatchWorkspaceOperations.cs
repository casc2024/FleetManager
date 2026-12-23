using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    public async Task<Resultado> Review(WorkspaceReview req,string user,string? ip,CancellationToken ct,string? reviewerName=null)
    {
        if(req.Status=="Rejected"&&(string.IsNullOrWhiteSpace(req.Reason)||req.Reason.Trim().Length is <3 or >500))return Resultado.Mal("A rejection reason of 3-500 characters is required.");
        if(!new[]{"Approved","Captured","Flagged","Rejected"}.Contains(req.Status)||req.All&&req.Status!="Approved")return Resultado.Mal("Invalid ticket review.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var order=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o",ct,("o",req.OrderId))).OfType<JsonObject>().FirstOrDefault();
        if(order==null)return Resultado.Mal("Order not found.");
        var tickets=(await Rows(cn,tx,TicketSelect+" WHERE t.id_order=@o AND (@all OR t.id_ticket=@t) FOR UPDATE OF t",ct,("o",req.OrderId),("all",req.All),("t",req.TicketId??0))).OfType<JsonObject>().ToArray();
        if(!req.All&&tickets.Length==0)return Resultado.Mal("Ticket not found on this order.");
        var count=0;
        foreach(var ticket in tickets){
            if(Text(ticket,"status")=="Voided"){if(req.All)continue;return Resultado.Mal("Voided tickets are historical and cannot be approved or edited.");}
            if(req.All&&!CanBulkApprove(Text(ticket,"status")))continue;
            if(!req.All&&req.Revision!=null&&Id(ticket,"revision")!=req.Revision)return Resultado.Mal("Ticket changed. Reload before reviewing.");
            if(req.Status=="Approved"){
                var verified=ticket["review"]?["verifiedBy"]?.ToString();
                if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE status<>'Voided' AND id_ticket<>@id AND lower(regexp_replace(ticket_number,'[^A-Za-z0-9]','','g'))=lower(regexp_replace(@n,'[^A-Za-z0-9]','','g'))",ct,("id",Id(ticket)),("n",Text(ticket,"ticketNumber")))>0){if(req.All)continue;return Resultado.Mal("Duplicate ticket number. Correct it before approval.");}
                if(Text(ticket,"status")=="Flagged"||Text(ticket,"status")=="Rejected"||!Flag(ticket,"hasPhoto")||Number(ticket,"netTons") is not >0||(!req.Verified||req.All)&&string.IsNullOrEmpty(verified)){
                    if(req.All)continue;return Resultado.Mal("Open ticket review, resolve flags and verify the original image before approval.");
                }
            }
            if(Text(ticket,"status")==req.Status)continue;
            await Execute(cn,tx,"UPDATE dispatch.ticket SET status=@s,revision=revision+1 WHERE id_ticket=@t",ct,("s",req.Status),("t",Id(ticket)));
            var after=(JsonObject)ticket.DeepClone();after["status"]=req.Status;
            var review=after["review"] as JsonObject??new JsonObject();if(after["review"]==null)after["review"]=review;
            review["verifiedName"]=req.Status=="Approved"?reviewerName??user:null;
            review["verifiedBy"]=req.Status=="Approved"?user:null;review["verifiedAt"]=req.Status=="Approved"?DateTimeOffset.UtcNow.ToString("O"):null;
            if(req.Status=="Rejected"){review["rejectionReason"]=req.Reason!.Trim();review["rejectedBy"]=user;review["rejectedAt"]=DateTimeOffset.UtcNow.ToString("O");}
            await Execute(cn,tx,"UPDATE dispatch.ticket SET review_data=@r::jsonb WHERE id_ticket=@t",ct,("r",review.ToJsonString()),("t",Id(ticket)));
            await Audit(cn,tx,"ticket",Id(ticket),ticket,after,user,ip,ct,(long?)Number(order,"projectId"),req.OrderId,(long?)Number(ticket,"jobId"));
            await Invalidate(cn,tx,(long?)Number(ticket,"jobId"),user,ip,ct);count++;
        }
        await AutoCompleteOrder(cn,tx,req.OrderId,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien($"{count} load(s) updated. Flagged loads are excluded from bulk approval.");
    }
    static async Task Invalidate(NpgsqlConnection cn,NpgsqlTransaction tx,long? job,string user,string? ip,CancellationToken ct)
    {
        if(job==null)return;
        var before=(await Rows(cn,tx,JobSelect+" WHERE j.id_job=@j",ct,("j",job))).OfType<JsonObject>().FirstOrDefault();if(before==null)return;
        var after=Merge("job",before,new JsonObject{["workApproved"]=false,["payableApproved"]=false,["receivableApproved"]=false});
        await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("u",user),("j",job));
        if(Flag(before,"workApproved")||Flag(before,"payableApproved")||Flag(before,"receivableApproved"))await Audit(cn,tx,"job",job.Value,before,after,user,ip,ct,order:Id(before,"orderId"),job:job);
    }
    public async Task<Resultado> Capture(WorkspaceTicket req,string user,string? ip,CancellationToken ct,string? token=null)
    {
        if(string.IsNullOrWhiteSpace(req.TicketNumber)||req.TicketNumber.Length>40||!System.Text.RegularExpressions.Regex.IsMatch(req.TicketNumber,@"^[A-Za-z0-9][A-Za-z0-9 ./_-]*$"))return Resultado.Mal("Ticket number must contain letters, digits, spaces, periods, slashes, underscores or hyphens.");
        decimal? tons=req.NetTons;
        if(req.GrossLb!=null||req.TareLb!=null){if(req.GrossLb==null||req.TareLb==null||req.TareLb<0||req.GrossLb<=req.TareLb||req.GrossLb>500000)return Resultado.Mal("Gross weight must exceed nonnegative tare weight (maximum 500,000 lb).");tons=(req.GrossLb-req.TareLb)/2000m;}
        if(tons is not >0||tons>250)return Resultado.Mal("Enter verified net tons greater than zero and at most 250.");
        byte[]? photo=null;string? mime=null;
        if(!string.IsNullOrEmpty(req.PhotoBase64)){
            if(req.PhotoBase64.Length>12_000_000)return Resultado.Mal("Photo must be 8 MB or smaller.");
            try{photo=Convert.FromBase64String(req.PhotoBase64);}catch(FormatException){return Resultado.Mal("Invalid photo.");}
            mime=photo.Length>=3&&photo[0]==255&&photo[1]==216&&photo[2]==255?"image/jpeg":photo.Length>=8&&photo.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10})?"image/png":photo.Length>=12&&System.Text.Encoding.ASCII.GetString(photo,0,4)=="RIFF"&&System.Text.Encoding.ASCII.GetString(photo,8,4)=="WEBP"?"image/webp":null;
            if(photo.Length>8_388_608||mime==null)return Resultado.Mal("Upload an original JPEG, PNG or WebP photo, up to 8 MB.");
        }
        if(DispatchTicketExtraction.Validate(req.Extraction,photo!=null) is {} extractionError)return Resultado.Mal(extractionError);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+(token==null?" WHERE j.id_job=@j":" WHERE j.token=@token")+" FOR UPDATE OF j",ct,("j",req.JobId),("token",token??""))).OfType<JsonObject>().FirstOrDefault();
        if(job==null)return Resultado.Mal("Job not found.");
        // Keep retries within the authenticated job and the existing transaction lock.
        // The optional key preserves compatibility with the browser and native clients.
        string? submissionHash=null;
        if(req.ClientSubmissionId is {} submissionId){
            if(submissionId==Guid.Empty)return Resultado.Mal("Invalid client submission ID.");
            var canonical=System.Text.Json.JsonSerializer.Serialize(req with {JobId=Id(job),PhotoBase64=null,PhotoMime=mime});
            var photoHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(photo??[]));
            submissionHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical+photoHash)));
            var existing=(await Rows(cn,tx,"SELECT jsonb_build_object('id',id_ticket,'hash',review_data->'clientSubmission'->>'hash')::text FROM dispatch.ticket WHERE id_job=@j AND review_data->'clientSubmission'->>'id'=@key",ct,("j",Id(job)),("key",submissionId.ToString("D")))).OfType<JsonObject>().FirstOrDefault();
            if(existing!=null){
                if(Text(existing,"hash")!=submissionHash)return Resultado.Mal("This submission ID was already used for different ticket data.");
                await tx.CommitAsync(ct);return Resultado.Bien("Load already captured.",new{id=Id(existing),alreadyCaptured=true});
            }
        }
        if(token!=null&&Text(job,"status") is not ("In progress" or "In Transit"))return Resultado.Mal("Tickets can only be captured while the job is in progress. Completed jobs are read-only.");
        if(Text(job,"status") is "Cancelled" or "Unassigned"||Text(job,"orderStatus")=="Cancelled")return Resultado.Mal("This job or order is cancelled.");
        if(token!=null)user="driver:"+Text(job,"driverName");
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE status<>'Voided' AND lower(regexp_replace(ticket_number,'[^A-Za-z0-9]','','g'))=lower(regexp_replace(@n,'[^A-Za-z0-9]','','g'))",ct,("n",req.TicketNumber))>0)return Resultado.Mal("This ticket number already exists in this Dispatch workspace. Review the original rather than creating another load.");
        if(photo==null)return Resultado.Mal("An original ticket photo is required.");
        if(token!=null&&req.Extraction?.Reviewed!=true)return Resultado.Mal("Confirm the ticket information before submitting.");
        if((Number(job,"plannedLoads")??Number(job,"requestedLoads")) is {} limit&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.ticket WHERE status<>'Voided' AND (id_job=@j OR (id_job IS NULL AND id_order=@o AND @legacy))",ct,("j",Id(job)),("o",Id(job,"orderId")),("legacy",Flag(job,"legacy")))>=limit)return Resultado.Mal("All planned loads have tickets. Ask Dispatch to authorize an additional load.");
        var captureReview=DispatchTicketExtraction.Review(req.Extraction,user);
        if(req.ClientSubmissionId is {} clientId)captureReview["clientSubmission"]=new JsonObject{["id"]=clientId.ToString("D"),["hash"]=submissionHash};
        var reportOrder=(await Rows(cn,tx,OrderSelect+" WHERE o.id_order=@o",ct,("o",Id(job,"orderId")))).OfType<JsonObject>().Single();
        var reportSnapshot=new JsonObject();foreach(var key in new[]{"supplier","materialBuyPrice","materialUnit","material","pickup","delivery","vendor","truck","requestedQuantity","requestedLoads","orderUnit","driverName"})reportSnapshot[key]=(job.ContainsKey(key)?job[key]:reportOrder[key])?.DeepClone();
        if(req.Extraction?.Material is {Length:>0} capturedMaterial)reportSnapshot["material"]=capturedMaterial.Trim();
        var reportCompany=await ReadCompany(cn,tx,ct);reportSnapshot["company"]=Text(reportCompany,"company");
        captureReview["reportSnapshot"]=reportSnapshot;
        captureReview["photoSha256"]=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(photo!));
        captureReview["rateSnapshot"]=new JsonObject();foreach(var key in new[]{"customerRate","vendorRate","driverRate","customerRateType","vendorRateType","driverRateType","rateType"})captureReview["rateSnapshot"]![key]=job[key]?.DeepClone();
        var discrepancy=req.GrossLb!=null&&req.NetTons!=null&&Math.Abs(req.NetTons.Value-tons.Value)>0.001m;captureReview["weightDiscrepancy"]=discrepancy;
        var orderId=Id(job,"orderId");var jobId=Id(job);var rate=Number(job,"vendorRate")??0;
        var freight=Flag(job,"vendorRatePending")?null:Charge(RateBasis(job,"vendorRate"),rate,tons.Value,1,null);
        var id=await Scalar(cn,tx,"""
            INSERT INTO dispatch.ticket(id_order,id_job,load_no,ticket_number,truck,gross_lb,tare_lb,net_lb,net_tons,rate,freight,status,photo,photo_mime,created_by,review_data)
            VALUES(@o,@j,(COALESCE((SELECT sequence FROM dispatch.planned_load WHERE id_job=@j AND id_ticket IS NULL ORDER BY sequence LIMIT 1),(SELECT COALESCE(max(load_no),0)+1 FROM dispatch.ticket WHERE id_job=@j))),@n,@truck,@g,@tare,@lb,@tons,@r,@f,@reviewStatus,@photo,@mime,@u,@review::jsonb) RETURNING id_ticket
            """,ct,("o",orderId),("j",jobId),("n",req.TicketNumber.Trim()),("truck",Text(job,"truck")),("g",req.GrossLb),("tare",req.TareLb),("lb",tons*2000),("tons",Math.Round(tons.Value,3)),("r",rate),("f",freight),("photo",photo),("mime",mime),("u",user),("reviewStatus",discrepancy?"Flagged":"Captured"),("review",captureReview.ToJsonString()));
        if(job.ContainsKey("plannedLoads"))await Execute(cn,tx,"UPDATE dispatch.planned_load SET id_ticket=@ticket WHERE id_load=(SELECT id_load FROM dispatch.planned_load WHERE id_job=@j AND id_ticket IS NULL ORDER BY sequence LIMIT 1)",ct,("ticket",id),("j",jobId));
        await Invalidate(cn,tx,jobId,user,ip,ct);
        await Audit(cn,tx,"ticket",id,null,new JsonObject{["ticketNumber"]=req.TicketNumber,["netTons"]=tons,["status"]="Captured",["hasPhoto"]=photo!=null},user,ip,ct,order:orderId,job:jobId);
        await tx.CommitAsync(ct);return Resultado.Bien("Load captured. Review is required before billing.",new{id});
    }
    public async Task<JsonArray> Messages(long order,long? job,CancellationToken ct)
    {
        await using var cn=await Open(ct);return await Rows(cn,null,"SELECT to_jsonb(m)::text FROM dispatch.message m WHERE id_order=@o AND (@j::bigint IS NULL OR id_job IS NULL OR id_job=@j) ORDER BY id_message LIMIT 2000",ct,("o",order),("j",job));
    }
    public async Task<Resultado> Message(WorkspaceMessage req,string user,string? ip,CancellationToken ct,string? token=null)
    {
        if(string.IsNullOrWhiteSpace(req.Body)||req.Body.Length>1600||req.Body.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'))return Resultado.Mal("Message must contain 1–1,600 readable characters.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var order=req.OrderId;var job=req.JobId;
        if(token!=null){var j=(await Rows(cn,tx,JobSelect+" WHERE j.token=@token",ct,("token",token))).OfType<JsonObject>().FirstOrDefault();if(j==null)return Resultado.Mal("Job not found.");order=Id(j,"orderId");job=Id(j);user="driver:"+Text(j,"driverName");}
        if(await Scalar(cn,tx,"SELECT count(*) FROM dispatch.dispatch_order WHERE id_order=@o",ct,("o",order))==0)return Resultado.Mal("Order not found.");
        if(job!=null&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job WHERE id_job=@j AND id_order=@o",ct,("j",job),("o",order))==0)return Resultado.Mal("Job not found on this order.");
        var id=await Scalar(cn,tx,"INSERT INTO dispatch.message(id_order,id_job,body,sender,channel,delivery_status) VALUES(@o,@j,@b,@u,'app',@s) RETURNING id_message",ct,("o",order),("j",job),("b",req.Body.Trim()),("u",user),("s",req.SendSms&&token==null?"SMS pending":"Saved in app"));
        await Audit(cn,tx,"message",id,null,new JsonObject{["body"]=req.Body,["jobId"]=job},user,ip,ct,order:order,job:job);await tx.CommitAsync(ct);return Resultado.Bien("Message saved.",new{id,orderId=order,jobId=job});
    }
    public async Task SmsDelivery(long id,string status,CancellationToken ct)
    {await using var cn=await Open(ct);await using var cmd=Command(cn,null,"UPDATE dispatch.message SET channel='app + SMS',delivery_status=@s WHERE id_message=@id",("s",status),("id",id));await cmd.ExecuteNonQueryAsync(ct);}
    public async Task RecordEmail(long order,string[] recipients,bool sent,string user,string? ip,CancellationToken ct)
    {await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Audit(cn,tx,"email",order,null,new JsonObject{["recipients"]=string.Join(", ",recipients),["deliveryStatus"]=sent?"Sent":"Failed"},user,ip,ct,order:order);await tx.CommitAsync(ct);}
    public async Task<JsonObject?> Mobile(string token,CancellationToken ct)
    {
        await using var cn=await Open(ct);
        var job=(await Rows(cn,null,JobSelect+" WHERE j.token=@token",ct,("token",token))).OfType<JsonObject>().FirstOrDefault();if(job==null||!DispatchTruckPlan.Released(job)&&Text(job,"status") is not ("Accepted" or "In progress" or "Paused" or "Completed" or "Declined" or "Cancelled"))return null;
        var order=(await Rows(cn,null,OrderSelect+" WHERE o.id_order=@o",ct,("o",Id(job,"orderId")))).OfType<JsonObject>().Single();
        var project=(await Rows(cn,null,ProjectSelect+" WHERE p.id_project=@id",ct,("id",Id(order,"projectId")))).OfType<JsonObject>().FirstOrDefault();
        var showDriverRate=project!=null&&Flag(project,"showDriverRateInMobile")&&!Flag(job,"driverRatePending");
        var driverRate=Number(job,"driverRate");var driverRateType=RateBasis(job,"driverRate");
        DispatchPermissions.RemoveRates(job);DispatchPermissions.RemoveRates(order);
        if(showDriverRate&&driverRate!=null){job["driverRate"]=driverRate.Value;job["driverRateType"]=driverRateType;}
        foreach(var k in new[]{"customerRate","vendorRate","payable","receivable","driverPhone","token","internalNotes","materialBuyPrice","materialSellPrice","documentUrl","customerRateType","vendorRateType","customerRateCard","vendorRateCard","vendorRatePending","driverRatePending"}){job.Remove(k);order.Remove(k);}
        foreach(var key in new[]{"projectNotes","orderNotes","chargeToAccount"})order.Remove(key);
        if(order["orderMaterials"] is JsonArray materials)foreach(var material in materials.OfType<JsonObject>()){material.Remove("buyPrice");material.Remove("sellPrice");}
        var tickets=await Rows(cn,null,TicketSelect+" WHERE COALESCE(t.id_job,legacy.id_job)=@j AND t.status<>'Voided' ORDER BY t.load_no",ct,("j",Id(job)));
        foreach(var t in tickets.OfType<JsonObject>()){t.Remove("rate");t.Remove("freight");t.Remove("review");}
        return new(){["job"]=job.DeepClone(),["order"]=order.DeepClone(),["tickets"]=tickets,["messages"]=await Messages(Id(order),Id(job),ct)};
    }
    public async Task<Resultado> MobileStatus(string token,string status,string? ip,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);
        var job=(await Rows(cn,tx,JobSelect+" WHERE j.token=@t FOR UPDATE OF j",ct,("t",token))).OfType<JsonObject>().FirstOrDefault();if(job==null)return Resultado.Mal("Job not found.");
        var current=Text(job,"status");
        if(Text(job,"orderStatus")=="Cancelled")return Resultado.Mal("This order is cancelled.");
        if(!(current=="Sent"&&status is "Accepted" or "Declined"||current=="Accepted"&&status=="In progress"||current=="In progress"&&status is "Completed" or "Paused"||current=="Paused"&&status=="In progress"))return Resultado.Mal("Refresh the job and follow Accept → Start → Complete.");
        var patch=new JsonObject{["status"]=status};if(status=="In progress")patch["startAt"]=DateTimeOffset.UtcNow.ToString("O");if(status=="Completed")patch["endAt"]=DateTimeOffset.UtcNow.ToString("O");
        if(status=="Paused")patch["pausedAt"]=DateTimeOffset.UtcNow.ToString("O");
        if(current=="Paused"&&status=="In progress"){
            if(DateTimeOffset.TryParse(Text(job,"pausedAt"),out var paused))patch["pauseMinutes"]=(Number(job,"pauseMinutes")??0)+(decimal)(DateTimeOffset.UtcNow-paused).TotalMinutes;
            patch["pausedAt"]=null;patch["startAt"]=job["startAt"]?.DeepClone();
        }
        var after=Merge("job",job,patch);if(Validate("job",after) is {} error)return Resultado.Mal(error);
        var user="driver:"+Text(job,"driverName");await Execute(cn,tx,"UPDATE dispatch.job SET data=@d::jsonb,revision=revision+1,updated_at=clock_timestamp(),updated_by=@u WHERE id_job=@j",ct,("d",after.ToJsonString()),("u",user),("j",Id(job)));
        if(Flag(job,"legacy"))await Execute(cn,tx,"UPDATE dispatch.dispatch_order SET status=@s WHERE id_order=@o",ct,("s",status),("o",Id(job,"orderId")));
        await Audit(cn,tx,"job",Id(job),job,after,user,ip,ct,order:Id(job,"orderId"),job:Id(job));await AutoCompleteOrder(cn,tx,Id(job,"orderId"),user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Job updated.");
    }
    public Task<Resultado> Location(string token,WorkspaceLocation req,CancellationToken ct)=>Locations(token,[req],ct);
    public async Task<JsonArray> Track(long job,CancellationToken ct)
    {await using var cn=await Open(ct);return await Rows(cn,null,"SELECT to_jsonb(l)::text FROM (SELECT * FROM dispatch.location WHERE id_job=@j ORDER BY coalesce(captured_at,recorded_at) DESC,id_location DESC LIMIT 2000) l ORDER BY coalesce(captured_at,recorded_at),id_location",ct,("j",job));}
    public async Task<List<(long Id,byte[] Bytes,string Mime)>> Photos(long? order,long? job,string? token,CancellationToken ct)
    {
        await using var cn=await Open(ct);await using var cmd=Command(cn,null,"""
            SELECT t.id_ticket,t.photo,COALESCE(t.photo_mime,'image/jpeg') FROM dispatch.ticket t
            JOIN dispatch.dispatch_order o ON o.id_order=t.id_order
            LEFT JOIN dispatch.job j ON j.id_job=t.id_job OR t.id_job IS NULL AND j.id_order=o.id_order AND j.id_driver=o.id_driver AND j.is_legacy
            WHERE t.photo IS NOT NULL AND (@o::bigint IS NULL OR o.id_order=@o) AND (@j::bigint IS NULL OR j.id_job=@j) AND (@token::text IS NULL OR j.token=@token)
            ORDER BY t.id_ticket
            """,("o",order),("j",job),("token",token));
        var list=new List<(long,byte[],string)>();await using var rd=await cmd.ExecuteReaderAsync(ct);while(await rd.ReadAsync(ct))list.Add((rd.GetInt64(0),rd.GetFieldValue<byte[]>(1),rd.GetString(2)));return list;
    }
}
