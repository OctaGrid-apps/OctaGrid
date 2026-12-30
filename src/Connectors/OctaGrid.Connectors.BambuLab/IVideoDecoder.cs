namespace OctaGrid.Connectors.BambuLab;

/// <summary>Turns H.264 video into pictures. Used by one caller at a time.</summary>
internal interface IVideoDecoder : IDisposable
{
    /// <summary>Decodes the next piece of the stream.</summary>
    /// <param name="accessUnit">One picture's data, in the byte stream format with start codes.</param>
    /// <param name="wantsPicture">Whether to return the picture. The data is decoded either way: later pictures build on it.</param>
    /// <returns>The picture as a JPEG, or null when none is wanted or complete yet.</returns>
    byte[]? Decode(ReadOnlySpan<byte> accessUnit, bool wantsPicture);
}
