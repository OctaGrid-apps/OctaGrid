using FluentFTP;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>An FTPS client that checks the printer's certificate during the handshake, before it signs in.</summary>
internal sealed class BambuFtpClient : AsyncFtpClient
{
    private readonly BambuCertificates _certificates;

    public BambuFtpClient(string host, string accessCode, BambuCertificates certificates, FtpConfig config)
        : base(host, BambuFtps.Username, accessCode, BambuFtps.Port, config)
    {
        _certificates = certificates;
        ValidateCertificate += (_, e) =>
        {
            Refusal = certificates.RefuseFiles(BambuCertificates.KeyOf(e.Certificate));
            e.Accept = Refusal is null;
        };
    }

    /// <summary>Why the last certificate was not accepted, or null.</summary>
    public string? Refusal { get; private set; }

    /// <summary>Reads the remembered certificates, which the handshake cannot wait for. Call it before connecting.</summary>
    public Task PrepareAsync(CancellationToken cancellationToken) => _certificates.LoadAsync(cancellationToken);
}
