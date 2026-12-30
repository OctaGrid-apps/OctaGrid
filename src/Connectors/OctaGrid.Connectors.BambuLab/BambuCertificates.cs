using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OctaGrid.Extensions.Models;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// The certificates one printer is known by. A printer's certificate cannot be checked against a public authority, so
/// the key it shows on the first accepted login is remembered, and later connections must show the same one before the
/// access code is sent. Another key waits in <see cref="Conditions"/> until the user trusts it.
/// </summary>
internal sealed class BambuCertificates
{
    public const string ConditionCode = "certificate.changed";
    public const string FilesConditionCode = "certificate.changed.files";

    internal const string FileName = "trusted-certificates.json";

    private const string ChangedMessage =
        "The printer shows a different certificate than before, so OctaGrid did not sign in. If you expect this, open the printer's settings and choose \"Trust new certificate\".";
    private const string UnreadableMessage =
        "OctaGrid cannot read the certificate it remembered for this printer, so it did not sign in. Open the printer's settings and choose \"Trust new certificate\".";
    // The user already has the settings open, and they offer the button only after a session was refused.
    private const string TestHint =
        " Check the address. If it is right, save the settings and choose \"Trust new certificate\" once OctaGrid has tried to connect.";
    private const string TestChangedMessage =
        "The printer at this address shows a different certificate than the one OctaGrid remembered, so it did not sign in." + TestHint;
    private const string TestUnreadableMessage =
        "OctaGrid cannot read the certificate it remembered for this printer, so it did not sign in." + TestHint;
    private const string FilesChangedMessage =
        "The printer's file server shows a certificate OctaGrid does not know, so its files are unavailable. If you expect this, open the printer's settings and choose \"Trust new certificate\".";
    private const string FilesBeforeConnectionMessage =
        "OctaGrid has to connect to the printer before it can use its files. Try again when the printer is connected.";

    // A connection test reads the file of a printer whose session may be storing it, and Windows refuses to replace an
    // open file. The files are tiny, so one lock for all printers will do.
    private static readonly SemaphoreSlim FileAccess = new(1, 1);

    private readonly Func<string>? _directory;
    private readonly Lock _gate = new();
    private readonly ILogger _logger;

    // Lets one read or change of the file run at a time. The handshakes only take _gate, so they never wait for the disk.
    private readonly SemaphoreSlim _storage = new(1, 1);
    private bool _closed;
    private bool _loaded;
    private Pins? _pins;
    private Pending? _pending;
    private string? _pendingFiles;
    private bool _unsaved;

    /// <param name="directory">The printer's own folder, or null to remember nothing beyond this session.</param>
    public BambuCertificates(Func<string>? directory = null, ILogger? logger = null)
    {
        _directory = directory;
        _logger = logger ?? NullLogger.Instance;
        _loaded = directory is null;
    }

    /// <summary>What waits for the user changed. Raised on the thread of the connection that found it.</summary>
    public event Action? Changed;

    /// <summary>What waits for the user's decision, as conditions of the printer.</summary>
    public IReadOnlyList<PrinterCondition> Conditions
    {
        get
        {
            lock (_gate)
            {
                var conditions = new List<PrinterCondition>(2);
                if (_pending is { } pending)
                {
                    conditions.Add(new PrinterCondition(ConditionCode, PrinterSeverity.Error, pending.Message)
                    {
                        IdentityToTrust = pending.Key,
                    });
                }

                if (_pendingFiles is { } files)
                {
                    conditions.Add(new PrinterCondition(FilesConditionCode, PrinterSeverity.Error, FilesChangedMessage)
                    {
                        IdentityToTrust = FilesIdentity(files),
                    });
                }

                return conditions;
            }
        }
    }

    /// <summary>Why a connection test did not sign in, or null when the certificate was not the reason.</summary>
    public string? TestRefusal
    {
        get
        {
            lock (_gate)
            {
                return _pending is null ? null : _loaded ? TestChangedMessage : TestUnreadableMessage;
            }
        }
    }

    /// <summary>
    /// What the user trusts for the files only. It differs from the key alone, so an approval of the file server never
    /// counts for the connection when that shows the same key by then.
    /// </summary>
    public static string FilesIdentity(string key) => $"File server {key}";

    /// <summary>The SHA-256 of a certificate's public key: it stays the same when a certificate is renewed with its key.</summary>
    public static string? KeyOf(X509Certificate? certificate)
    {
        if (certificate is null)
        {
            return null;
        }

        try
        {
            using var loaded = X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
            return Convert.ToHexString(SHA256.HashData(loaded.PublicKey.ExportSubjectPublicKeyInfo()));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Whether the access code may go to a host that shows <paramref name="key"/> on the printer's MQTT port.</summary>
    /// <param name="key">The host's key.</param>
    /// <param name="host">The host's address.</param>
    /// <param name="announced">The host is where the printer announced itself, not its saved address.</param>
    /// <param name="namesPrinter">The certificate names the printer's serial number.</param>
    public bool AcceptConnection(string? key, string host, bool announced, bool namesPrinter)
    {
        bool accepted;
        lock (_gate)
        {
            if (key is null)
            {
                return false;
            }

            var before = _pending;
            accepted = _loaded && (_pins is null || _pins.Mqtt == key);
            if (accepted)
            {
                _pending = null;
            }
            else
            {
                // Attempts can alternate between two hosts. The one that names the printer is the one to ask about.
                var isAskedAbout = _pending is not { } waiting
                    || waiting.Host == host
                    || (namesPrinter && !waiting.NamesPrinter)
                    || (!announced && namesPrinter == waiting.NamesPrinter);
                var message = _loaded ? ChangedMessage : UnreadableMessage;
                _pending = isAskedAbout ? new Pending(key, host, namesPrinter, message) : _pending! with { Message = message };
            }

            if (before == _pending)
            {
                return accepted;
            }
        }

        Changed?.Invoke();
        return accepted;
    }

    /// <summary>
    /// Reads what is remembered, unless that succeeded before. Call it before each handshake: a file that could not be
    /// opened may only have been locked. While it cannot be read, no certificate is accepted.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        await _storage.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_loaded)
            {
                return;
            }

            var pins = await ReadAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _pins = pins;
                _loaded = true;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(ex, "The remembered certificates of a Bambu printer cannot be read");
        }
        finally
        {
            _storage.Release();
        }
    }

    /// <summary>Remembers the key of the first host that accepted the access code. Does nothing when one is remembered.</summary>
    /// <exception cref="StorageUnavailableException">The key could not be stored. It is still required for this session.</exception>
    public async Task RememberFirstAsync(string key, CancellationToken cancellationToken)
    {
        await _storage.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Pins pins;
            lock (_gate)
            {
                if (_loaded && _pins is null)
                {
                    _pins = new Pins(key, null);
                    _unsaved = true;
                }

                if (!_unsaved)
                {
                    return;
                }

                pins = _pins!;
            }

            await SaveAsync(pins, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _storage.Release();
        }
    }

    /// <summary>
    /// Why the access code must not go to a host that shows <paramref name="key"/> on the printer's FTPS port, or null
    /// when it may. The connection to the printer must have been trusted first, because that is what the key is
    /// compared with.
    /// </summary>
    public string? RefuseFiles(string? key)
    {
        string? refusal;
        lock (_gate)
        {
            var before = _pendingFiles;
            if (key is null || !_loaded || _pins is null)
            {
                return FilesBeforeConnectionMessage;
            }

            if (key == _pins.Mqtt || key == _pins.Ftps)
            {
                _pendingFiles = null;
                refusal = null;
            }
            else if (_pending is not null)
            {
                return ChangedMessage;
            }
            else
            {
                _pendingFiles = key;
                refusal = FilesChangedMessage;
            }

            if (before == _pendingFiles)
            {
                return refusal;
            }
        }

        Changed?.Invoke();
        return refusal;
    }

    /// <summary>
    /// Whether <paramref name="key"/> is already remembered for the printer. Intended for ports whose key the user is
    /// not asked about: an unknown key is refused, and nothing waits for a decision.
    /// </summary>
    public bool IsRemembered(string? key)
    {
        lock (_gate)
        {
            return key is not null && _loaded && _pins is not null && (key == _pins.Mqtt || key == _pins.Ftps);
        }
    }

    /// <summary>Trusts what waits for the user's decision, and only that.</summary>
    /// <param name="identity">The <see cref="PrinterCondition.IdentityToTrust"/> the user was shown.</param>
    /// <param name="cancellationToken">Cancels the decision before it is stored.</param>
    /// <returns>The host to connect to again, or null when only the files waited.</returns>
    /// <exception cref="ValidationException">It is not waiting, or the session has ended.</exception>
    /// <exception cref="StorageUnavailableException">The decision could not be stored, so it does not hold.</exception>
    public async Task<string?> TrustAsync(string identity, CancellationToken cancellationToken)
    {
        string? host = null;
        await _storage.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closed)
            {
                throw new ValidationException("identity", "The printer is connecting again. Check the certificate it shows then.");
            }

            Pins pins;
            string key;
            lock (_gate)
            {
                if (_pending is { } pending && pending.Key == identity)
                {
                    key = pending.Key;
                    pins = new Pins(key, _pins?.Ftps);
                    host = pending.Host;
                }
                else if (_pendingFiles is { } files && FilesIdentity(files) == identity && _pins is { } known)
                {
                    key = files;
                    pins = known with { Ftps = key };
                }
                else
                {
                    throw new ValidationException("identity", "The printer no longer shows this certificate. Check the one it shows now.");
                }
            }

            await SaveAsync(pins, cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _pins = pins;
                _loaded = true;

                // Another certificate can have appeared while this one was stored. It still waits for the user.
                if (host is not null && _pending?.Key == key)
                {
                    _pending = null;
                }

                if (host is not null || _pendingFiles == key)
                {
                    _pendingFiles = null;
                }
            }
        }
        finally
        {
            _storage.Release();
        }

        Changed?.Invoke();
        return host;
    }

    /// <summary>
    /// Waits for an approval that is being stored and refuses later ones. The printer's next session reads the file only
    /// once, so nothing may change it after this session ended.
    /// </summary>
    public async Task CloseAsync()
    {
        await _storage.WaitAsync().ConfigureAwait(false);
        _closed = true;
        _storage.Release();
    }

    private async Task<Pins?> ReadAsync(CancellationToken cancellationToken)
    {
        string text;
        var path = Path.Combine(_directory!(), FileName);
        await FileAccess.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        finally
        {
            FileAccess.Release();
        }

        return JsonSerializer.Deserialize<Pins>(text) is { } pins && IsKey(pins.Mqtt) && (pins.Ftps is null || IsKey(pins.Ftps))
            ? pins
            : throw new JsonException("The file does not hold certificate keys.");
    }

    private async Task SaveAsync(Pins pins, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_directory is not null)
        {
            try
            {
                var path = Path.Combine(_directory(), FileName);
                var temporary = path + ".tmp";
                await FileAccess.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(pins), cancellationToken).ConfigureAwait(false);
                    File.Move(temporary, path, overwrite: true);
                }
                finally
                {
                    FileAccess.Release();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "The certificates of a Bambu printer could not be stored");
                throw new StorageUnavailableException("OctaGrid could not store the printer's certificate. Check that the disk has free space, then try again.");
            }
        }

        _unsaved = false;
    }

    private static bool IsKey(string? text) =>
        text is { Length: SHA256.HashSizeInBytes * 2 } && text.All(char.IsAsciiHexDigitUpper);

    private sealed record Pins(string Mqtt, string? Ftps);

    private sealed record Pending(string Key, string Host, bool NamesPrinter, string Message);
}
