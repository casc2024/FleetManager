using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FleetManager.Models;
using Npgsql;

namespace FleetManager.Services;

public interface IDispatchRepositorio
{
    Task VerificarConexionAsync(CancellationToken ct = default);
    // Drivers
    Task<List<DispatchDriver>> ListarConductoresAsync(bool soloActivos, CancellationToken ct = default);
    Task<Resultado> GuardarConductorAsync(DispatchDriverReq req, string usuario, string? ip, CancellationToken ct = default);
    Task<Resultado> EliminarConductorAsync(long idDriver, string usuario, string? ip, CancellationToken ct = default);
    // Orders
    Task<List<DispatchOrder>> ListarOrdenesAsync(string? status, CancellationToken ct = default);
    Task<DispatchOrder?> ObtenerOrdenAsync(long idOrder, CancellationToken ct = default);
    Task<DispatchOrder?> ObtenerPorTokenAsync(string token, CancellationToken ct = default);
    Task<Resultado> CrearOrdenAsync(DispatchOrderReq req, string usuario, string? ip, CancellationToken ct = default);
    Task<Resultado> CambiarEstadoAsync(long idOrder, string status, string usuario, string? ip, CancellationToken ct = default);
    // Tickets
    Task<Resultado> CapturarTicketAsync(DispatchTicketReq req, string usuario, string? ip, CancellationToken ct = default);
    Task<Resultado> RevisarTicketAsync(long idTicket, string status, string usuario, string? ip, CancellationToken ct = default);
    Task<TicketFoto?> ObtenerFotoTicketAsync(long idTicket, CancellationToken ct = default);
    // SMS
    Task RegistrarSmsAsync(long? idOrder, string direction, string? phone, string? body, string? sid, string? status, CancellationToken ct = default);
    Task<SmsEntranteResultado> ProcesarSmsEntranteAsync(string? fromPhone, string? body, string baseUrl, CancellationToken ct = default);
}

/// <summary>
/// Npgsql access to the NEW "dispatch" schema only. Never reads or writes
/// fleet / seguridad / mezcladoras / materialiq. Every mutation is logged to
/// dispatch.change_log with the signed-in user (or "driver"/"sms") and IP.
/// </summary>
public class DispatchRepositorioPostgres : IDispatchRepositorio
{
    private readonly string _cadena;
    private readonly DispatchTenantScope? _tenant;
    private readonly ILogger<DispatchRepositorioPostgres> _log;

    public DispatchRepositorioPostgres(IConfiguration config, ILogger<DispatchRepositorioPostgres> log,DispatchTenantScope? tenant=null)
    {
        _tenant=tenant;
        _cadena = FlotaRepositorioPostgres.ConstruirCadenaConexion(config);
        _log = log;
    }

    private static readonly Regex ReText = new(@"^[\p{L}0-9 .,'&()/#\-:+]{1,160}$", RegexOptions.Compiled);
    private static readonly Regex RePhone = new(@"^[0-9 +()\-]{7,20}$", RegexOptions.Compiled);
    private const decimal MaxLb = 500_000m, MaxRate = 1_000_000m;

    private async Task<NpgsqlConnection> AbrirAsync(CancellationToken ct,string? kind=null,string? secret=null)
    {
        var cn = new NpgsqlConnection(_cadena);
        await cn.OpenAsync(ct);
        try{if(_tenant!=null)await _tenant.Apply(cn,ct,kind,secret);return cn;}catch{await cn.DisposeAsync();throw;}
    }

    public async Task VerificarConexionAsync(CancellationToken ct = default)
    {
        await using var cn = await AbrirAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM dispatch.dispatch_order", cn);
        var n = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        _log.LogInformation("Dispatch module connected. Orders: {n}", n);
    }

    private static async Task LogAsync(NpgsqlConnection cn, NpgsqlTransaction tx, string entity, long? entityId,
        string action, string? detail, string usuario, string? ip, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(@"
            INSERT INTO dispatch.change_log (entity, entity_id, action, detail, username, ip)
            VALUES (@e, @id, @a, @d, @u, @ip)", cn, tx);
        cmd.Parameters.AddWithValue("e", entity);
        cmd.Parameters.AddWithValue("id", (object?)entityId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("a", action);
        cmd.Parameters.AddWithValue("d", (object?)detail ?? DBNull.Value);
        cmd.Parameters.AddWithValue("u", usuario);
        cmd.Parameters.AddWithValue("ip", (object?)ip ?? DBNull.Value);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string NuevoToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(18);
        return Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');
    }

    // ================================================================
    // Drivers
    // ================================================================
    public async Task<List<DispatchDriver>> ListarConductoresAsync(bool soloActivos, CancellationToken ct = default)
    {
        var lista = new List<DispatchDriver>();
        await using var cn = await AbrirAsync(ct);
        var sql = "SELECT id_driver, name, phone, is_active, profile FROM dispatch.driver"
                + (soloActivos ? " WHERE is_active" : "") + " ORDER BY lower(name)";
        await using var cmd = new NpgsqlCommand(sql, cn);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
            lista.Add(new DispatchDriver
            {
                IdDriver = rd.GetInt64(0), Name = rd.GetString(1),
                Phone = rd.GetString(2), IsActive = rd.GetBoolean(3),
                FirstName = System.Text.Json.Nodes.JsonNode.Parse(rd.GetString(4))?["firstName"]?.ToString(),
                LastName = System.Text.Json.Nodes.JsonNode.Parse(rd.GetString(4))?["lastName"]?.ToString(),
                Email = System.Text.Json.Nodes.JsonNode.Parse(rd.GetString(4))?["email"]?.ToString(),
                TimeZone = System.Text.Json.Nodes.JsonNode.Parse(rd.GetString(4))?["timeZone"]?.ToString()??"America/Chicago"
            });
        return lista;
    }

    public async Task<Resultado> GuardarConductorAsync(DispatchDriverReq req, string usuario, string? ip, CancellationToken ct = default)
    {
        var first=req.FirstName?.Trim();var last=req.LastName?.Trim();
        if(first!=null||last!=null){
            if(string.IsNullOrWhiteSpace(first)||string.IsNullOrWhiteSpace(last)||first.Length>60||last.Length>60||!System.Text.RegularExpressions.Regex.IsMatch(first,@"^[\p{L}\p{M}][\p{L}\p{M} .'-]*$")||!System.Text.RegularExpressions.Regex.IsMatch(last,@"^[\p{L}\p{M}][\p{L}\p{M} .'-]*$"))return Resultado.Mal("Enter valid first and last names (maximum 60 characters each).");
        }
        var email=req.Email?.Trim();if(!string.IsNullOrEmpty(email)&&(email.Length>254||!System.Net.Mail.MailAddress.TryCreate(email,out var parsed)||!string.Equals(parsed.Address,email,StringComparison.OrdinalIgnoreCase)))return Resultado.Mal("Enter a valid email address.");
        var zone=req.TimeZone?.Trim();if(zone!=null&&!new[]{"America/Chicago","America/New_York","America/Denver","America/Los_Angeles"}.Contains(zone))return Resultado.Mal("Select a supported US time zone.");
        var name = first!=null&&last!=null?first+" "+last:(req.Name ?? "").Trim();
        var phoneRaw = (req.Phone ?? "").Trim();
        if (name.Length is < 2 or > 120) return Resultado.Mal("Enter the driver's name (2 to 120 characters).");
        if (!RePhone.IsMatch(phoneRaw)) return Resultado.Mal("Enter a valid phone number.");
        var digits = new string(phoneRaw.Where(char.IsDigit).ToArray());
        var phone = digits.Length == 10 ? "+1" + digits
                  : digits.Length == 11 && digits[0] == '1' ? "+" + digits
                  : null;
        if (phone == null) return Resultado.Mal("Enter a valid US phone number (10 digits).");

        await using var cn = await AbrirAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);

        await using(var gate=new NpgsqlCommand("SELECT pg_advisory_xact_lock(450027)",cn,tx))await gate.ExecuteNonQueryAsync(ct);
        System.Text.Json.Nodes.JsonObject? before=null;
        if(req.IdDriver is >0){await using var lookup=new NpgsqlCommand("SELECT jsonb_build_object('name',name,'phone',phone,'isActive',is_active,'profile',profile)::text FROM dispatch.driver WHERE id_driver=@id FOR UPDATE",cn,tx);lookup.Parameters.AddWithValue("id",req.IdDriver.Value);var stored=await lookup.ExecuteScalarAsync(ct);if(stored is not string json)return Resultado.Mal("Driver not found.");before=System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();}
        var profile=before?["profile"]?.DeepClone()?.AsObject()??new System.Text.Json.Nodes.JsonObject();
        if(profile["directoryUserId"]!=null)return Resultado.Mal("This driver is managed in Settings / Users. Update its individual user and equipment there.");
        if(first!=null){profile["firstName"]=first;profile["lastName"]=last;}else if(req.Name!=null&&before?["name"]?.ToString()!=name){profile.Remove("firstName");profile.Remove("lastName");}
        if(req.Email!=null)profile["email"]=email??"";
        if(zone!=null)profile["timeZone"]=zone;
        if(profile["timeZone"]==null)profile["timeZone"]="America/Chicago";
        profile["role"]="Payroll Driver";
        // unique phone
        await using (var chk = new NpgsqlCommand(
            "SELECT 1 FROM dispatch.driver WHERE phone = @p AND (@id::bigint IS NULL OR id_driver <> @id)", cn, tx))
        {
            chk.Parameters.AddWithValue("p", phone);
            chk.Parameters.AddWithValue("id", (object?)req.IdDriver ?? DBNull.Value);
            if (await chk.ExecuteScalarAsync(ct) != null) return Resultado.Mal("A driver with that phone already exists.");
        }

        long id;
        if (req.IdDriver is > 0)
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE dispatch.driver SET name=@n, phone=@p, is_active=@a, profile=@profile::jsonb WHERE id_driver=@id", cn, tx);
            cmd.Parameters.AddWithValue("n", name);
            cmd.Parameters.AddWithValue("p", phone);
            cmd.Parameters.AddWithValue("a", req.IsActive);
            cmd.Parameters.AddWithValue("profile",profile.ToJsonString());
            cmd.Parameters.AddWithValue("id", req.IdDriver.Value);
            if (await cmd.ExecuteNonQueryAsync(ct) == 0) return Resultado.Mal("Driver not found.");
            id = req.IdDriver.Value;
            await LogAsync(cn, tx, "driver", id, "update", name, usuario, ip, ct);
        }
        else
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO dispatch.driver (name, phone, created_by,is_active,profile) VALUES (@n, @p, @u,@a,@profile::jsonb) RETURNING id_driver", cn, tx);
            cmd.Parameters.AddWithValue("n", name);
            cmd.Parameters.AddWithValue("p", phone);
            cmd.Parameters.AddWithValue("u", usuario);
            cmd.Parameters.AddWithValue("a",req.IsActive);
            cmd.Parameters.AddWithValue("profile",profile.ToJsonString());
            id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
            await LogAsync(cn, tx, "driver", id, "create", name, usuario, ip, ct);
        }
        var after=new System.Text.Json.Nodes.JsonObject{["name"]=name,["phone"]=phone,["isActive"]=req.IsActive,["profile"]=profile.DeepClone()};
        await LogAsync(cn,tx,"driver_profile",id,before==null?"create":"update",new System.Text.Json.Nodes.JsonObject{["before"]=before,["after"]=after}.ToJsonString(),usuario,ip,ct);
        await tx.CommitAsync(ct);
        return Resultado.Bien("Driver saved.", new { idDriver = id });
    }

    public async Task<Resultado> EliminarConductorAsync(long idDriver, string usuario, string? ip, CancellationToken ct = default)
    {
        if (idDriver <= 0) return Resultado.Mal("Driver not specified.");
        await using var cn = await AbrirAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        await using(var guard=new NpgsqlCommand("SELECT pg_advisory_xact_lock(450027); SELECT count(*) FROM dispatch.job j JOIN dispatch.dispatch_order o ON o.id_order=j.id_order WHERE j.id_driver=@id AND j.data->>'status' NOT IN ('Completed','Cancelled','Declined','Ended') AND o.status NOT IN ('Completed','Cancelled')",cn,tx)){guard.Parameters.AddWithValue("id",idDriver);await using var reader=await guard.ExecuteReaderAsync(ct);await reader.NextResultAsync(ct);if(await reader.ReadAsync(ct)&&reader.GetInt64(0)>0)return Resultado.Mal("Resolve active dispatch assignments before deactivating this driver.");}
        await using var cmd = new NpgsqlCommand(
            "UPDATE dispatch.driver SET is_active=FALSE WHERE id_driver=@id AND is_active", cn, tx);
        cmd.Parameters.AddWithValue("id", idDriver);
        var n = await cmd.ExecuteNonQueryAsync(ct);
        if (n > 0) await LogAsync(cn, tx, "driver", idDriver, "deactivate", null, usuario, ip, ct);
        await using(var closeLinks=new NpgsqlCommand("UPDATE dispatch.driver_equipment_assignment SET end_at=clock_timestamp() WHERE driver_id=@id AND end_at IS NULL",cn,tx)){closeLinks.Parameters.AddWithValue("id",idDriver);await closeLinks.ExecuteNonQueryAsync(ct);}
        await tx.CommitAsync(ct);
        return n > 0 ? Resultado.Bien("Driver removed.") : Resultado.Mal("Driver not found.");
    }

    // ================================================================
    // Orders
    // ================================================================
    private const string SelOrder = @"
        SELECT o.id_order, o.order_no, o.id_driver, d.name, d.phone, o.truck, o.trailer,
               o.pickup, o.delivery, o.material, o.pickup_time, o.scheduled_loads,
               o.rate_type, o.freight_rate, o.status, o.token, o.instructions,
               o.accepted_at, o.completed_at, o.created_at, o.created_by,
               COALESCE(t.cnt,0), COALESCE(t.tons,0), COALESCE(t.freight,0)
        FROM dispatch.dispatch_order o
        LEFT JOIN dispatch.driver d ON d.id_driver = o.id_driver
        LEFT JOIN (SELECT id_order, count(*) cnt, sum(net_tons) tons, sum(freight) freight
                   FROM dispatch.ticket WHERE status NOT IN ('Rejected','Voided') GROUP BY id_order) t
               ON t.id_order = o.id_order";

    private static DispatchOrder LeerOrden(NpgsqlDataReader rd) => new()
    {
        IdOrder = rd.GetInt64(0),
        OrderNo = rd.IsDBNull(1) ? "" : rd.GetString(1),
        IdDriver = rd.IsDBNull(2) ? null : rd.GetInt64(2),
        DriverName = rd.IsDBNull(3) ? null : rd.GetString(3),
        DriverPhone = rd.IsDBNull(4) ? null : rd.GetString(4),
        Truck = rd.IsDBNull(5) ? null : rd.GetString(5),
        Trailer = rd.IsDBNull(6) ? null : rd.GetString(6),
        Pickup = rd.IsDBNull(7) ? null : rd.GetString(7),
        Delivery = rd.IsDBNull(8) ? null : rd.GetString(8),
        Material = rd.IsDBNull(9) ? null : rd.GetString(9),
        PickupTime = rd.IsDBNull(10) ? null : rd.GetString(10),
        ScheduledLoads = rd.GetInt32(11),
        RateType = rd.GetString(12),
        FreightRate = rd.GetDecimal(13),
        Status = rd.GetString(14),
        Token = rd.IsDBNull(15) ? null : rd.GetString(15),
        Instructions = rd.IsDBNull(16) ? null : rd.GetString(16),
        AcceptedAt = rd.IsDBNull(17) ? null : rd.GetDateTime(17),
        CompletedAt = rd.IsDBNull(18) ? null : rd.GetDateTime(18),
        CreatedAt = rd.IsDBNull(19) ? null : rd.GetDateTime(19),
        CreatedBy = rd.IsDBNull(20) ? null : rd.GetString(20),
        LoadsCaptured = (int)rd.GetInt64(21),
        NetTonsTotal = rd.GetDecimal(22),
        FreightTotal = rd.GetDecimal(23)
    };

    public async Task<List<DispatchOrder>> ListarOrdenesAsync(string? status, CancellationToken ct = default)
    {
        var lista = new List<DispatchOrder>();
        await using var cn = await AbrirAsync(ct);
        var sql = SelOrder + (string.IsNullOrWhiteSpace(status) ? "" : " WHERE o.status = @s")
                + " ORDER BY o.id_order DESC";
        await using var cmd = new NpgsqlCommand(sql, cn);
        if (!string.IsNullOrWhiteSpace(status)) cmd.Parameters.AddWithValue("s", status);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct)) lista.Add(LeerOrden((NpgsqlDataReader)rd));
        return lista;
    }

    public async Task<DispatchOrder?> ObtenerOrdenAsync(long idOrder, CancellationToken ct = default)
    {
        await using var cn = await AbrirAsync(ct);
        DispatchOrder? orden = null;
        await using (var cmd = new NpgsqlCommand(SelOrder + " WHERE o.id_order = @id", cn))
        {
            cmd.Parameters.AddWithValue("id", idOrder);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct)) orden = LeerOrden((NpgsqlDataReader)rd);
        }
        if (orden != null) orden.Tickets = await LeerTicketsAsync(cn, idOrder, ct);
        return orden;
    }

    public async Task<DispatchOrder?> ObtenerPorTokenAsync(string token, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        await using var cn = await AbrirAsync(ct);
        DispatchOrder? orden = null;
        await using (var cmd = new NpgsqlCommand(SelOrder + " WHERE o.token = @t", cn))
        {
            cmd.Parameters.AddWithValue("t", token);
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct)) orden = LeerOrden((NpgsqlDataReader)rd);
        }
        if (orden != null) orden.Tickets = await LeerTicketsAsync(cn, orden.IdOrder, ct);
        return orden;
    }

    private static async Task<List<DispatchTicket>> LeerTicketsAsync(NpgsqlConnection cn, long idOrder, CancellationToken ct)
    {
        var lista = new List<DispatchTicket>();
        await using var cmd = new NpgsqlCommand(@"
            SELECT id_ticket, id_order, load_no, ticket_number, truck, gross_lb, tare_lb,
                   net_lb, net_tons, rate, freight, status, (photo IS NOT NULL), created_at
            FROM dispatch.ticket WHERE id_order = @id ORDER BY load_no NULLS LAST, id_ticket", cn);
        cmd.Parameters.AddWithValue("id", idOrder);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        while (await rd.ReadAsync(ct))
            lista.Add(new DispatchTicket
            {
                IdTicket = rd.GetInt64(0), IdOrder = rd.GetInt64(1),
                LoadNo = rd.IsDBNull(2) ? null : rd.GetInt32(2),
                TicketNumber = rd.IsDBNull(3) ? null : rd.GetString(3),
                Truck = rd.IsDBNull(4) ? null : rd.GetString(4),
                GrossLb = rd.IsDBNull(5) ? null : rd.GetDecimal(5),
                TareLb = rd.IsDBNull(6) ? null : rd.GetDecimal(6),
                NetLb = rd.IsDBNull(7) ? null : rd.GetDecimal(7),
                NetTons = rd.IsDBNull(8) ? null : rd.GetDecimal(8),
                Rate = rd.IsDBNull(9) ? null : rd.GetDecimal(9),
                Freight = rd.IsDBNull(10) ? null : rd.GetDecimal(10),
                Status = rd.GetString(11),
                HasPhoto = rd.GetBoolean(12),
                CreatedAt = rd.IsDBNull(13) ? null : rd.GetDateTime(13)
            });
        return lista;
    }

    public async Task<Resultado> CrearOrdenAsync(DispatchOrderReq req, string usuario, string? ip, CancellationToken ct = default)
    {
        if (req.IdDriver <= 0) return Resultado.Mal("Select a driver.");
        var rateType = req.RateType == "load" ? "load" : "ton";
        if (req.ScheduledLoads is < 1 or > 999) return Resultado.Mal("Scheduled loads must be between 1 and 999.");
        if (req.FreightRate < 0 || req.FreightRate > MaxRate) return Resultado.Mal("Enter a valid freight rate.");
        foreach (var (v, lbl) in new[] { (req.Pickup, "pickup"), (req.Delivery, "delivery"), (req.Material, "material") })
            if (!string.IsNullOrWhiteSpace(v) && !ReText.IsMatch(v!.Trim()))
                return Resultado.Mal($"The {lbl} contains invalid characters.");

        await using var cn = await AbrirAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);

        var fleet=await DispatchWorkspaceRepository.LegacyFleetAssignment(cn,tx,req.IdDriver,req.Truck,req.Trailer,req.PickupTime,ct);if(fleet.Error!=null)return Resultado.Mal(fleet.Error);req.Truck=fleet.Data["truck"]?.ToString();
        string? phone = null, driverName = null;
        await using (var dcmd = new NpgsqlCommand("SELECT name, phone FROM dispatch.driver WHERE id_driver=@id AND is_active", cn, tx))
        {
            dcmd.Parameters.AddWithValue("id", req.IdDriver);
            await using var drd = await dcmd.ExecuteReaderAsync(ct);
            if (await drd.ReadAsync(ct)) { driverName = drd.GetString(0); phone = drd.GetString(1); }
        }
        if (phone == null) return Resultado.Mal("Driver not found or inactive.");

        var token = NuevoToken();
        long id;
        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO dispatch.dispatch_order
                (id_driver, truck, trailer, pickup, delivery, material, pickup_time,
                 scheduled_loads, rate_type, freight_rate, status, token, instructions, created_by)
            VALUES (@d, @tk, @tr, @pu, @de, @ma, @pt, @sl, @rt, @fr, 'Assigned', @tok, @ins, @u)
            RETURNING id_order", cn, tx))
        {
            cmd.Parameters.AddWithValue("d", req.IdDriver);
            cmd.Parameters.AddWithValue("tk", (object?)Limpiar(req.Truck) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("tr", (object?)Limpiar(req.Trailer) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pu", (object?)Limpiar(req.Pickup) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("de", (object?)Limpiar(req.Delivery) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ma", (object?)Limpiar(req.Material) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pt", (object?)Limpiar(req.PickupTime) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("sl", req.ScheduledLoads);
            cmd.Parameters.AddWithValue("rt", rateType);
            cmd.Parameters.AddWithValue("fr", req.FreightRate);
            cmd.Parameters.AddWithValue("tok", token);
            cmd.Parameters.AddWithValue("ins", (object?)Limpiar(req.Instructions) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("u", usuario);
            id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }
        var orderNo = "DSP-" + id.ToString("D6");
        await using (var up = new NpgsqlCommand("UPDATE dispatch.dispatch_order SET order_no=@no WHERE id_order=@id", cn, tx))
        {
            up.Parameters.AddWithValue("no", orderNo);
            up.Parameters.AddWithValue("id", id);
            await up.ExecuteNonQueryAsync(ct);
        }
        await LogAsync(cn, tx, "order", id, "create", orderNo, usuario, ip, ct);
        await using(var snapshot=new NpgsqlCommand("UPDATE dispatch.dispatch_order SET workspace_data=workspace_data||@d::jsonb WHERE id_order=@id; UPDATE dispatch.job SET data=data||@d::jsonb WHERE id_order=@id",cn,tx)){snapshot.Parameters.AddWithValue("d",fleet.Data.ToJsonString());snapshot.Parameters.AddWithValue("id",id);await snapshot.ExecuteNonQueryAsync(ct);}
        var linkedJobs=new List<long>();await using(var links=new NpgsqlCommand("SELECT id_job FROM dispatch.job WHERE id_order=@id",cn,tx)){links.Parameters.AddWithValue("id",id);await using var reader=await links.ExecuteReaderAsync(ct);while(await reader.ReadAsync(ct))linkedJobs.Add(reader.GetInt64(0));}foreach(var job in linkedJobs)await DispatchWorkspaceRepository.SyncFleetDispatch(cn,tx,job,fleet.Data,ct);
        await tx.CommitAsync(ct);

        return Resultado.Bien("Dispatch order created.",
            new { idOrder = id, orderNo, token, driverPhone = phone, driverName });
    }

    public async Task<Resultado> CambiarEstadoAsync(long idOrder, string status, string usuario, string? ip, CancellationToken ct = default)
    {
        var permitido = new[] { "Assigned", "Accepted", "In progress", "Completed", "Cancelled" };
        if (!permitido.Contains(status)) return Resultado.Mal("Invalid status.");

        await using var cn = await AbrirAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        var sets = "status=@s";
        if (status == "Accepted") sets += ", accepted_at=COALESCE(accepted_at, now())";
        if (status == "Completed") sets += ", completed_at=now()";
        await using var cmd = new NpgsqlCommand(
            $"UPDATE dispatch.dispatch_order SET {sets}, updated_at=now(), updated_by=@u WHERE id_order=@id", cn, tx);
        cmd.Parameters.AddWithValue("s", status);
        cmd.Parameters.AddWithValue("u", usuario);
        cmd.Parameters.AddWithValue("id", idOrder);
        var n = await cmd.ExecuteNonQueryAsync(ct);
        if (n > 0) await LogAsync(cn, tx, "order", idOrder, "status", status, usuario, ip, ct);
        await tx.CommitAsync(ct);
        return n > 0 ? Resultado.Bien($"Status changed to {status}.") : Resultado.Mal("Order not found.");
    }

    // ================================================================
    // Tickets
    // ================================================================
    public async Task<Resultado> CapturarTicketAsync(DispatchTicketReq req, string usuario, string? ip, CancellationToken ct = default)
    {
        await using var cn = await AbrirAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        await using(var gate=new NpgsqlCommand("SELECT pg_advisory_xact_lock(450027)",cn,tx))await gate.ExecuteNonQueryAsync(ct);

        // Resolve the order by id (admin) or token (driver).
        long idOrder; string rateType, status; decimal orderRate;
        var where = req.IdOrder is > 0 ? "id_order=@k" : "token=@k";
        object key = req.IdOrder is > 0 ? req.IdOrder.Value : (object)(req.Token ?? "");
        await using (var ocmd = new NpgsqlCommand(
            $"SELECT id_order, rate_type, freight_rate, status FROM dispatch.dispatch_order WHERE {where}", cn, tx))
        {
            ocmd.Parameters.AddWithValue("k", key);
            await using var ord = await ocmd.ExecuteReaderAsync(ct);
            if (!await ord.ReadAsync(ct)) return Resultado.Mal("Dispatch order not found.");
            idOrder = ord.GetInt64(0); rateType = ord.GetString(1); orderRate = ord.GetDecimal(2); status = ord.GetString(3);
        }
        if (status == "Cancelled") return Resultado.Mal("This dispatch has been cancelled.");

        // Weights
        decimal? net = req.NetLb;
        if (net == null && req.GrossLb != null && req.TareLb != null) net = req.GrossLb - req.TareLb;
        if (net != null && (net <= 0 || net > MaxLb)) return Resultado.Mal("Net weight is out of range.");
        if (req.GrossLb != null && (req.GrossLb < 0 || req.GrossLb > MaxLb)) return Resultado.Mal("Gross weight is out of range.");
        if (req.TareLb != null && (req.TareLb < 0 || req.TareLb > MaxLb)) return Resultado.Mal("Tare weight is out of range.");

        decimal? netTons = net != null ? Math.Round(net.Value / 2000m, 3) : null;
        var rate = req.Rate is >= 0 and <= MaxRate ? req.Rate.Value : orderRate;
        decimal? freight = rateType == "load" ? Math.Round(rate, 2)
                         : netTons != null ? Math.Round(netTons.Value * rate, 2) : (decimal?)null;

        if (req.TicketNumber != null && req.TicketNumber.Length > 40) return Resultado.Mal("Ticket number is too long.");

        // Photo (optional, base64, <= ~8 MB)
        byte[]? photo = null; string? mime = null;
        if (!string.IsNullOrWhiteSpace(req.PhotoBase64))
        {
            var b64 = req.PhotoBase64;
            var comma = b64.IndexOf(',');
            if (b64.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && comma > 0)
            {
                var head = b64[..comma];
                var semi = head.IndexOf(';'); var colon = head.IndexOf(':');
                if (colon >= 0 && semi > colon) mime = head[(colon + 1)..semi];
                b64 = b64[(comma + 1)..];
            }
            try { photo = Convert.FromBase64String(b64); } catch { return Resultado.Mal("The photo could not be read."); }
            if (photo.Length > 8_000_000) return Resultado.Mal("The photo is too large (max 8 MB).");
            mime ??= req.PhotoMime ?? "image/jpeg";
        }

        // Next load number if not supplied
        int loadNo = req.LoadNo ?? 0;
        if (loadNo <= 0)
        {
            await using var lc = new NpgsqlCommand("SELECT COALESCE(max(load_no),0)+1 FROM dispatch.ticket WHERE id_order=@id", cn, tx);
            lc.Parameters.AddWithValue("id", idOrder);
            loadNo = Convert.ToInt32(await lc.ExecuteScalarAsync(ct));
        }

        long id;
        await using (var cmd = new NpgsqlCommand(@"
            INSERT INTO dispatch.ticket
                (id_order, load_no, ticket_number, truck, gross_lb, tare_lb, net_lb, net_tons, rate, freight, status, photo, photo_mime, created_by)
            VALUES (@o, @ln, @tn, @tk, @g, @t, @n, @nt, @r, @f, 'Captured', @ph, @pm, @u)
            RETURNING id_ticket", cn, tx))
        {
            cmd.Parameters.AddWithValue("o", idOrder);
            cmd.Parameters.AddWithValue("ln", loadNo);
            cmd.Parameters.AddWithValue("tn", (object?)Limpiar(req.TicketNumber) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("tk", (object?)Limpiar(req.Truck) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("g", (object?)req.GrossLb ?? DBNull.Value);
            cmd.Parameters.AddWithValue("t", (object?)req.TareLb ?? DBNull.Value);
            cmd.Parameters.AddWithValue("n", (object?)net ?? DBNull.Value);
            cmd.Parameters.AddWithValue("nt", (object?)netTons ?? DBNull.Value);
            cmd.Parameters.AddWithValue("r", rate);
            cmd.Parameters.AddWithValue("f", (object?)freight ?? DBNull.Value);
            cmd.Parameters.AddWithValue("ph", (object?)photo ?? DBNull.Value);
            cmd.Parameters.AddWithValue("pm", (object?)mime ?? DBNull.Value);
            cmd.Parameters.AddWithValue("u", usuario);
            id = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
        }

        // Capturing a ticket moves an accepted order into "In progress".
        await using (var up = new NpgsqlCommand(
            "UPDATE dispatch.dispatch_order SET status='In progress', updated_at=now(), updated_by=@u WHERE id_order=@id AND status IN ('Assigned','Accepted')", cn, tx))
        {
            up.Parameters.AddWithValue("u", usuario);
            up.Parameters.AddWithValue("id", idOrder);
            await up.ExecuteNonQueryAsync(ct);
        }
        await LogAsync(cn, tx, "ticket", id, "capture", $"load {loadNo}", usuario, ip, ct);
        await DispatchWorkspaceRepository.InvalidateLegacyTicket(cn,tx,id,usuario,ip,ct);
        await tx.CommitAsync(ct);
        return Resultado.Bien("Ticket captured.", new { idTicket = id, loadNo, netTons, freight });
    }

    public async Task<Resultado> RevisarTicketAsync(long idTicket, string status, string usuario, string? ip, CancellationToken ct = default)
    {
        if (status is not ("Approved" or "Rejected" or "Captured")) return Resultado.Mal("Invalid status.");
        if(status=="Approved")return Resultado.Mal("Open Dispatch ticket review and verify the original image before approval.");
        await using var cn = await AbrirAsync(ct);
        await using var tx = await cn.BeginTransactionAsync(ct);
        await using(var gate=new NpgsqlCommand("SELECT pg_advisory_xact_lock(450027)",cn,tx))await gate.ExecuteNonQueryAsync(ct);
        await using var cmd = new NpgsqlCommand("UPDATE dispatch.ticket SET status=@s WHERE id_ticket=@id AND status<>'Voided'", cn, tx);
        cmd.Parameters.AddWithValue("s", status);
        cmd.Parameters.AddWithValue("id", idTicket);
        var n = await cmd.ExecuteNonQueryAsync(ct);
        if (n > 0) await LogAsync(cn, tx, "ticket", idTicket, "review", status, usuario, ip, ct);
        if (n > 0) await DispatchWorkspaceRepository.InvalidateLegacyTicket(cn,tx,idTicket,usuario,ip,ct);
        await tx.CommitAsync(ct);
        return n > 0 ? Resultado.Bien($"Ticket {status.ToLower()}.") : Resultado.Mal("Ticket not found.");
    }

    public async Task<TicketFoto?> ObtenerFotoTicketAsync(long idTicket, CancellationToken ct = default)
    {
        await using var cn = await AbrirAsync(ct);
        await using var cmd = new NpgsqlCommand("SELECT photo, photo_mime FROM dispatch.ticket WHERE id_ticket=@id", cn);
        cmd.Parameters.AddWithValue("id", idTicket);
        await using var rd = await cmd.ExecuteReaderAsync(ct);
        if (!await rd.ReadAsync(ct) || rd.IsDBNull(0)) return null;
        var bytes = (byte[])rd[0];
        var mime = rd.IsDBNull(1) ? "image/jpeg" : rd.GetString(1);
        return new TicketFoto(bytes, mime);
    }

    // ================================================================
    // SMS
    // ================================================================
    public async Task RegistrarSmsAsync(long? idOrder, string direction, string? phone, string? body, string? sid, string? status, CancellationToken ct = default)
    {
        try
        {
            await using var cn = await AbrirAsync(ct);
            await using var cmd = new NpgsqlCommand(@"
                INSERT INTO dispatch.sms_log (id_order, direction, phone, body, provider_sid, status)
                VALUES (@o, @d, @p, @b, @s, @st)", cn);
            cmd.Parameters.AddWithValue("o", (object?)idOrder ?? DBNull.Value);
            cmd.Parameters.AddWithValue("d", direction);
            cmd.Parameters.AddWithValue("p", (object?)phone ?? DBNull.Value);
            cmd.Parameters.AddWithValue("b", (object?)body ?? DBNull.Value);
            cmd.Parameters.AddWithValue("s", (object?)sid ?? DBNull.Value);
            cmd.Parameters.AddWithValue("st", (object?)status ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not log SMS"); }
    }

    public async Task<SmsEntranteResultado> ProcesarSmsEntranteAsync(string? fromPhone, string? body, string baseUrl, CancellationToken ct = default)
    {
        var digits = new string((fromPhone ?? "").Where(char.IsDigit).ToArray());
        var phone = digits.Length == 10 ? "+1" + digits : digits.Length == 11 && digits[0] == '1' ? "+" + digits : fromPhone;
        var text = (body ?? "").Trim();
        var cmdWord = text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.ToUpperInvariant() ?? "";

        await using var cn = await AbrirAsync(ct,"phone",phone??"");

        // Find the driver's most recent open order.
        long? idOrder = null; string? orderNo = null, token = null, status = null;
        await using (var cmd = new NpgsqlCommand(@"
            SELECT o.id_order, o.order_no, o.token, o.status
            FROM dispatch.dispatch_order o JOIN dispatch.driver d ON d.id_driver = o.id_driver
            WHERE d.phone = @p AND o.status NOT IN ('Completed','Cancelled')
            ORDER BY o.id_order DESC LIMIT 1", cn))
        {
            cmd.Parameters.AddWithValue("p", phone ?? "");
            await using var rd = await cmd.ExecuteReaderAsync(ct);
            if (await rd.ReadAsync(ct))
            { idOrder = rd.GetInt64(0); orderNo = rd.GetString(1); token = rd.IsDBNull(2) ? null : rd.GetString(2); status = rd.GetString(3); }
        }

        string link = token != null ? $"{baseUrl.TrimEnd('/')}/d/{token}" : baseUrl;

        if (idOrder == null)
            return new("No active dispatch is assigned to this number. Please contact dispatch.", null);

        string reply;
        switch (cmdWord)
        {
            case "YES" or "Y" or "ACCEPT" or "OK":
                await CambiarEstadoAsync(idOrder.Value, "Accepted", "driver(sms)", null, ct);
                reply = $"Dispatch {orderNo} accepted. Open {link} to take ticket photos and complete delivery.";
                break;
            case "DONE" or "COMPLETE" or "COMPLETED" or "FINISH" or "FINISHED":
                await CambiarEstadoAsync(idOrder.Value, "Completed", "driver(sms)", null, ct);
                reply = $"Dispatch {orderNo} marked complete. Thank you.";
                break;
            case "STATUS" or "INFO":
                reply = $"Dispatch {orderNo}: status {status}. Open {link} for details.";
                break;
            case "HELP":
                reply = "Reply YES to accept, DONE when finished, STATUS for details. Link: " + link;
                break;
            default:
                reply = $"Dispatch {orderNo}. Reply YES to accept, DONE when finished, or STATUS. Link: {link}";
                break;
        }
        return new(reply, idOrder);
    }

    private static string? Limpiar(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
