using System.Globalization;
using System.Text.Json.Nodes;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;

public sealed class DispatchTicketReportFilter
{
    public string? From { get; set; }
    public string? To { get; set; }
    public long? ProjectId { get; set; }
    public long? DriverId { get; set; }
    public string? Status { get; set; }
    public string? Search { get; set; }
    public string RateSide { get; set; } = "customer";
    public string? Validate()
    {
        bool Date(string? v)=>v==null||DateOnly.TryParseExact(v,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _);
        if(!Date(From)||!Date(To)||From!=null&&To!=null&&string.CompareOrdinal(From,To)>0)return "Enter a valid date range (From must not exceed To).";
        if(ProjectId is <=0||DriverId is <=0)return "Select a valid project or driver.";
        if(Status!=null&&Status!="Approved")return "This report includes approved tickets only.";
        if(RateSide!="customer")return "This report uses the customer freight rate.";
        if(Search?.Length>200)return "Search is limited to 200 characters.";
        return null;
    }
}

public static class DispatchTicketReport
{
    public static readonly string[] Headers=["Project","Ticket Number","Date","Order","Driver","Status","Supplier","Material","Pickup","Drop Off","Quantity","Unit","Carrier","Truck #","Material Per Ton","Trans Per Ton","Trans per Trip","Requested","Approved"];
    public static readonly string[] Fields=["project","ticketNumber","date","order","driver","status","supplier","material","pickup","dropoff","quantity","unit","carrier","truck","materialPerTon","transPerTon","transPerTrip","requested","approved"];
    public static JsonArray Build(JsonObject state,DispatchTicketReportFilter filter,string company)
    {
        if(filter.Validate() is {} error)throw new ArgumentException(error);
        Dictionary<long,JsonObject> Index(string key)=>state[key]!.AsArray().OfType<JsonObject>().ToDictionary(x=>(long)(Number(x,"id")??0));
        var projects=Index("projects");var orders=Index("orders");var jobs=Index("jobs");var rows=new List<JsonObject>();
        string First(string key,params JsonObject[] sources)=>sources.Select(s=>Text(s,key)).FirstOrDefault(s=>!string.IsNullOrWhiteSpace(s))??"";
        var zone=TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()?"Central Standard Time":"America/Chicago");
        foreach(var ticket in state["tickets"]!.AsArray().OfType<JsonObject>()){
            if(Text(ticket,"status")!="Approved")continue;
            if(!orders.TryGetValue((long)(Number(ticket,"orderId")??0),out var order))continue;
            projects.TryGetValue((long)(Number(order,"projectId")??0),out var project);project??=new();
            jobs.TryGetValue((long)(Number(ticket,"jobId")??0),out var job);job??=new();
            if(filter.ProjectId!=null&&Number(order,"projectId")!=filter.ProjectId||filter.DriverId!=null&&Number(job,"driverId")!=filter.DriverId||filter.Status!=null&&Text(ticket,"status")!=filter.Status)continue;
            var review=ticket["review"] as JsonObject??new();var capture=review["capture"] as JsonObject??new();
            var frozen=review["reportSnapshot"] as JsonObject??new();var rates=review["rateSnapshot"] as JsonObject??new();
            var date=Text(capture,"ticketDate");
            if(!DateOnly.TryParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))date=DateTimeOffset.TryParse(Text(ticket,"createdAt"),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var created)?TimeZoneInfo.ConvertTime(created,zone).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):"";
            if(filter.From!=null&&string.CompareOrdinal(date,filter.From)<0||filter.To!=null&&string.CompareOrdinal(date,filter.To)>0)continue;
            var key=filter.RateSide+"Rate";var rateSource=rates.ContainsKey(key)?rates:job.ContainsKey(key)?job:order;
            var basis=RateBasis(rateSource,key);var rate=Flag(job,key+"Pending")&&!rates.ContainsKey(key)?null:Number(rateSource,key);
            var tons=Number(ticket,"netTons");var amount=rate==null||basis=="ton"&&tons==null?null:Charge(basis,rate.Value,tons??0,1,null);
            var materialSource=frozen.ContainsKey("materialBuyPrice")?frozen:order;
            var materialUnit=First("materialUnit",materialSource,order).ToLowerInvariant();
            var requestedUnit=First("orderUnit",frozen,job,order);var requestedQty=Number(frozen,"requestedQuantity")??Number(job,"requestedQuantity")??Number(frozen,"requestedLoads")??Number(job,"requestedLoads");if(requestedUnit==""&&requestedQty!=null)requestedUnit="load";
            JsonNode? requested=requestedQty==null?null:requestedUnit is "ton" or ""?JsonValue.Create(requestedQty):JsonValue.Create(requestedQty.Value.ToString("0.######",CultureInfo.InvariantCulture)+" "+requestedUnit);
            var row=new JsonObject{
                ["ticketId"]=ticket["id"]?.DeepClone(),["jobId"]=ticket["jobId"]?.DeepClone(),["projectId"]=order["projectId"]?.DeepClone(),
                ["projectCode"]=Text(project,"code") is {Length:>0} code?code:Number(order,"projectId") is >0?"PROJ-"+((long)Number(order,"projectId")!.Value).ToString("D6"):"",
                ["project"]=First("name",project,order),["ticketNumber"]=Text(ticket,"ticketNumber"),["date"]=date,["order"]=Text(order,"orderNo")+(DateOnly.TryParseExact(Text(order,"serviceDate"),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var serviceDate)?" / "+serviceDate.ToString("MM/dd/yyyy",CultureInfo.InvariantCulture):""),
                ["driver"]=First("driverName",frozen,job),["status"]=Text(ticket,"status"),["supplier"]=First("supplier",frozen,order,project),
                ["material"]=First("material",frozen,capture,job,order),["pickup"]=First("pickup",project,frozen,job,order),["dropoff"]=First("delivery",project,frozen,job,order),
                ["quantity"]=tons,["unit"]="Tons",["carrier"]=First("vendor",frozen,job,order) is {} carrier&&carrier!=""?carrier:First("company",frozen) is {Length:>0} savedCompany?savedCompany:company,
                ["truck"]=First("truck",ticket,frozen,job),["materialPerTon"]=materialUnit is "ton" or "tons"?Number(materialSource,"materialBuyPrice"):null,
                ["transPerTon"]=basis=="ton"?rate:null,["transPerTrip"]=amount,["requested"]=requested,
                ["approved"]=Text(ticket,"status")=="Approved"?tons:0m
            };
            row["project"]=(Text(row,"projectCode")+" · "+Text(row,"project")).Trim(' ','·');
            if(!string.IsNullOrWhiteSpace(filter.Search)&&!Fields.Any(k=>Text(row,k).Contains(filter.Search.Trim(),StringComparison.OrdinalIgnoreCase)))continue;
            rows.Add(row);
        }
        return new JsonArray(rows.OrderByDescending(r=>Text(r,"date")).ThenByDescending(r=>Number(r,"ticketId")).Select(r=>(JsonNode)r).ToArray());
    }
}
