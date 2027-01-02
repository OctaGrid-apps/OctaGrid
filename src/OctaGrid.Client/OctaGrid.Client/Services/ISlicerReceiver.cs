namespace OctaGrid.Client.Services;

/// <summary>
/// Takes uploads from slicers on this computer. It follows the client settings: whether it is on, and its port.
/// </summary>
public interface ISlicerReceiver
{
    /// <summary>Raised on any thread when <see cref="Status"/> changed.</summary>
    event EventHandler? StatusChanged;

    SlicerReceiverStatus Status { get; }

    /// <summary>Replaces the API key. Slicers that send the old one are refused from then on.</summary>
    Task RenewApiKeyAsync(CancellationToken cancellationToken);
}

/// <summary>What the receiver is doing. All null while it is off.</summary>
public sealed record SlicerReceiverStatus
{
    public static SlicerReceiverStatus Off { get; } = new();

    /// <summary>The address to enter in the slicer; null while nothing is listening.</summary>
    public string? Address { get; init; }

    /// <summary>The key to enter in the slicer. A secret: never logged.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Why it does not listen although it is on.</summary>
    public string? Error { get; init; }

    // The generated text would contain the key.
    public override string ToString() => Error ?? Address ?? "Off";
}
