using System.Net.Mail;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;

public static class DispatchModuleUser
{
    public static readonly string[] Roles=["Company Admin","Biller","Dispatcher","Foreman","Driver","Payroll Driver","Reporting"];
    public static readonly string[] Zones=["America/Chicago","America/New_York","America/Denver","America/Los_Angeles"];
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();
        var texts=new[]{"firstName","lastName","email","phone","timeZone","external","accountingId","labels","compliance","status"};var flags=new[]{"inviteEmail","inviteSms","noInvite","hideRates","resetAccess"};
        if(input.Any(p=>!texts.Concat(flags).Concat(new[]{"roles","truckId","trailerId","vendorId","linkDriverId"}).Contains(p.Key)))return(data,"Unknown Dispatch user field.");
        foreach(var key in texts){
            if(input[key]!=null&&(input[key] is not JsonValue value||!value.TryGetValue<string>(out _)))return(data,"Enter text for "+key+".");
            var text=key=="email"?DispatchContactText.Email(input[key]?.ToString()??""):input[key]?.ToString().Trim()??"";
            if(text.Length>(key=="email"?254:key=="phone"?30:new[]{"firstName","lastName"}.Contains(key)?80:new[]{"labels","compliance"}.Contains(key)?500:120)||text.Any(c=>char.IsControl(c)||c is '<' or '>'))return(data,"Invalid "+key+".");
            data[key]=text;
        }
        foreach(var key in new[]{"firstName","lastName"})if(!Regex.IsMatch((string)data[key]!,@"^[\p{L}\p{M}][\p{L}\p{M} .'-]*$"))return(data,"Enter a valid first and last name using letters, spaces, apostrophes or hyphens.");
        var email=(string)data["email"]!;if(email!=""&&(!MailAddress.TryCreate(email,out var address)||address.Address!=email||!address.Host.Contains('.')))return(data,"Enter a valid email address.");
        var phone=(string)data["phone"]!;
        if(phone!=""){
            if(!Regex.IsMatch(phone,@"^\+?[0-9 ().-]+$"))return(data,"Enter a valid US phone number.");
            var digits=Regex.Replace(phone,@"\D","");if(digits.Length==11&&digits[0]=='1')digits=digits[1..];
            if(digits.Length!=10)return(data,"Enter a US phone number with 10 digits, optionally preceded by +1.");
            data["phone"]="+1"+digits;
        }

        if(!Zones.Contains((string)data["timeZone"]!))return(data,"Select a valid time zone.");
        if(input["roles"] is not JsonArray selected||selected.Count is <1 or >7||selected.Any(r=>r is not JsonValue v||!v.TryGetValue<string>(out var role)||!Roles.Contains(role))||selected.Select(r=>r!.ToString()).Distinct().Count()!=selected.Count)return(data,"Select at least one valid Dispatch role.");
        data["roles"]=selected.DeepClone();
        if(selected.Any(r=>r!.ToString() is "Driver" or "Payroll Driver")&&Text(data,"phone")=="")return(data,"Driver accounts require a phone number for TERVOX Driver activation.");
        data["status"]=Text(data,"status")==""?"Active":data["status"]!.DeepClone();if(Text(data,"status") is not ("Active" or "Inactive"))return(data,"Select Active or Inactive user status.");
        foreach(var key in new[]{"truckId","trailerId","vendorId","linkDriverId"}){var n=DispatchWorkspaceRules.Number(input,key);if(input[key]!=null&&(n==null||n<=0||n>long.MaxValue||n!=decimal.Truncate(n.Value)))return(data,"Select a valid "+key+".");data[key]=n;}

        foreach(var key in flags){if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<bool>(out _)))return(data,"Invalid invitation preference.");data[key]=input[key]?.DeepClone()??JsonValue.Create(key=="noInvite");}
        var mail=(bool)data["inviteEmail"]!;var sms=(bool)data["inviteSms"]!;var none=(bool)data["noInvite"]!;
        if(none==(mail||sms))return(data,"Choose email/SMS preferences or Don't send invite.");
        if(mail&&email==""||sms&&phone=="")return(data,"Enter contact details for the selected invitation preference.");
        return(data,null);
    }
}
