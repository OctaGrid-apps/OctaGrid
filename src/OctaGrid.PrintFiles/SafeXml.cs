using System.Xml;
using System.Xml.Linq;

namespace OctaGrid.PrintFiles;

internal static class SafeXml
{
    /// <summary>The document, or null when it is not valid XML. A DTD is refused, so no entity is ever expanded.</summary>
    public static XDocument? Load(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
