using System.Globalization;
using System.Text.Json.Nodes;

namespace FleetManager.Models;

public record WorkspaceCommand(long? Id, int Revision, JsonObject Data);
public record WorkspaceTicketVoid(int Revision);
public record WorkspaceReview(long OrderId, long? TicketId, string Status, bool All=false, bool Verified=false, int? Revision=null,string? Reason=null);
public record WorkspaceTicketReview(long OrderId,int Revision,string TicketNumber,decimal NetTons,string Action,bool Verified=false,string? OcrText=null);
public record WorkspaceJobTarget(long Id,int Revision);
public record WorkspaceDriverRemoval(int Revision,bool CancelOpenJobs=false,WorkspaceJobTarget[]? Jobs=null);
public record WorkspaceBulkJobs(WorkspaceJobTarget[] Jobs,string Action,JsonObject? Data=null);
public record WorkspaceMessage(long OrderId,long? JobId,string Body,bool SendSms=false);
public record WorkspaceLocation(double Latitude,double Longitude,double? Accuracy,DateTimeOffset? CapturedAt=null,Guid? SampleId=null,double? SpeedMps=null);
public record WorkspaceTicket(long JobId,string TicketNumber,decimal? NetTons,decimal? GrossLb,decimal? TareLb,string? PhotoBase64,string? PhotoMime,WorkspaceTicketExtraction? Extraction=null,Guid? ClientSubmissionId=null);
public record WorkspaceTicketExtraction(string? OcrText,string? TicketDate,string? TicketTime,string? Material,decimal? Confidence,bool Reviewed=false,decimal? Latitude=null,decimal? Longitude=null,string? LocationSource=null);
public record WorkspaceDigest(long OrderId,string[] To);

public static class DispatchWorkspaceRules
{
    public static readonly string[] ProjectStatuses=["Active","Completed","Inactive","Canceled"];
    public static readonly string[] RateTypes=["ton","load","yard","mile","hour"];
    public static readonly string[] JobStatuses=["Assigned","Accepted","In progress","Completed","Cancelled","Unassigned","Sent","Declined","Paused","In Transit"];
    public static string Text(JsonObject d,string k)=>d[k]?.ToString()??"";
    public static decimal? Number(JsonObject d,string k)=>d[k] is JsonValue v&&v.GetValueKind()==System.Text.Json.JsonValueKind.Number&&decimal.TryParse(v.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var n)?n:null;
    public static bool Flag(JsonObject d,string k)=>d[k] is JsonValue v&&v.TryGetValue<bool>(out var n)&&n;
    public static readonly string[] ProjectFields=["showDriverRateInMobile","materialVendorId","company","customer","customerAccountId","name","department","reference","requestor","startDate","endDate","scheduledStart","endTime","phaseName","phaseCode","pickup","delivery","material","equipmentType","rateType","customerRateType","vendorRateType","driverRateType","customerRate","vendorRate","driverRate","vendor","requestedLoads","requestedTons","instructions","status","pickupFence","deliveryFence","materials",..DispatchProjectDetails.ProjectFields];
    public static readonly string[] OrderFields=["materialVendorId","projectId","customer","name","requestor","serviceDate","scheduledStart","pickup","delivery","material","equipmentType","rateType","customerRateType","vendorRateType","driverRateType","customerRate","vendorRate","driverRate","vendor","requestedLoads","requestedTons","instructions","status","pickupFence","deliveryFence",..DispatchProjectDetails.SharedFields,..DispatchOrderForm.Fields];
    public static readonly string[] JobFields=["truckId","trailerId","vendorId","driverId","truck","trailer","vendor","status","scheduledStart","startAt","endAt","breakMinutes","phaseCode","phaseHours","rateType","customerRateType","vendorRateType","driverRateType","customerRate","vendorRate","driverRate","workApproved","payableApproved","receivableApproved",..DispatchOrderForm.JobFields,"pickup","delivery","material","equipmentType","requestedLoads","requestedTons","requestedQuantity","truckCapacity","capacityUnit","orderUnit","plannedLoads","running","driverNotes","orderNotes","internalNotes","releasedAt","releasedBy","releaseVersion","pausedAt","pauseMinutes","transitionReason"];
    public static readonly string[] CompanyDispatchFields=["incomingSourceCompanyId","incomingSourceCompanyName","incomingSourceOrderId","incomingSourceOrderNo","incomingSourceJobId","assignedCompanyId","assignedCompanyName","assignedCompanyOrderId","assignedCompanyJobId","companyAssignmentRecalled"];
    public static JsonObject Merge(string kind,JsonObject? before,JsonObject patch)
    {
        var fields=kind=="project"?ProjectFields:kind=="order"?OrderFields:JobFields;
        var after=new JsonObject();
        foreach(var k in fields) if(patch.ContainsKey(k))after[k]=patch[k]?.DeepClone();else if(before?.ContainsKey(k)==true)after[k]=before[k]?.DeepClone();
        if((kind is "order" or "job")&&before!=null)foreach(var key in CompanyDispatchFields)if(before[key]!=null)after[key]=before[key]!.DeepClone();
        if(kind=="order"&&before?["vendorAllocationLimits"]!=null)after["vendorAllocationLimits"]=before["vendorAllocationLimits"]!.DeepClone();
        if(kind=="job"&&before!=null)foreach(var key in new[]{"tenantId","equipmentId","carrierAccountId","historicalSnapshot","materialVendorId"})if(before[key]!=null)after[key]=before[key]!.DeepClone();
        if(kind=="job"&&patch.ContainsKey("driverId")&&patch["driverId"]==null&&Text(after,"status")=="Unassigned")foreach(var key in new[]{"equipmentId","carrierAccountId","historicalSnapshot"})after[key]=null;
        foreach(var pair in after.ToArray())if(pair.Value is JsonValue v&&v.TryGetValue<string>(out var s))after[pair.Key]=s.Trim();
        after["status"]??=kind=="project"?"Active":"Assigned";after["rateType"]??="ton";
        foreach(var key in new[]{"customerRate","vendorRate","driverRate"}){
            var typeKey=key+"Type";
            after[typeKey]=patch.ContainsKey(typeKey)?patch[typeKey]?.DeepClone():patch.ContainsKey("rateType")?patch["rateType"]?.DeepClone():before?[typeKey]?.DeepClone()??before?["rateType"]?.DeepClone()??JsonValue.Create("ton");
            after[key]??=0;
        }
        after["rateType"]=after["vendorRateType"]?.DeepClone(); // Legacy freight columns use the vendor basis.
        if(kind=="job"){after["breakMinutes"]??=0;foreach(var k in new[]{"workApproved","payableApproved","receivableApproved"})after[k]??=false;}
        else{after["requestedLoads"]??=1;after["requestedTons"]??=0;}
        if(kind!="project")DispatchOrderForm.NormalizeSnapshots(after,patch);
        return after;
    }
    public static string? Validate(string kind,JsonObject d)
    {
        foreach(var key in kind=="project"?new[]{"customer","name"}:kind=="order"?new[]{"customer","name","pickup","delivery","material"}:Array.Empty<string>())
            if(string.IsNullOrWhiteSpace(Text(d,key)))return key+" is required.";
        if(d.ContainsKey("showDriverRateInMobile")&&!(d["showDriverRateInMobile"] is JsonValue mobileRateFlag&&mobileRateFlag.TryGetValue<bool>(out _)))return "Select a valid driver rate visibility option.";
        foreach(var pair in d)
        {
            if(pair.Value!=null&&!CompanyDispatchFields.Contains(pair.Key)&&pair.Key!="vendorAllocationLimits"&&!DispatchProjectDetails.NumericFields.Contains(pair.Key)&&!DispatchOrderForm.NumericFields.Contains(pair.Key)&&!DispatchOrderForm.BooleanFields.Contains(pair.Key)&&pair.Key!="showDriverRateInMobile"&&!new[]{"requestedQuantity","plannedLoads","releaseVersion","pauseMinutes","tenantId","equipmentId","carrierAccountId","historicalSnapshot"}.Contains(pair.Key)&&!new[]{"customerRate","vendorRate","driverRate","requestedTons","requestedLoads","breakMinutes","truckId","trailerId","vendorId","driverId","projectId","customerAccountId","materialVendorId","customerRateCard","vendorRateCard","materials","orderMaterials","siteRates","materialRates","phaseHours","pickupFence","deliveryFence","workApproved","payableApproved","receivableApproved"}.Contains(pair.Key)&&!(pair.Value is JsonValue text&&text.TryGetValue<string>(out _)))return "Invalid text for "+pair.Key+".";
            if(pair.Value is JsonValue v&&v.TryGetValue<string>(out var s)&&(s.Length>(pair.Key=="documentUrl"?2048:new[]{"pickupAddress","deliveryAddress"}.Contains(pair.Key)?500:pair.Key=="transitionReason"?500:new[]{"instructions","projectNotes","driverNotes","orderNotes","internalNotes"}.Contains(pair.Key)?1600:200)||s.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t')))
                return "Invalid "+pair.Key+".";
        }
        foreach(var (key,max) in new[]{("pickup",160),("delivery",160),("material",120),("truck",40),("trailer",40),("scheduledStart",40)})if(Text(d,key).Length>max)return key+" is too long.";
        if(d["customerAccountId"]!=null&&(Number(d,"customerAccountId") is not {} customerId||customerId<=0||customerId>long.MaxValue||customerId!=decimal.Truncate(customerId)))return "Invalid Customer Account.";
        if(DispatchOrderForm.Validate(d) is {} orderFormError)return orderFormError;
        if(DispatchProjectDetails.Validate(d) is {} detailsError)return detailsError;
        if(!(kind=="project"?ProjectStatuses:JobStatuses).Contains(Text(d,"status"))||kind=="order"&&Text(d,"status")=="Unassigned")return "Invalid status.";
        if(!RateTypes.Contains(Text(d,"rateType")))return "Select Ton, Load, Yard, Mile or Hour billing.";
        foreach(var key in new[]{"customerRateType","vendorRateType","driverRateType"})
            if(d.ContainsKey(key)&&!RateTypes.Contains(Text(d,key)))return "Select Ton, Load, Yard, Mile or Hour for "+key+".";
        foreach(var k in new[]{"customerRate","vendorRate","driverRate","requestedTons"})
            if(d[k]!=null&&(Number(d,k)==null||Number(d,k)<0||Number(d,k)>(k=="requestedTons"?1000000000:99999999)))return "Invalid "+k+".";
        foreach(var k in new[]{"requestedLoads","breakMinutes"})
            if(d[k]!=null&&(Number(d,k)==null||Number(d,k)<0||Number(d,k)>10000||Number(d,k)!=decimal.Truncate(Number(d,k)!.Value)))return k+" must be a nonnegative whole number.";
        foreach(var k in new[]{"serviceDate","startDate","endDate"})if(d[k]!=null&&Text(d,k)!=""&&!DateOnly.TryParseExact(Text(d,k),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return "Invalid "+k+".";
        if(kind=="order"&&(Number(d,"projectId") is not >0||Text(d,"serviceDate")==""))return "Select a project and service date.";
        foreach(var key in new[]{"projectId","driverId"})if(d[key]!=null&&(Number(d,key)==null||Number(d,key)<=0||Number(d,key)>long.MaxValue||Number(d,key)!=decimal.Truncate(Number(d,key)!.Value)))return "Invalid "+key+".";
        if(Text(d,"startDate")!=""&&Text(d,"endDate")!=""&&string.CompareOrdinal(Text(d,"startDate"),Text(d,"endDate"))>0)return "End date cannot precede start date.";
        if(kind=="project"){
            foreach(var (key,max) in new[]{("company",160),("phaseName",160),("phaseCode",80)})if(Text(d,key).Length>max)return key+" is too long.";
            foreach(var key in new[]{"scheduledStart","endTime"})if(Text(d,key)!=""&&!TimeOnly.TryParseExact(Text(d,key),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return "Enter "+key+" as a valid time.";
            if(Text(d,"phaseCode")!=""&&!System.Text.RegularExpressions.Regex.IsMatch(Text(d,"phaseCode"),@"^[A-Za-z0-9][A-Za-z0-9 ./_-]*$"))return "Phase code must contain letters, digits, spaces, periods, slashes, underscores or hyphens.";
            if(Text(d,"startDate")!=""&&Text(d,"startDate")==Text(d,"endDate")&&Text(d,"scheduledStart")!=""&&Text(d,"endTime")!=""&&string.CompareOrdinal(Text(d,"scheduledStart"),Text(d,"endTime"))>0)return "End time cannot precede start time on the same date.";
        }
        foreach(var k in new[]{"startAt","endAt"})if(d[k]!=null&&Text(d,k)!=""&&(!System.Text.RegularExpressions.Regex.IsMatch(Text(d,k),@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(\.\d+)?(Z|[+-]\d{2}:\d{2})$")||!DateTimeOffset.TryParse(Text(d,k),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out _)))return "Invalid "+k+".";
        foreach(var k in new[]{"workApproved","payableApproved","receivableApproved"})if(d[k]!=null&&(d[k] is not JsonValue v||!v.TryGetValue<bool>(out _)))return "Invalid approval value.";
        if(kind!="project"&&Text(d,"scheduledStart")!=""&&!TimeOnly.TryParseExact(Text(d,"scheduledStart"),"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return "Enter a valid scheduled start time (HH:mm).";
        foreach(var key in new[]{"plannedLoads","requestedQuantity","pauseMinutes"})if(d[key]!=null&&(Number(d,key) is not {} n||n<0||n>1_000_000_000||key=="plannedLoads"&&(n>10000||n!=decimal.Truncate(n))))return "Invalid "+key+".";
        if(kind=="job"&&Text(d,"status") is not ("Unassigned" or "Cancelled")&&Number(d,"driverId") is not >0)return "Select an active driver.";
        var start=ParseTime(d,"startAt");var end=ParseTime(d,"endAt");
        if(end!=null&&start==null)return "Record a start time before an end time.";
        if(start!=null&&end!=null&&(end<start||(end-start).Value.TotalMinutes<(double)(Number(d,"breakMinutes")??0)))return "End time and breaks must fit the recorded working interval.";
        if(d["materials"] is JsonArray mats){if(mats.Count>100)return "Maximum 100 materials.";foreach(var mat in mats){if(mat is not JsonObject m||string.IsNullOrWhiteSpace(Text(m,"name"))||Text(m,"name").Length>120||Number(m,"quantity")==null||Number(m,"quantity")<0||Number(m,"unitPrice")==null||Number(m,"unitPrice")<0)return "Enter a material name, nonnegative quantity and unit price.";}}
        else if(d["materials"]!=null)return "Invalid material list.";
        if(d["phaseHours"] is JsonArray phases){
            if(phases.Count>100)return "Maximum 100 phase entries.";
            foreach(var phase in phases){if(phase is not JsonObject p||string.IsNullOrWhiteSpace(Text(p,"code"))||Text(p,"code").Length>80||new[]{"driver","truck","trailer"}.Any(k=>Number(p,k)==null||Number(p,k)<0||Number(p,k)>10000))return "Enter a phase code and valid nonnegative resource hours.";}
            if(phases.Count>0&&Hours(d)==null)return "Record start and end times before allocating phase hours.";
            foreach(var key in new[]{"driver","truck","trailer"})if(phases.OfType<JsonObject>().Sum(p=>Number(p,key)??0)>(Hours(d)??0)+0.01m)return "Allocated "+key+" hours exceed net working hours.";
        }else if(d["phaseHours"]!=null)return "Invalid phase hours.";
        foreach(var key in new[]{"pickupFence","deliveryFence"})if(d[key]!=null){try{var fence=DispatchTracking.Fence(d[key]);if(fence==null||!DispatchTracking.Valid(fence))return "Enter valid geofence coordinates and a radius between 50 and 2,000 meters.";}catch(System.Text.Json.JsonException){return "Invalid geofence coordinates.";}}
        if(d["pickupFence"]!=null&&d["deliveryFence"]!=null){var a=DispatchTracking.Fence(d["pickupFence"])!;var b=DispatchTracking.Fence(d["deliveryFence"])!;if(DispatchTracking.Distance(a.Latitude,a.Longitude,b.Latitude,b.Longitude)<=a.RadiusMeters+b.RadiusMeters+60)return "Pickup and delivery geofences must not overlap.";}
        return null;
    }
    static DateTimeOffset? ParseTime(JsonObject d,string key)=>DateTimeOffset.TryParse(Text(d,key),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var t)?t:null;
    public static decimal? Hours(JsonObject job){var start=ParseTime(job,"startAt");var end=ParseTime(job,"endAt");return start==null||end==null?null:Math.Max(0,(decimal)(end-start).Value.TotalMinutes-(Number(job,"breakMinutes")??0)-(Number(job,"pauseMinutes")??0))/60m;}
    public static string RateBasis(JsonObject row,string rateKey)=>string.IsNullOrEmpty(Text(row,rateKey+"Type"))?string.IsNullOrEmpty(Text(row,"rateType"))?"ton":Text(row,"rateType"):Text(row,rateKey+"Type");
    public static bool HasHourlyRate(JsonObject row)=>new[]{"customerRate","vendorRate","driverRate"}.Any(key=>RateBasis(row,key)=="hour");
    // Yard and mile billing require verified quantities in those units; tons are not a substitute.
    public static decimal? Charge(string basis,decimal rate,decimal approvedTons,int approvedLoads,decimal? hours)
    {
        decimal? quantity=basis switch {"ton"=>approvedTons,"load"=>approvedLoads,"hour"=>hours,_=>null};
        return quantity is {} units?Math.Round(rate*units,2,MidpointRounding.AwayFromZero):null;
    }
    public static bool CanBulkApprove(string status)=>status=="Captured";
}
