using System.Security.Cryptography.X509Certificates;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Tells whether a host is the printer with a given serial number, before the access code is sent to it: for a session,
/// the host at an announced address; for a connection test, the host at the entered one. The printer's certificate
/// names its serial number (CN). Its issuing CA is not sent with it, so the chain cannot be checked, and a certificate
/// made to name the serial passes. <see cref="BambuCertificates"/> therefore also compares the certificate's key once
/// one is remembered; this check covers the first connection.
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
