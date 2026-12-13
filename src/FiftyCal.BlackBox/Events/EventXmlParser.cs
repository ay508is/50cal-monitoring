using System.Xml.Linq;

namespace FiftyCal.BlackBox.Events;

/// <summary>Parses the XML of a Windows event. Kept separate from the Windows API so it can be tested on any OS.</summary>
public static class EventXmlParser
{
    /// <summary>Extracts EventData/Data (named or positional) and UserData fields from the event XML.</summary>
    public static Dictionary<string, string> ParseData(string xml, string? provider, int id)
    {
        var data = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        XDocument doc;
        try { doc = XDocument.Parse(xml); } catch (System.Xml.XmlException) { return data; }

        XNamespace ns = "http://schemas.microsoft.com/win/2004/08/events/event";
        var eventData = doc.Root?.Element(ns + "EventData");
        if (eventData is not null)
        {
            var positional = provider switch
            {
                "Application Error" when id == 1000 => EventCatalog.AppErrorFieldOrder,
                "Windows Error Reporting" when id == 1001 => EventCatalog.WerFieldOrder,
                _ => null,
            };
            var i = 0;
            foreach (var d in eventData.Elements(ns + "Data"))
            {
                var name = (string?)d.Attribute("Name");
                if (string.IsNullOrEmpty(name))
                    name = positional is not null && i < positional.Length ? positional[i] : $"param{i + 1}";
                data[name] = d.Value;
                i++;
            }
        }

        var userData = doc.Root?.Element(ns + "UserData");
        if (userData is not null)
            foreach (var leaf in userData.Descendants().Where(e => !e.HasElements))
                data.TryAdd(leaf.Name.LocalName, leaf.Value);

        return data;
    }
}
