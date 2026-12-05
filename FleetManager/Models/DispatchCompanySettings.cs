using System.Net.Mail;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FleetManager.Models;

public static class DispatchCompanySettings
{
    public static readonly string[] Fields=["company","legal","address","city","state","zip","country","website","contact","email","phone","billingContact","billingEmail","billingAddress","currency","mapCenter","timezone","distance","weight"];
    public static JsonObject Defaults()=>new(){["country"]="United States",["currency"]="USD",["timezone"]="America/Chicago",["distance"]="Miles",["weight"]="US Short Tons"};
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=Defaults();
        foreach(var pair in input){
            if(!Fields.Contains(pair.Key))return(data,"Unknown company setting.");
            if(pair.Value is not JsonValue value||!value.TryGetValue<string>(out var text))return(data,"Enter text for "+pair.Key+".");
            text=pair.Key is "email" or "billingEmail"?DispatchContactText.Email(text):text.Trim();var max=pair.Key=="website"?2048:new[]{"address","billingAddress","mapCenter"}.Contains(pair.Key)?500:200;
            if(text.Length>max||text.Any(c=>char.IsControl(c)||c is '<' or '>'))return(data,"Invalid characters or length in "+pair.Key+".");
            data[pair.Key]=text;
        }
        foreach(var key in new[]{"company","address","city","state","zip","country","contact","email","phone"})if(string.IsNullOrWhiteSpace((string?)data[key]))return(data,"Complete the required company, address and contact fields.");
        foreach(var key in new[]{"email","billingEmail"}){
            var email=(string?)data[key]??"";
            if(email!=""&&(!MailAddress.TryCreate(email,out var parsed)||parsed.Address!=email||!parsed.Host.Contains('.')))return(data,"Enter a valid "+(key=="email"?"company":"billing")+" email address.");
        }
        var website=(string?)data["website"]??"";
        if(website!=""&&(!Uri.TryCreate(website,UriKind.Absolute,out var uri)||uri.Scheme is not ("https" or "http")||uri.UserInfo!=""||string.IsNullOrEmpty(uri.Host)))return(data,"Website must be a valid http or https address.");
        var phone=(string)data["phone"]!;
        if(!Regex.IsMatch(phone,@"^\+?[0-9 ().-]+$"))return(data,"Enter a valid company phone number.");
        var digits=Regex.Replace(phone,@"\D","");var us=((string?)data["country"]??"").ToUpperInvariant() is "UNITED STATES" or "USA" or "US";
        if(us){if(digits.Length==11&&digits[0]=='1')digits=digits[1..];if(digits.Length!=10)return(data,"Enter a US phone number with 10 digits, optionally preceded by +1.");data["phone"]="+1"+digits;}
        else if(digits.Length is <7 or >15)return(data,"Enter a phone number with 7 to 15 digits.");
        if(us&&!Regex.IsMatch((string)data["zip"]!,@"^\d{5}(-\d{4})?$"))return(data,"Use a US ZIP code such as 75001 or 75001-1234.");
        foreach(var (key,allowed) in new[]{("currency",new[]{"USD","CAD","MXN"}),("timezone",new[]{"America/Chicago","America/New_York","America/Denver","America/Los_Angeles"}),("distance",new[]{"Miles","Kilometers"}),("weight",new[]{"US Short Tons","Metric Tonnes","Pounds"})})if(!allowed.Contains((string?)data[key]))return(data,"Select a valid "+key+" preference.");
        var center=(string?)data["mapCenter"]??"";
        if(Regex.IsMatch(center,@"^\s*[-+]?\d+(\.\d+)?\s*,\s*[-+]?\d+(\.\d+)?\s*$")){
            var parts=center.Split(',').Select(s=>double.Parse(s,System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if(Math.Abs(parts[0])>90||Math.Abs(parts[1])>180)return(data,"Map coordinates must contain a latitude from -90 to 90 and a longitude from -180 to 180.");
        }
        return(data,null);
    }
}
