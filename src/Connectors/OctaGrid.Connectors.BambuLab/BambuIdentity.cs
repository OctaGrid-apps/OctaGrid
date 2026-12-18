using System.Security.Cryptography.X509Certificates;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Tells whether the host at an announced address is the printer a session belongs to, before the access code is sent
/// to it. The printer's certificate names its serial number (CN). Its issuing CA is not sent with it, so the chain
/// cannot be checked, and a certificate made to name the serial passes: this is no stronger than the saved address,
/// where any certificate is accepted, but it keeps the access code from other devices that take over an address.
/// </summary>
internal static class BambuIdentity
{
    /// <summary>True when <paramref name="certificate"/> names <paramref name="serial"/>.</summary>
    public static bool IsPrinter(X509Certificate? certificate, string serial)
    {
        if (certificate is null)
        {
            return false;
        }

        using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return string.Equals(loaded.GetNameInfo(X509NameType.SimpleName, forIssuer: false), serial, StringComparison.Ordinal);
    }
}
