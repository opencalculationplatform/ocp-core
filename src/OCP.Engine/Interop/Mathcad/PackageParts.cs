using System.Xml;
using System.Xml.Linq;

namespace OCP.Engine.Interop.Mathcad;

/// <summary>
/// Reading the parts of Office-style packages (Excel workbooks, Mathcad worksheets) safely: no part
/// larger than <see cref="MaxPartBytes"/>, and XML read without DTDs or external entities.
/// </summary>
public static class PackageParts
{
    /// <summary>The largest part read from a package.</summary>
    public const long MaxPartBytes = 64L * 1024 * 1024;

    /// <summary>An XML part, read without DTDs or external entities.</summary>
    public static XDocument LoadXml(byte[] bytes)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxPartBytes };
        using var reader = XmlReader.Create(new MemoryStream(bytes), settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
    }
}
