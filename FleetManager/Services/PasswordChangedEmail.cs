using System.Net;
namespace FleetManager.Services;
public static class PasswordChangedEmail
{
    public static (string Subject,string Html,string Text) Create(string name,DateTimeOffset when)
    {
        var time=when.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'");
        var text=$"Dear {name},\nYour TERVOX password was updated successfully on {time}. Use your new password the next time you sign in.\nIf you did not make this change, contact support@tervoxtech.com immediately.\nThank you,\nTERVOX Support";
        var html=$"<div style=\"font-family:Arial,sans-serif;color:#16334d;max-width:600px;margin:auto;padding:24px\"><h1>TERVOX</h1><h2>Password updated successfully</h2><p>Dear {WebUtility.HtmlEncode(name)},</p><p>Your TERVOX password was updated successfully on {time}. Use your new password the next time you sign in.</p><p>If you did not make this change, contact <a href=\"mailto:support@tervoxtech.com\">support@tervoxtech.com</a> immediately.</p><p>Thank you,<br>TERVOX Support</p></div>";
        return("TERVOX · Your password was updated",html,text);
    }
}
