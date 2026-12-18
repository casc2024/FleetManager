using FleetManager.Models;
using System.Text.Json.Nodes;
using Npgsql;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Services;
public partial class DispatchWorkspaceRepository
{
    static async Task<string?> ResolveProjectCustomer(NpgsqlConnection cn,NpgsqlTransaction tx,JsonObject? before,JsonObject input,JsonObject patch,CancellationToken ct)
    {
        if(!input.ContainsKey("customerAccountId")){
            if(Number(before??new(),"customerAccountId")!=null&&input.ContainsKey("customer")&&Text(input,"customer")!=Text(before!,"customer"))return "Select the Customer Account to change the project customer.";
            return null; // Existing API clients retain their pre-catalog request format.
        }
        if(input["customerAccountId"]==null){
            if(before!=null&&before["customerAccountId"]==null&&Text(input,"customer")==Text(before,"customer")){patch["customerAccountId"]=null;patch["customer"]=before["customer"]?.DeepClone();return null;}
            return "Select a Customer Account from Settings / Accounts.";
        }
        var id=Number(input,"customerAccountId");if(id==null||id<=0||id>long.MaxValue||id!=decimal.Truncate(id.Value))return "Select a valid Customer Account.";
        var accounts=await ReadAccounts(cn,tx,ct);var account=accounts.OfType<JsonObject>().FirstOrDefault(a=>Id(a)==id&&!Flag(a,"deleted")&&DispatchAccount.IsCustomer(a));
        if(account!=null){patch["customerAccountId"]=id.Value;patch["customer"]=Text(account,"name");return null;}
        if(before!=null&&Number(before,"customerAccountId")==id){patch["customerAccountId"]=id.Value;patch["customer"]=before["customer"]?.DeepClone();return null;}
        return "The selected Customer Account is unavailable. Refresh the list.";
    }
}
