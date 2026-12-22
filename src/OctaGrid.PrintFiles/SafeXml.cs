using System.Xml;
using System.Xml.Linq;

namespace OctaGrid.PrintFiles;

internal static class SafeXml
{
    /// <summary>
    /// The document, or null when it is not valid XML or is nested deeper than <see cref="PrintFileLimits.MaxXmlDepth"/>.
    /// A DTD is refused, so no entity is ever expanded.
    /// </summary>
    public static XDocument? Load(byte[] content)
    {
        try
        {
            // A pass of its own, because XDocument has no depth limit and building the document is what gets slow.
            using (var depths = CreateReader(content))
            {
                while (depths.Read())
                {
                    // Depth counts from 0.
                    if (depths.NodeType == XmlNodeType.Element && depths.Depth >= PrintFileLimits.MaxXmlDepth)
                    {
                        return null;
                    }
                }
            }

            using var reader = CreateReader(content);
            return XDocument.Load(reader);
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static XmlReader CreateReader(byte[] content) =>
        XmlReader.Create(
            new MemoryStream(content, writable: false),
            new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, CloseInput = true });
}
