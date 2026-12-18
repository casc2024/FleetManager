using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadRateCards(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)=>Rows(cn,tx,"""
        SELECT ((detail::jsonb->'after')||jsonb_build_object('id',entity_id,'revision',id,'updatedAt',created_at,'updatedBy',username))::text
        FROM (SELECT DISTINCT ON(entity_id) entity_id,id,detail,created_at,username FROM dispatch.change_log
          WHERE entity='workspace_rate_card' ORDER BY entity_id,id DESC) latest ORDER BY entity_id
        """,ct);
    static async Task<JsonObject> ReadRateFuel(NpgsqlConnection cn,NpgsqlTransaction? tx,CancellationToken ct)
    {
        var rows=await Rows(cn,tx,"SELECT ((detail::jsonb->'after')||jsonb_build_object('revision',id,'updatedAt',created_at,'updatedBy',username))::text FROM dispatch.change_log WHERE entity='workspace_rate_fuel' AND entity_id=1 ORDER BY id DESC LIMIT 1",ct);
        return rows.OfType<JsonObject>().FirstOrDefault() is {} row?(JsonObject)row.DeepClone():new(){["pct"]=0,["revision"]=0};
    }
    public async Task<JsonObject> RateCards(CancellationToken ct){await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead,ct);var cards=await ReadRateCards(cn,tx,ct);var fuel=await ReadRateFuel(cn,tx,ct);await tx.CommitAsync(ct);return new(){["cards"]=cards,["fuel"]=fuel};}
    public async Task<Resultado> SaveRateFuel(WorkspaceCommand request,string user,string? ip,CancellationToken ct)
    {
        if(request.Data.Count!=1||Number(request.Data,"pct") is not {} pct||!DispatchRateCard.ValidFuel(pct))return Resultado.Mal("Fuel surcharge must be between 0 and 1000 percent with up to two decimals.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var before=await ReadRateFuel(cn,tx,ct);if(Number(before,"revision")!=request.Revision)return Resultado.Mal("Fuel surcharge changed. Refresh Rates before saving.");await Audit(cn,tx,"rate_fuel",1,before,new JsonObject{["pct"]=pct},user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Global fuel surcharge saved.");
    }
    public async Task<Resultado> SaveRateCard(DispatchRateCardCommand request,string user,string? ip,CancellationToken ct)
    {
        var (data,error)=DispatchRateCard.Parse(request.Data);if(error!=null)return Resultado.Mal(error);if(!DispatchRateCard.ValidFuel(request.FuelPct))return Resultado.Mal("Enter a fuel surcharge from 0 to 1000 percent with up to two decimals.");
        await using var cn=await Open(ct);await using var tx=await cn.BeginTransactionAsync(ct);await Lock(cn,tx,ct);var rows=await ReadRateCards(cn,tx,ct);var fuel=await ReadRateFuel(cn,tx,ct);
        if(Number(fuel,"revision")!=request.FuelRevision)return Resultado.Mal("Fuel surcharge changed. Refresh Rates before saving.");
        var before=request.Id is >0?rows.OfType<JsonObject>().SingleOrDefault(r=>Id(r)==request.Id):null;
        if(request.Id!=null&&(before==null||Number(before,"revision")!=request.Revision)||request.Id==null&&request.Revision!=0)return Resultado.Mal("Rate card changed. Refresh Rates before saving.");
        data["accountName"]="All / Default";data["projectName"]="All";
        if(Number(data,"accountId") is {} accountId){var accounts=await ReadAccounts(cn,tx,ct);var account=accounts.OfType<JsonObject>().SingleOrDefault(a=>Id(a)==accountId&&!Flag(a,"deleted")&&Text(a,"status")!="Inactive"&&(Text(data,"side")=="Customer"?DispatchAccount.IsCustomer(a):DispatchAccount.IsVendor(a)));if(account!=null)data["accountName"]=Text(account,"name");else if(before!=null&&Number(before,"accountId")==accountId&&Text(before,"side")==Text(data,"side"))data["accountName"]=before["accountName"]?.DeepClone();else return Resultado.Mal("Select an account matching the rate side from the Dispatch directory.");}
        if(Number(data,"projectId") is {} projectId){var projects=await Rows(cn,tx,ProjectSelect+" WHERE p.id_project=@id",ct,("id",(long)projectId));if(projects.OfType<JsonObject>().FirstOrDefault() is {} project)data["projectName"]=Text(project,"name");else if(before!=null&&Number(before,"projectId")==projectId)data["projectName"]=before["projectName"]?.DeepClone();else return Resultado.Mal("Select an existing Dispatch project.");}
        string Normalize(string text)=>string.Join(' ',text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        if(rows.OfType<JsonObject>().Any(r=>Id(r)!=request.Id&&Text(r,"side")==Text(data,"side")&&Normalize(Text(r,"name"))==Normalize(Text(data,"name"))))return Resultado.Mal("A rate card with this name and side already exists.");
        if(Flag(data,"primary")&&Text(data,"status")=="Active"&&rows.OfType<JsonObject>().Any(r=>Id(r)!=request.Id&&Flag(r,"primary")&&Text(r,"status")=="Active"&&Number(r,"accountId")==Number(data,"accountId")&&Number(r,"projectId")==Number(data,"projectId")&&new[]{"side","equipment","service"}.All(k=>Normalize(Text(r,k))==Normalize(Text(data,k)))))return Resultado.Mal("An active primary rate already exists for this exact scope.");
        if(Number(fuel,"pct")!=request.FuelPct)await Audit(cn,tx,"rate_fuel",1,fuel,new JsonObject{["pct"]=request.FuelPct},user,ip,ct);
        var id=request.Id??rows.OfType<JsonObject>().Select(r=>Id(r)).DefaultIfEmpty(0).Max()+1;await Audit(cn,tx,"rate_card",id,before,data,user,ip,ct);await tx.CommitAsync(ct);return Resultado.Bien("Dispatch rate card saved.",new{id});
    }
}
