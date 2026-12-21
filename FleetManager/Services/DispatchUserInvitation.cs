using System.Net;

namespace FleetManager.Services;

public static class DispatchUserInvitation
{
    public static (string Subject,string Html,string Text) Create(string origin,string link,string name,string username)
    {
        static string E(string value)=>WebUtility.HtmlEncode(value);
        var html=$"""
            <div style="font-family:Arial,sans-serif;color:#16334d;max-width:600px;margin:auto;padding:24px">
            <img src="{E(origin)}/img/tervox-logo.png" width="220" alt="TERVOX">
            <h1>Activate your TERVOX account</h1><p>Dear {E(name)},</p>
            <p>Your TERVOX account has been created. Please validate your invitation using the secure link below and choose the password you will use to sign in.</p>
            <p>Your username: <strong>{E(username)}</strong></p>
            <p><a href="{E(link)}" style="display:inline-block;padding:14px 20px;background:#245d96;color:white;text-decoration:none">Validate invitation and set password</a></p>
            <p>This link can be used once and expires in 48 hours. Do not forward it. Your administrator will never need your password.</p>
            <p>After setting your password, sign in to TERVOX with your username and new password.</p>
            <p>Thank you,<br>TERVOX Support<br>support@tervoxtech.com</p></div>
            """;
        return("Activate your TERVOX account",html,$"Dear {name},\nYour TERVOX account has been created.\nUsername: {username}\nValidate your invitation and set your password: {link}\nThis single-use link expires in 48 hours. Do not forward it.\nAfter setting your password, sign in to TERVOX with your username and new password.\nThank you,\nTERVOX Support");
    }
}
