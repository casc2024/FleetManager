namespace FleetManager.Models;
public static class DispatchContactText
{
    public static string Email(string value)=>value.Replace("\u200B","").Replace("\u200C","").Replace("\u200D","").Replace("\uFEFF","").Trim();
}
