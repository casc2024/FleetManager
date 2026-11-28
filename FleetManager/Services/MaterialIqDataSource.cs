using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npgsql;

namespace FleetManager.Services;

/// <summary>The MaterialIQ module's active demo data source; other modules are unaffected.</summary>
public static class MaterialIqDataSource
{
    public const string Schema="materialiq_demo";
    public const string SeedMarker="/*MATERIALIQ_DATABASE_SEED*/null";
    public static async Task<JsonObject> SeedAsync(NpgsqlConnection cn,CancellationToken ct){
        await using var cmd=new NpgsqlCommand("SELECT data::text FROM materialiq_demo.model_reference_seed WHERE id=1",cn);
        var json=await cmd.ExecuteScalarAsync(ct) as string;
        if(json==null)throw new InvalidOperationException("MaterialIQ demo data is not installed.");
        return JsonNode.Parse(json)!.AsObject();
    }
    public static string Render(string html,JsonObject seed){
        if(!html.Contains(SeedMarker)||html.IndexOf(SeedMarker)!=html.LastIndexOf(SeedMarker))throw new InvalidOperationException("MaterialIQ database seed marker is missing or duplicated.");
        var data=(JsonObject)seed.DeepClone();data["dataSchema"]=Schema;
        data["sourceDate"]??=data["inventories"]?.AsArray().OfType<JsonObject>().Select(x=>x["date"]?.ToString()).OrderBy(x=>x).FirstOrDefault();
        data["sourceNotes"]??=new JsonArray("Fictional demonstration data. These records do not represent actual company inventory or purchases.");
        data["priceHistory"]??=new JsonArray();data["coefficients"]??=new JsonObject();
        var json=JsonSerializer.Serialize(data,new JsonSerializerOptions{Encoder=JavaScriptEncoder.Default});
        return html.Replace(SeedMarker,json,StringComparison.Ordinal);
    }
}
