using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// Tells whether the host at an announced address is the printer a session belongs to, before the access code is sent
/// to it. The printer's certificate names its serial number (CN), and its issuing CA is not sent with it, so the chain
/// cannot be checked: the certificate a session already met at the printer is the stronger proof, when there is one.
/// </summary>
internal static class BambuIdentity
{
    /// <summary>The fingerprint a session keeps of the certificate it met, to compare later ones with.</summary>
    public static string? Fingerprint(X509Certificate? certificate) =>
        certificate?.GetCertHashString(HashAlgorithmName.SHA256);

    /// <summary>
    /// True when <paramref name="certificate"/> names <paramref name="serial"/> and, if the session met the printer
    /// before, is the certificate it met (<paramref name="known"/>).
    /// </summary>
    public static bool IsPrinter(X509Certificate? certificate, string serial, string? known)
    {
        if (certificate is null)
        {
            return false;
        }

        if (known is not null)
        {
            return string.Equals(Fingerprint(certificate), known, StringComparison.OrdinalIgnoreCase);
        }

        using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        return string.Equals(loaded.GetNameInfo(X509NameType.SimpleName, forIssuer: false), serial, StringComparison.Ordinal);
    }
}
