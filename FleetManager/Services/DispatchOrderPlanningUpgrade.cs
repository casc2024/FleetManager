using FleetManager.Models;
using Npgsql;
using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Services;

public sealed class DispatchSchemaUpgradeRequiredException(string message,Exception? inner=null):Exception(message,inner);

public partial class DispatchWorkspaceRepository
{
    // Same transaction and workspace lock as SaveOrder. Never assigns drivers or releases jobs.
    static async Task EnsureOrderPlanning(NpgsqlConnection cn,NpgsqlTransaction tx,string user,string? ip,CancellationToken ct)
    {
        const string ready="""
            SELECT CASE WHEN EXISTS(SELECT 1 FROM pg_attribute
                WHERE attrelid=to_regclass('dispatch.job') AND attname='id_driver' AND NOT attnotnull AND NOT attisdropped)
                AND to_regclass('dispatch.planned_load') IS NOT NULL
                AND to_regclass('dispatch.driver_otp') IS NOT NULL
                AND EXISTS(SELECT 1 FROM pg_constraint WHERE conrelid=to_regclass('dispatch.driver_device') AND conname='driver_device_platform_check' AND strpos(pg_get_constraintdef(oid),'''web''')>0)
                AND to_regclass('dispatch.driver_assignment_event') IS NOT NULL
                AND to_regclass('dispatch.web_notification') IS NOT NULL
                AND EXISTS(SELECT 1 FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
                    WHERE n.nspname='dispatch' AND p.proname='notify_assignment_changes'
                    AND strpos(p.prosrc,'releaseVersion')>0 AND strpos(p.prosrc,'driver:%')>0)
                AND EXISTS(SELECT 1 FROM pg_trigger WHERE tgrelid=to_regclass('dispatch.job')
                    AND tgname='strata_assignment_notifications' AND NOT tgisinternal AND tgenabled<>'D')
            THEN 1 ELSE 0 END
            """;
        if(await Scalar(cn,tx,ready,ct)==1)return;
        using var resource=typeof(DispatchWorkspaceRepository).Assembly.GetManifestResourceStream("FleetManager.Migrations.dispatch_order_planning.sql")
            ??throw new InvalidOperationException("Order planning upgrade was not packaged with this server.");
        using var reader=new StreamReader(resource);var sql=await reader.ReadToEndAsync(ct);
        try{
            await Execute(cn,tx,"SET LOCAL lock_timeout='5s'",ct);
            await Execute(cn,tx,sql,ct);
            await Execute(cn,tx,"SET LOCAL lock_timeout=DEFAULT",ct);
        }catch(PostgresException e)when(e.SqlState is "42501" or "55P03" or "42P01" or "42703"){
            throw new DispatchSchemaUpgradeRequiredException(e.SqlState=="55P03"
                ?"The database update is waiting for another operation. No order was saved. Retry shortly."
                :"The server database needs the order-planning update. Ask the administrator to run FleetManager/Migrations/dispatch_order_planning.sql after the existing Dispatch migrations. No order was saved.",e);
        }
        await Audit(cn,tx,"schema_upgrade",1,null,new JsonObject{["version"]="order-planning-v1",["automatic"]=true},user,ip,ct);
    }
}
