namespace OctaGrid.Client.Services;

/// <summary>The files in the <see cref="ISlicerInbox"/> changed. Sent on the UI thread.</summary>
public sealed record SlicerInboxChanged;

/// <summary>The status of the <see cref="ISlicerReceiver"/> changed. Sent on the UI thread.</summary>
public sealed record SlicerReceiverChanged;
