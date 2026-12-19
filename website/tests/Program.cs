using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Tervox.Website;

var count = 0;
void Check(bool condition, string label) {
    if (!condition) throw new Exception(label);
    count++;
}
Dictionary<string, StringValues> Valid() => new() {
    ["first"] = "Alex", ["last"] = "Visitor", ["email"] = "visitor@example.com",
    ["company"] = "Fleet", ["message"] = "<script>alert(1)</script>\nInquiry"
};
var fields = Valid();
var inquiry = ContactInquiry.Parse(new FormCollection(fields)).Inquiry!;
Check(inquiry is not null, "Valid inquiry");
fields["email"] = "visitor@example.com\r\nBcc: other@example.com";
Check(ContactInquiry.Parse(new FormCollection(fields)).Error is not null, "Header injection rejected");
fields = Valid(); fields["first"] = new StringValues(["Alex", "Other"]);
Check(ContactInquiry.Parse(new FormCollection(fields)).Error is not null, "Duplicate rejected");
fields = Valid(); fields["message"] = new string('a', 3001);
Check(ContactInquiry.Parse(new FormCollection(fields)).Error is not null, "Oversized field rejected");
fields = Valid(); fields.Remove("company");
Check(ContactInquiry.Parse(new FormCollection(fields)).Error is not null, "Required field checked");
fields = Valid(); fields["website"] = "spam";
Check(ContactInquiry.Parse(new FormCollection(fields)).IsBot, "Honeypot detected");
await EmailChecks.Run(Check);
await AiChecks.Run(Check);
Console.WriteLine($"Passed {count} checks; no real emails or AI requests sent.");

