using System.Globalization;
using System.Text.Json.Nodes;

namespace FleetManager.Models;
public static class DispatchTicketExtraction
{
    public static string? Validate(WorkspaceTicketExtraction? value,bool hasPhoto)
    {
        if(value==null)return null;
        if(value.OcrText?.Length>30000||value.OcrText?.Any(c=>char.IsControl(c)&&c!='\n'&&c!='\r'&&c!='\t')==true)return "Extracted text exceeds 30,000 characters or contains unsupported characters.";
        if(!string.IsNullOrEmpty(value.OcrText)&&!hasPhoto)return "Attach the original image for extracted ticket data.";
        if(value.Material?.Length>120||value.Material?.Any(char.IsControl)==true)return "Ticket material must contain at most 120 readable characters.";
        if(!string.IsNullOrEmpty(value.TicketDate)&&!DateOnly.TryParseExact(value.TicketDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return "Enter a valid ticket date.";
        if(!string.IsNullOrEmpty(value.TicketTime)&&!TimeOnly.TryParseExact(value.TicketTime,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out _))return "Enter a valid ticket time.";
        if(value.Confidence is <0 or >100)return "Invalid OCR confidence.";
        if((value.Latitude==null)!=(value.Longitude==null)||value.Latitude is <-90 or >90||value.Longitude is <-180 or >180)return "Enter both latitude and longitude within their valid ranges.";
        if(value.LocationSource!=null&&value.LocationSource is not ("manual" or "device"))return "Invalid ticket location source.";
        return null;
    }
    public static JsonObject Review(WorkspaceTicketExtraction? value,string user)
    {
        if(value==null)return new();
        var result=new JsonObject{["capture"]=new JsonObject{["ticketDate"]=value.TicketDate,["ticketTime"]=value.TicketTime,["material"]=value.Material?.Trim(),["source"]=string.IsNullOrEmpty(value.OcrText)?"manual":"ocr",["confidence"]=value.Confidence,["reviewed"]=value.Reviewed,["recordedBy"]=user}};
        if(value.Latitude!=null){var capture=result["capture"]!.AsObject();capture["latitude"]=value.Latitude;capture["longitude"]=value.Longitude;capture["locationSource"]=value.LocationSource??"manual";capture["locationRecordedAt"]=DateTimeOffset.UtcNow.ToString("O");}
        if(!string.IsNullOrEmpty(value.OcrText)){result["ocrText"]=value.OcrText;result["ocrAt"]=DateTimeOffset.UtcNow.ToString("O");result["ocrBy"]=user;}
        return result;
    }
}
