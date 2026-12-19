using System.Net;

namespace Tervox.Website;

public sealed record WebsiteEmail(string To, string ReplyTo, string Subject, string Html, string Text, bool IsConfirmation);

public static class ContactEmailTemplates
{
    public static WebsiteEmail Team(ContactInquiry inquiry, string recipient)
    {
        var text = "New TERVOX website inquiry\n\n" + SummaryText(inquiry) + "\n\nReply to this email to contact the visitor.";
        return new(recipient.Trim(), inquiry.Email, "New information request | TERVOX",
            Layout("New information request", "<p>A visitor has requested information about TERVOX. Please review the details below and follow up promptly.</p>" + SummaryHtml(inquiry),
                "Reply to this email to contact the visitor."), text, false);
    }

    public static WebsiteEmail Confirmation(ContactInquiry inquiry, string support)
    {
        var name = $"{inquiry.First} {inquiry.Last}".Trim();
        var text = $"Dear {name},\n\nThank you for your interest in TERVOX. We have received your request for information. Our team will review the details you provided and respond as soon as possible.\n\nFor your reference, a summary of your request appears below.\n\n{SummaryText(inquiry)}\n\nWe appreciate the opportunity to learn more about your operation and explore how TERVOX can support your business.\n\nKind regards,\nThe TERVOX Team\n{support}\n\nThis is an automatic acknowledgment. You may reply to this email if you wish to add further information.";
        var body = $"<p>Dear {E(name)},</p><p>Thank you for your interest in <strong>TERVOX</strong>. We have received your request for information.</p><p>Our team will review the details you provided and respond <strong>as soon as possible</strong>.</p><p>For your reference, a summary of your request appears below.</p>" +
            SummaryHtml(inquiry) + $"<p>We appreciate the opportunity to learn more about your operation and explore how TERVOX can support your business.</p><p>Kind regards,<br><strong>The TERVOX Team</strong><br>{E(support)}</p>";
        return new(inquiry.Email, support.Trim(), "Thank you for contacting TERVOX — Your request has been received",
            Layout("Thank you for contacting TERVOX", body,
                "This is an automatic acknowledgment. You may reply to this email if you wish to add further information."), text, true);
    }

    static IEnumerable<(string Label, string Value)> Fields(ContactInquiry inquiry) => [
        ("Name", $"{inquiry.First} {inquiry.Last}"), ("Email", inquiry.Email), ("Phone", inquiry.Phone),
        ("Company", inquiry.Company), ("Fleet size", inquiry.Fleet), ("Product or plan", inquiry.Interest), ("Message", inquiry.Message)
    ];
    static string SummaryText(ContactInquiry inquiry) => string.Join("\n", Fields(inquiry).Select(f => f.Label + ": " + Value(f.Value)));
    static string SummaryHtml(ContactInquiry inquiry) =>
        "<table role=\"presentation\" width=\"100%\" cellpadding=\"10\" cellspacing=\"0\" style=\"border-collapse:collapse;background:#f4f6f8;margin:22px 0;table-layout:fixed\">" +
        string.Join("", Fields(inquiry).Select(f => $"<tr><td width=\"30%\" style=\"border-bottom:1px solid #dde3e8;vertical-align:top;font-weight:bold\">{E(f.Label)}</td><td style=\"border-bottom:1px solid #dde3e8;white-space:pre-wrap;word-break:break-word\">{E(Value(f.Value))}</td></tr>")) + "</table>";
    static string Value(string value) => string.IsNullOrWhiteSpace(value) ? "Not provided" : value;
    static string E(string value) => WebUtility.HtmlEncode(value);
    static string Layout(string title, string content, string footer) => $$"""
        <!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{{E(title)}}</title></head>
        <body style="margin:0;padding:24px 12px;background:#edf1f4;font-family:Arial,Helvetica,sans-serif;color:#243746">
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0"><tr><td align="center">
        <table role="presentation" width="600" cellpadding="0" cellspacing="0" style="width:100%;max-width:600px;background:#ffffff;border-top:5px solid #ef9942">
        <tr><td style="padding:28px 30px 20px;border-bottom:1px solid #e1e6ea"><img src="cid:tervox-logo" width="240" alt="TERVOX — Fleet &amp; Materials Dispatch" style="display:block;width:240px;max-width:100%;height:auto;border:0"></td></tr>
        <tr><td style="padding:26px 30px;font-size:15px;line-height:1.7"><h1 style="font-size:24px;line-height:1.3;color:#17354d;margin:0 0 24px">{{E(title)}}</h1>{{content}}</td></tr>
        <tr><td style="padding:20px 30px;background:#17354d;color:#ffffff;font-size:12px;line-height:1.6"><strong>TERVOX</strong><br>Construction Materials Logistics<br>{{E(footer)}}</td></tr>
        </table></td></tr></table></body></html>
        """;
}
