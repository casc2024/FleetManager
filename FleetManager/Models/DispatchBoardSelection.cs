using System.Globalization;
using System.Text.Json.Nodes;

namespace FleetManager.Models;

public static class DispatchBoardSelection
{
    static string Text(JsonObject row,string key)=>row[key]?.ToString()??"";
    static long Id(JsonObject row,string key)=>(long?)row[key]??0;
    static bool Closed(string status)=>status is "Completed" or "Cancelled" or "Declined" or "Ended" or "Unassigned";

    public static string? Apply(JsonObject state,string? from,string? to,bool activeOnly,string? jobStatus,string? search,string? vendor,bool assignedOnly)
    {
        if(!DateOnly.TryParseExact(from,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)||!DateOnly.TryParseExact(to,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var end)||end<start||end.DayNumber-start.DayNumber>6)return "Choose a valid dispatch period of one to seven days.";
        jobStatus??="";search=(search??"").Trim();vendor??="";
        if(search.Length>256||vendor.Length>120)return "Dispatch search is too long.";
        if(jobStatus.Length>0&&!new[]{"Unassigned","Assigned","Sent","Declined","Accepted","In progress","Submitted","Completed","Cancelled","Ended"}.Contains(jobStatus))return "Choose a valid job status.";
        var orders=state["orders"]!.AsArray().OfType<JsonObject>().ToArray();
        var jobs=state["jobs"]!.AsArray().OfType<JsonObject>().ToArray();
        bool Matches(JsonObject x)=>new[]{"orderNo","customer","name","material","pickup","delivery","driverName","vendor","truck","trailer","id"}.Any(k=>Text(x,k).Contains(search,StringComparison.OrdinalIgnoreCase));
        var selectedOrders=new List<JsonObject>();var selectedJobs=new List<JsonObject>();
        foreach(var order in orders){
            var date=Text(order,"serviceDate");if(string.CompareOrdinal(date,from)<0||string.CompareOrdinal(date,to)>0)continue;
            var all=jobs.Where(j=>Id(j,"orderId")==Id(order,"id")).ToArray();
            if(assignedOnly&&!all.Any(j=>!Closed(Text(j,"status"))))continue;
            if(activeOnly&&Text(order,"status") is "Completed" or "Cancelled" or "Canceled")continue;
            var matched=all.Where(j=>(!activeOnly||!Closed(Text(j,"status")))&&(jobStatus.Length==0||Text(j,"status")==jobStatus)&&(vendor.Length==0||Text(j,"vendor")==vendor)&&(search.Length==0||Matches(order)||Matches(j))).ToArray();
            if((all.Length>0||jobStatus.Length>0||vendor.Length>0)&&matched.Length==0)continue;
            if(all.Length==0&&search.Length>0&&!Matches(order))continue;
            selectedOrders.Add(order);selectedJobs.AddRange(matched);
        }
        var jobIds=selectedJobs.Select(j=>Id(j,"id")).ToHashSet();
        state["orders"]=new JsonArray(selectedOrders.Select(o=>o.DeepClone()).ToArray());
        state["jobs"]=new JsonArray(selectedJobs.Select(j=>j.DeepClone()).ToArray());
        state["tickets"]=new JsonArray(state["tickets"]!.AsArray().OfType<JsonObject>().Where(t=>jobIds.Contains(Id(t,"jobId"))).Select(t=>t.DeepClone()).ToArray());
        return null;
    }
}
