using System.Net.Mail;

namespace Tervox.Website;

public sealed record ContactResponse(bool Ok, string Message, bool ConfirmationSent = false);
public sealed record ContactParseResult(ContactInquiry? Inquiry, string? Error, bool IsBot = false);

public sealed record ContactInquiry(string First, string Last, string Email, string Phone,
    string Company, string Fleet, string Interest, string Message)
{
    static readonly string[] Fields = ["first", "last", "email", "phone", "company", "fleet", "interest", "message", "website"];
    public static ContactParseResult Parse(IFormCollection form)
    {
        if (form.Files.Count != 0 || form.Keys.Any(key => !Fields.Contains(key)))
            return new(null, "Invalid form fields.");
        var values = new Dictionary<string, string>();
        foreach (var field in Fields) {
            var input = form[field];
            if (input.Count > 1) return new(null, "Invalid field: " + field + ".");
            var value = input.ToString().Trim();
            if (value.Length > 3000 || value.Any(c => char.IsControl(c) && !(field == "message" && c is '\r' or '\n' or '\t')))
                return new(null, "Invalid field: " + field + ".");
            values[field] = value;
        }
        if (values["website"].Length > 0) return new(null, null, IsBot: true);
        if (values["first"] == "" || values["last"] == "" || values["company"] == "" ||
            values["email"].Length > 254 || !IsEmail(values["email"]))
            return new(null, "Please enter valid contact details.");
        return new(new(values["first"], values["last"], values["email"], values["phone"],
            values["company"], values["fleet"], values["interest"], values["message"]), null);
    }

    internal static bool IsEmail(string? value) => !string.IsNullOrWhiteSpace(value) &&
        !value.Contains('\r') && !value.Contains('\n') && MailAddress.TryCreate(value, out var email) &&
        email.Address == value && email.Host.Contains('.');
}
