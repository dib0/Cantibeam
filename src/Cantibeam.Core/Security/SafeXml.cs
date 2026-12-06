using System.Xml;
using System.Xml.Linq;

namespace Cantibeam.Core.Security;

/// <summary>XML loading with DTDs and external entities disabled (no XXE, no billion laughs).</summary>
public static class SafeXml
{
    public static XmlReaderSettings Settings(bool async = true) => new()
    {
        Async = async,
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 1024,
        MaxCharactersInDocument = 512L * 1024 * 1024,
        IgnoreComments = true,
        IgnoreProcessingInstructions = true,
    };

    public static async Task<XDocument> LoadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var reader = XmlReader.Create(stream, Settings());
        return await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, cancellationToken).ConfigureAwait(false);
    }
}
