using System.Text.Json.Nodes;
using FleetManager.Models;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static Task<JsonArray> ReadDriverContacts(NpgsqlConnection cn,NpgsqlTransaction tx,CancellationToken ct)=>Rows(cn,tx,"SELECT (profile||jsonb_build_object('id',id_driver,'name',name,'phone',phone,'active',is_active))::text FROM dispatch.driver ORDER BY id_driver FOR UPDATE",ct);
    static string? DriverContactConflict(IEnumerable<JsonObject> drivers,JsonObject data,long? ownId){
        foreach(var key in new[]{"email","phone"}){
            var match=drivers.FirstOrDefault(d=>Number(d,"id")!=ownId&&DispatchModuleUser.SameContact(d,data,key));
            if(match!=null)return $"{(key=="email"?"Email address":"Phone number")} is already assigned to driver {Text(match,"name")}. Edit that driver instead of creating a duplicate.";
        }
        return null;
    }
}
