using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Agent.Core.Link;

/// <summary>Bounds how many temporary files transfers keep at once and how much room these take together.</summary>
internal sealed class TransferRoom
{
    /// <summary>The most transfers kept at once, in one direction.</summary>
    public const int MaxTransfers = 8;

    /// <summary>The most bytes the transfers of one direction may take together.</summary>
    public const long MaxBytes = 4L * 1024 * 1024 * 1024;

    private readonly string _field;
    private readonly Lock _gate = new();
    private long _bytes;
    private int _transfers;

    /// <param name="field">What a refused request was about, for the error.</param>
    public TransferRoom(string field)
    {
        _field = field;
    }

    /// <summary>Takes a place for one transfer; dispose it once the agent is done with its file.</summary>
    /// <param name="bytes">The size when it is known, so what does not fit is refused before it is sent.</param>
    /// <exception cref="ValidationException">Too many transfers run already, or there is no room for this one.</exception>
    public Place Take(long bytes)
    {
        lock (_gate)
        {
            if (_transfers >= MaxTransfers)
            {
                throw new ValidationException(_field, "The agent is busy with other files. Try again when they are done.");
            }

            RequireRoom(bytes);
            _transfers++;
            _bytes += bytes;
            return new Place(this, bytes);
        }
    }

    private void RequireRoom(long bytes)
    {
        if (_bytes + bytes > MaxBytes)
        {
            throw new ValidationException(_field, "The agent has no room for this file while it handles others. Try again when they are done.");
        }
    }

    /// <summary>The room one transfer takes.</summary>
    public sealed class Place : IDisposable
    {
        private readonly TransferRoom _room;
        private long _bytes;
        private bool _released;

        internal Place(TransferRoom room, long bytes)
        {
            _room = room;
            _bytes = bytes;
        }

        /// <summary>Makes sure there is room for a file of this size.</summary>
        /// <exception cref="ValidationException">There is not.</exception>
        public void GrowTo(long bytes)
        {
            lock (_room._gate)
            {
                if (bytes > _bytes)
                {
                    _room.RequireRoom(bytes - _bytes);
                    _room._bytes += bytes - _bytes;
                    _bytes = bytes;
                }
            }
        }

        public void Dispose()
        {
            lock (_room._gate)
            {
                if (!_released)
                {
                    _released = true;
                    _room._bytes -= _bytes;
                    _room._transfers--;
                }
            }
        }
    }
}
