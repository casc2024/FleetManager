using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadEquipment(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_equipment' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    public async Task<JsonArray> Equipment(CancellationToken ct){await using var cn=await Open(ct);return await ReadEquipment(cn,null,ct);}
    public async Task<Resultado> SaveEquipment(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchEquipment.Parse(request.Data);if(error!=null)return Resultado.Mal(error);
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadEquipment(cn,tx,ct);
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==request.Id):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Equipment changed. Refresh Equipment Management before saving.");
        if(before!=null&&(Text(before,"ownership")!=Text(data,"ownership")||Number(before,"vendorId")!=Number(data,"vendorId")))return Resultado.Mal("Equipment ownership cannot change through an ordinary edit. An authorized transfer is required.");
        if(Text(data,"ownership")=="Internal"&&Number(data,"vendorId")!=null||Text(data,"ownership")=="External"&&Number(data,"vendorId")==null)return Resultado.Mal("Select the company or an active Vendor as the equipment owner.");
        if(before!=null&&Text(before,"number")!=Text(data,"number")&&await Scalar(cn,tx,"SELECT count(*) FROM dispatch.job WHERE data->>'truck'=@n OR data->>'trailer'=@n",ct,("n",Text(before,"number")))>0)return Resultado.Mal("Equipment used by recorded jobs cannot be renamed. Its history must be preserved.");
        string Normalize(string value)=>string.Join(' ',value.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        if(rows.OfType<JsonObject>().Any(r=>Id(r)!=request.Id&&Text(r,"ownership")==Text(data,"ownership")&&Number(r,"vendorId")==Number(data,"vendorId")&&(Normalize(Text(r,"number"))==Normalize(Text(data,"number"))||Text(data,"external")!=""&&Normalize(Text(r,"external"))==Normalize(Text(data,"external")))))return Resultado.Mal("Equipment number or external ID already exists, including inactive equipment.");
        data["vendorName"]="";
        if(Number(data,"vendorId") is {} vendorId){
            var vendors=await ReadAccounts(cn,tx,ct);var vendor=vendors.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==vendorId&&!Flag(r,"deleted")&&Text(r,"status")!="Inactive"&&DispatchAccount.IsVendor(r));
            if(vendor!=null)data["vendorName"]=Text(vendor,"name");
            else if(before!=null&&Number(before,"vendorId")==vendorId)data["vendorName"]=before["vendorName"]?.DeepClone();
            else return Resultado.Mal("Select a Vendor account from the Dispatch directory.");
        }
        data["company"]=Text(await ReadCompany(cn,tx,ct),"company") is {Length:>0} company?company:"JCK Logistics LLC";
        var id=request.Id??rows.OfType<JsonObject>().Select(r=>Id(r)).DefaultIfEmpty(0).Max()+1;await Audit(cn,tx,"equipment",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch equipment saved.",new{id});
    }
}
