using System.Net.Mail;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;

namespace FleetManager.Models;
public static class DispatchAccount
{
    public static readonly string[] TextFields=["name","legal","dba","type","companyType","external","address","connection","peer","first","last","email","phone","contactAddress","notes","authorized","unit","department","accountingId","labels","compliance","status"];
    public static readonly string[] Flags=["emailInvite","smsInvite","direct","autoAccept","availability","restrictEquipment","allowCustomerRateEdit","materialProfile","fleetProfile"];
    public static bool IsVendor(JsonObject d)=>Text(d,"type") is "Vendor" or "Customer / Vendor";
    public static bool IsFleet(JsonObject d)=>IsVendor(d)&&(d.ContainsKey("fleetProfile")?Flag(d,"fleetProfile"):!Flag(d,"materialProfile"));
    public static bool IsMaterial(JsonObject d)=>IsVendor(d)&&Flag(d,"materialProfile");
    public static bool IsCustomer(JsonObject d)=>Text(d,"type") is "Customer" or "Customer / Vendor";
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();if(input.Any(p=>!TextFields.Concat(Flags).Concat(["trucks","drivers","committedCapacity","materialIds"]).Contains(p.Key)))return(data,"Unknown Dispatch account field.");
        foreach(var key in TextFields){
            if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<string>(out _)))return(data,"Enter text for "+key+".");
            var text=key=="email"?DispatchContactText.Email(Text(input,key)):Text(input,key).Trim();var max=key=="notes"?1600:new[]{"address","contactAddress","authorized"}.Contains(key)?500:key=="email"?254:200;
            if(text.Length>max||text.Any(c=>char.IsControl(c)&&!(key=="notes"&&c is '\n' or '\r' or '\t')||c is '<' or '>'))return(data,"Invalid characters or length in "+key+".");data[key]=text;
        }
        foreach(var key in new[]{"name"})if(Text(data,key)=="")return(data,"Complete account name, address and contact name/address.");
        foreach(var key in new[]{"name","legal","dba"})if(Text(data,key)!=""&&(!Regex.IsMatch(Text(data,key),@"^[\p{L}\p{M}\p{N} &.,'’()#/+_-]+$")||!Regex.IsMatch(Text(data,key),@"[\p{L}\p{N}]")))return(data,"Enter a valid business name.");
        foreach(var key in new[]{"external","peer","unit"})if(Text(data,key)!=""&&!Regex.IsMatch(Text(data,key),@"^[\p{L}\p{N} ._:/#-]+$"))return(data,"Use letters, numbers and standard separators for account identifiers.");
        foreach(var key in new[]{"first","last"})if(Text(data,key)!=""&&!Regex.IsMatch(Text(data,key),@"^[\p{L}\p{M}][\p{L}\p{M} .'-]*$"))return(data,"Enter a valid contact name.");
        if(Text(data,"type") is not ("Customer" or "Vendor" or "Customer / Vendor")||Text(data,"companyType") is not ("Other" or "Hauler" or "Owner Operator" or "Broker/Agent" or "Contractor" or "Carrier" or "Producer" or "Supplier" or "Broker")||Text(data,"connection") is not ("Standalone Account" or "Connected Account"))return(data,"Select valid account, company and connection types.");
        data["status"]=Text(data,"status")==""?"Active":data["status"]!.DeepClone();if(Text(data,"status") is not ("Active" or "Inactive"))return(data,"Select Active or Inactive account status.");
        var email=Text(data,"email");if(email!=""&&(!MailAddress.TryCreate(email,out var address)||address.Address!=email||!address.Host.Contains('.')))return(data,"Enter a valid contact email.");
        var phone=Text(data,"phone");if(phone!=""){
            if(!Regex.IsMatch(phone,@"^\+?[0-9 ().-]+$"))return(data,"Enter a valid US phone number.");var digits=Regex.Replace(phone,@"\D","");if(digits.Length==11&&digits[0]=='1')digits=digits[1..];if(digits.Length!=10)return(data,"Enter a US phone number with 10 digits, optionally preceded by +1.");data["phone"]="+1"+digits;
        }
        foreach(var key in Flags){if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<bool>(out _)))return(data,"Invalid account preference.");data[key]=Flag(input,key);}
        if((Flag(data,"emailInvite")||Flag(data,"smsInvite"))&&(Text(data,"first")==""||Text(data,"last")==""))return(data,"Invitations require the contact first and last name.");
        if(Flag(data,"emailInvite")&&email==""||Flag(data,"smsInvite")&&phone=="")return(data,"Enter contact details for the selected invitation preferences.");
        foreach(var key in new[]{"trucks","drivers","committedCapacity"}){var n=input[key]==null?0:Number(input,key);if(n==null||n<0||n>10000||n!=decimal.Truncate(n.Value))return(data,"Truck and driver allocations must be whole numbers from 0 to 10000.");data[key]=n.Value;}
        data["fleetProfile"]=input.ContainsKey("fleetProfile")?Flag(input,"fleetProfile"):IsVendor(data)&&!Flag(data,"materialProfile");
        if(!IsVendor(data)&&(Flag(data,"fleetProfile")||Flag(data,"materialProfile")))return(data,"Vendor profiles require a Vendor account type.");
        if(input["materialIds"]!=null&&input["materialIds"] is not JsonArray)return(data,"Select supplied materials from the catalog.");
        var materials=input["materialIds"] as JsonArray??new();
        if(materials.Count>200||materials.Any(x=>x is not JsonValue v||!v.TryGetValue<long>(out var id)||id<=0)||materials.Select(x=>x!.ToString()).Distinct().Count()!=materials.Count)return(data,"Select distinct valid supplied materials.");
        data["materialIds"]=materials.DeepClone();
        var owner=Text(data,"companyType")=="Owner Operator";
        if(owner&&(!IsVendor(data)||Text(data,"connection")!="Connected Account"||Text(data,"unit")==""))return(data,"Owner Operator requires a connected Vendor account and a unit number.");
        data["onboardingRoles"]=owner?new JsonArray("Company Admin","Payroll Driver"):new JsonArray();return(data,null);
    }
}
