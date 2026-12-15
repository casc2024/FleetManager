using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using FleetManager.Models;

namespace FleetManager.Services;

// Runtime exporter: preserves the supplied 18-column layout, with native numeric/date cells.
public static class DispatchTicketReportExcel
{
    public static byte[] Create(JsonArray rows,byte[]? logo=null,string user="",DateTimeOffset? now=null,DispatchTicketReportFilter? filter=null)
    {
        XNamespace s="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var stream=new MemoryStream();
        using(var zip=new ZipArchive(stream,ZipArchiveMode.Create,true)){
            void Write(string name,string content){using var writer=new StreamWriter(zip.CreateEntry(name).Open(),new UTF8Encoding(false));writer.Write(content);}
            string Col(int n)=>((char)('A'+n)).ToString();
            XElement Text(int col,int row,string value,int style=0)=>new(s+"c",new XAttribute("r",Col(col)+row),new XAttribute("t","inlineStr"),new XAttribute("s",style),new XElement(s+"is",new XElement(s+"t",new XAttribute(XNamespace.Xml+"space","preserve"),value)));
            var approved=rows.OfType<JsonObject>().Where(row=>row["status"]?.ToString()=="Approved").ToArray();
            var zone=TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows()?"Central Standard Time":"America/Chicago");
            var stamp=TimeZoneInfo.ConvertTime(now??DateTimeOffset.UtcNow,zone).ToString("MM/dd/yyyy hh:mm tt",CultureInfo.InvariantCulture);
            var range=filter?.From==null&&filter?.To==null?"Ticket dates: All dates":"Ticket dates: "+(filter?.From??"Beginning")+" to "+(filter?.To??"Latest");
            var data=new XElement(s+"sheetData",
                new XElement(s+"row",new XAttribute("r",1),new XAttribute("ht",30),new XAttribute("customHeight",1),Text(2,1,"TERVOX · Approved Ticket Report",1)),
                new XElement(s+"row",new XAttribute("r",2),new XAttribute("ht",20),new XAttribute("customHeight",1),Text(2,2,"Downloaded by: "+user)),
                new XElement(s+"row",new XAttribute("r",3),new XAttribute("ht",20),new XAttribute("customHeight",1),Text(2,3,"Downloaded on: "+stamp+" (US Central Time)")),
                new XElement(s+"row",new XAttribute("r",4),Text(2,4,range)),
                new XElement(s+"row",new XAttribute("r",5),new XAttribute("ht",30),new XAttribute("customHeight",1),DispatchTicketReport.Headers.Select((h,i)=>Text(i,5,h,1))));
            int n=6;foreach(var row in approved){
                var cells=new XElement(s+"row",new XAttribute("r",n),new XAttribute("ht",30),new XAttribute("customHeight",1));
                for(int i=0;i<DispatchTicketReport.Fields.Length;i++){
                    var value=row[DispatchTicketReport.Fields[i]];
                    if(i==2&&DateOnly.TryParseExact(value?.ToString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))
                        cells.Add(new XElement(s+"c",new XAttribute("r",Col(i)+n),new XAttribute("s",2),new XElement(s+"v",date.ToDateTime(TimeOnly.MinValue).ToOADate().ToString(CultureInfo.InvariantCulture))));
                    else if(value is JsonValue v&&v.GetValueKind()==System.Text.Json.JsonValueKind.Number)
                        cells.Add(new XElement(s+"c",new XAttribute("r",Col(i)+n),new XAttribute("s",i is >=14 and <=15?4:3),new XElement(s+"v",v.ToJsonString())));
                    else cells.Add(Text(i,n,value?.ToString()??""));
                }
                data.Add(cells);n++;
            }
            var widths=new[]{55,20,14,34,26,16,32,22,36,36,15,12,28,16,20,20,28,28};
            var sheet=new XElement(s+"worksheet",new XElement(s+"dimension",new XAttribute("ref",$"A1:R{Math.Max(5,n-1)}")),
                new XElement(s+"sheetViews",new XElement(s+"sheetView",new XAttribute("workbookViewId",0),new XElement(s+"pane",new XAttribute("ySplit",5),new XAttribute("topLeftCell","A6"),new XAttribute("activePane","bottomLeft"),new XAttribute("state","frozen")))),
                new XElement(s+"sheetFormatPr",new XAttribute("defaultRowHeight",15)),new XElement(s+"cols",widths.Select((w,i)=>new XElement(s+"col",new XAttribute("min",i+1),new XAttribute("max",i+1),new XAttribute("width",w),new XAttribute("customWidth",1)))),data,
                new XElement(s+"autoFilter",new XAttribute("ref",$"A5:R{Math.Max(5,n-1)}")),new XElement(s+"mergeCells",new XAttribute("count",3),new XElement(s+"mergeCell",new XAttribute("ref","C1:R1")),new XElement(s+"mergeCell",new XAttribute("ref","C2:R2")),new XElement(s+"mergeCell",new XAttribute("ref","C3:R3"))),new XElement(s+"pageMargins",new XAttribute("left",0.3),new XAttribute("right",0.3),new XAttribute("top",0.5),new XAttribute("bottom",0.5),new XAttribute("header",0.2),new XAttribute("footer",0.2)),new XElement(s+"pageSetup",new XAttribute("orientation","landscape"),new XAttribute("paperSize",3)));
            if(logo is {Length:>0}){
                XNamespace r="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
                sheet.Add(new XElement(s+"drawing",new XAttribute(r+"id","rId1")));
                Write("xl/worksheets/_rels/sheet1.xml.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/drawing" Target="../drawings/drawing1.xml"/></Relationships>""");
                Write("xl/drawings/_rels/drawing1.xml.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="../media/tervox.png"/></Relationships>""");
                Write("xl/drawings/drawing1.xml","""<xdr:wsDr xmlns:xdr="http://schemas.openxmlformats.org/drawingml/2006/spreadsheetDrawing" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><xdr:oneCellAnchor><xdr:from><xdr:col>0</xdr:col><xdr:colOff>47625</xdr:colOff><xdr:row>0</xdr:row><xdr:rowOff>47625</xdr:rowOff></xdr:from><xdr:ext cx="2190750" cy="730250"/><xdr:pic><xdr:nvPicPr><xdr:cNvPr id="1" name="TERVOX logo"/><xdr:cNvPicPr><a:picLocks noChangeAspect="1"/></xdr:cNvPicPr></xdr:nvPicPr><xdr:blipFill><a:blip xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships" r:embed="rId1"/><a:stretch><a:fillRect/></a:stretch></xdr:blipFill><xdr:spPr><a:prstGeom prst="rect"><a:avLst/></a:prstGeom></xdr:spPr></xdr:pic><xdr:clientData/></xdr:oneCellAnchor></xdr:wsDr>""");
                using var image=zip.CreateEntry("xl/media/tervox.png").Open();image.Write(logo);
            }
            Write("xl/worksheets/sheet1.xml",sheet.ToString(SaveOptions.DisableFormatting));
            Write("[Content_Types].xml","""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Default Extension="png" ContentType="image/png"/><Override PartName="/xl/drawings/drawing1.xml" ContentType="application/vnd.openxmlformats-officedocument.drawing+xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
            Write("_rels/.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Write("xl/workbook.xml","""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Ticket Report" sheetId="1" r:id="rId1"/></sheets><calcPr calcMode="auto" fullCalcOnLoad="1"/></workbook>""");
            Write("xl/_rels/workbook.xml.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
            Write("xl/styles.xml","""<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><numFmts count="2"><numFmt numFmtId="164" formatCode="mm/dd/yyyy"/><numFmt numFmtId="165" formatCode="#,##0.###"/></numFmts><fonts count="2"><font><sz val="11"/><name val="Aptos Narrow"/></font><font><b/><sz val="11"/><name val="Aptos Narrow"/><color rgb="FFFFFFFF"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF285779"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="5"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment wrapText="1" vertical="top"/></xf><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment wrapText="1" vertical="center"/></xf><xf numFmtId="164" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="165" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/><xf numFmtId="4" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""");
        }
        return stream.ToArray();
    }
}
