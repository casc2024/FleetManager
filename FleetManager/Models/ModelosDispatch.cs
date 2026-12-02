namespace FleetManager.Models;

/// <summary>A driver that receives dispatches by SMS (schema "dispatch").</summary>
public class DispatchDriver
{
    public long IdDriver { get; set; }
    public string Name { get; set; } = "";
    public string Phone { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string TimeZone { get; set; } = "America/Chicago";
}

public class DispatchDriverReq
{
    public long? IdDriver { get; set; }
    public string? Name { get; set; }
    public string? Phone { get; set; }
    public bool IsActive { get; set; } = true;
    public string? FirstName { get; set; }
    public string? LastName { get; set; }
    public string? Email { get; set; }
    public string? TimeZone { get; set; }
}

/// <summary>A dispatch order. Includes computed totals and (on detail) its tickets.</summary>
public class DispatchOrder
{
    public long IdOrder { get; set; }
    public string OrderNo { get; set; } = "";
    public long? IdDriver { get; set; }
    public string? DriverName { get; set; }
    public string? DriverPhone { get; set; }
    public string? Truck { get; set; }
    public string? Trailer { get; set; }
    public string? Pickup { get; set; }
    public string? Delivery { get; set; }
    public string? Material { get; set; }
    public string? PickupTime { get; set; }
    public int ScheduledLoads { get; set; }
    /// <summary>ton = freight is Net Tons × rate ; load = flat rate per load.</summary>
    public string RateType { get; set; } = "ton";
    public decimal FreightRate { get; set; }
    public string Status { get; set; } = "Assigned";
    public string? Token { get; set; }
    public string? Instructions { get; set; }
    public DateTime? AcceptedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime? CreatedAt { get; set; }
    public string? CreatedBy { get; set; }

    // computed
    public int LoadsCaptured { get; set; }
    public decimal NetTonsTotal { get; set; }
    public decimal FreightTotal { get; set; }
    public List<DispatchTicket> Tickets { get; set; } = new();
}

public class DispatchTicket
{
    public long IdTicket { get; set; }
    public long IdOrder { get; set; }
    public int? LoadNo { get; set; }
    public string? TicketNumber { get; set; }
    public string? Truck { get; set; }
    public decimal? GrossLb { get; set; }
    public decimal? TareLb { get; set; }
    public decimal? NetLb { get; set; }
    public decimal? NetTons { get; set; }
    public decimal? Rate { get; set; }
    public decimal? Freight { get; set; }
    public string Status { get; set; } = "Captured";
    public bool HasPhoto { get; set; }
    public DateTime? CreatedAt { get; set; }
}

// ---- Request payloads -----------------------------------------------------

public class DispatchOrderReq
{
    public long? IdOrder { get; set; }
    public long IdDriver { get; set; }
    public string? Truck { get; set; }
    public string? Trailer { get; set; }
    public string? Pickup { get; set; }
    public string? Delivery { get; set; }
    public string? Material { get; set; }
    public string? PickupTime { get; set; }
    public int ScheduledLoads { get; set; } = 1;
    public string? RateType { get; set; }        // ton | load
    public decimal FreightRate { get; set; }
    public string? Instructions { get; set; }
}

/// <summary>Capture a scale ticket. From admin (IdOrder) or driver page (Token).</summary>
public class DispatchTicketReq
{
    public long? IdOrder { get; set; }
    public string? Token { get; set; }
    public int? LoadNo { get; set; }
    public string? TicketNumber { get; set; }
    public string? Truck { get; set; }
    public decimal? GrossLb { get; set; }
    public decimal? TareLb { get; set; }
    /// <summary>Optional: use this Net directly instead of Gross − Tare.</summary>
    public decimal? NetLb { get; set; }
    /// <summary>Optional override of the order rate for this load.</summary>
    public decimal? Rate { get; set; }
    public string? PhotoBase64 { get; set; }
    public string? PhotoMime { get; set; }
}

public class DispatchIdReq { public long Id { get; set; } }
public class DispatchTokenReq { public string? Token { get; set; } public string? Action { get; set; } }

/// <summary>Image bytes returned for a ticket photo.</summary>
public record TicketFoto(byte[] Bytes, string Mime);

/// <summary>Reply text to send back for an inbound SMS command.</summary>
public record SmsEntranteResultado(string? Reply, long? IdOrder);
