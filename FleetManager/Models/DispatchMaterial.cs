using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static FleetManager.Models.DispatchWorkspaceRules;
namespace FleetManager.Models;
public static class DispatchMaterial
{
    public static readonly string[] Types=["Aggregates","Cement","Fly Ash","Sand","Gravel","Crushed Stone","Limestone","Fill","Flex Base","Rip Rap","Asphalt","Concrete","Soil","Other"];
    public static readonly string[] Units=["TON","YD","LOAD","LB","GAL"];
    public static (JsonObject Data,string? Error) Parse(JsonObject input)
    {
        var data=new JsonObject();if(input.Any(p=>!new[]{"name","type","typeId","external","unit","status","notes"}.Contains(p.Key)))return(data,"Unknown Dispatch material field.");
        foreach(var key in new[]{"name","type","external","unit","status","notes"}){
            if(input[key]!=null&&(input[key] is not JsonValue v||!v.TryGetValue<string>(out _)))return(data,"Enter text for "+key+".");
            var text=Text(input,key).Trim();var max=key=="notes"?1600:120;
            if(text.Length>max||text.Any(c=>char.IsControl(c)&&!(key=="notes"&&c is '\n' or '\r' or '\t')||c is '<' or '>'))return(data,"Invalid characters or length in "+key+".");data[key]=text;
        }
        var name=Text(data,"name");if(name==""||!Regex.IsMatch(name,@"^[\p{L}\p{M}\p{N} &.,'’()#/+_%""-]+$")||!Regex.IsMatch(name,@"[\p{L}\p{N}]"))return(data,"Enter a valid material name using letters, numbers and standard separators.");
        if(Text(data,"external")!=""&&!Regex.IsMatch(Text(data,"external"),@"^[\p{L}\p{N} ._:/#-]+$"))return(data,"Use letters, numbers and standard separators for the accounting ID.");
        if(input["typeId"]!=null){var typeId=Number(input,"typeId");if(typeId is not >0||typeId>long.MaxValue||typeId!=decimal.Truncate(typeId.Value))return(data,"Select a registered material type.");data["typeId"]=typeId;}
        if(input["typeId"]==null&&!Types.Contains(Text(data,"type")))return(data,"Select a registered material type.");
        if(!Units.Contains(Text(data,"unit")))return(data,"Select a valid default unit.");
        if(Text(data,"status") is not ("Active" or "Inactive"))return(data,"Select Active or Inactive status.");return(data,null);
    }
}
