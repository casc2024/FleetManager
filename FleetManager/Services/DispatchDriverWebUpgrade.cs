using Npgsql;
namespace FleetManager.Services;

public partial class DispatchWorkspaceRepository
{
    // Upgrade the known device-platform constraint without touching other validation or device records.
    static async Task EnsureDriverWebPlatform(NpgsqlConnection cn,NpgsqlTransaction tx,CancellationToken ct)
    {
        var ready=await Scalar(cn,tx,"SELECT count(*) FROM pg_constraint WHERE conrelid=to_regclass('dispatch.driver_device') AND conname='driver_device_platform_check' AND strpos(pg_get_constraintdef(oid),'''web''')>0",ct);
        if(ready>0)return;
        try{
            await Execute(cn,tx,"SET LOCAL lock_timeout='5s'",ct);
            await Execute(cn,tx,"""
                ALTER TABLE dispatch.driver_device DROP CONSTRAINT IF EXISTS driver_device_platform_check;
                ALTER TABLE dispatch.driver_device ADD CONSTRAINT driver_device_platform_check CHECK(platform IN ('android','ios','web'));
                """,ct);
            await Execute(cn,tx,"SET LOCAL lock_timeout=DEFAULT",ct);
        }catch(PostgresException e)when(e.SqlState is "42501" or "55P03" or "42P01"){
            throw new DispatchSchemaUpgradeRequiredException("Browser activation needs a server database update. Ask Dispatch to update the driver-device platforms and retry. This failure does not consume the activation code.",e);
        }
    }
}
