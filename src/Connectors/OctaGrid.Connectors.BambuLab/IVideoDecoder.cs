namespace OctaGrid.Connectors.BambuLab;

/// <summary>Decodes H.264 video into pictures. Not thread-safe.</summary>
internal interface IVideoDecoder : IDisposable
{
    /// <summary>Decodes the next access unit of the stream.</summary>
    /// <param name="accessUnit">The data of one picture, in the byte stream format with start codes.</param>
    /// <param name="wantsPicture">Whether to return the picture. The data is decoded either way, because later pictures depend on it.</param>
    /// <returns>The picture as a JPEG, or null when none is requested or complete yet.</returns>
    byte[]? Decode(ReadOnlySpan<byte> accessUnit, bool wantsPicture);
}
