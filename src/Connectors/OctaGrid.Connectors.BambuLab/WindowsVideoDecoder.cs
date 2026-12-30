using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;
using OctaGrid.Extensions.Models.Exceptions;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>Decodes H.264 with the decoder built into Windows.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsVideoDecoder : IVideoDecoder
{
    private const int AllocatesSamples = 0x100;

    private readonly IMFTransform _decoder;
    private Nv12Format? _format;
    private (IMFSample Sample, IMFMediaBuffer Buffer)? _output;
    private long _pictures;
    private bool _stopped;

    /// <exception cref="CameraUnavailableException">This Windows edition has no H.264 decoder.</exception>
    public WindowsVideoDecoder()
    {
        try
        {
            MediaFoundation.Start();
        }
        catch (Exception ex) when (ex is DllNotFoundException or COMException)
        {
            throw NoDecoder();
        }

        IMFTransform? decoder = null;
        try
        {
            decoder = MediaFoundation.CreateTransform(MediaFoundation.H264Decoder);

            // Without low latency, the decoder holds pictures back in case they arrive out of order.
            decoder.GetAttributes(out var attributes);
            attributes.SetUInt32(MediaFoundation.LowLatency, 1);
            MediaFoundation.Release(attributes);

            var input = MediaFoundation.CreateMediaType();
            input.SetGuid(MediaFoundation.MajorType, MediaFoundation.Video);
            input.SetGuid(MediaFoundation.Subtype, MediaFoundation.H264);
            decoder.SetInputType(0, input, 0);
            MediaFoundation.Release(input);
            _decoder = decoder;
            ChooseOutput();
            decoder.ProcessMessage(MediaFoundation.MessageBeginStreaming, 0);
            decoder.ProcessMessage(MediaFoundation.MessageStartOfStream, 0);
        }
        catch
        {
            MediaFoundation.Release(decoder);
            _ = MediaFoundation.MFShutdown();
            throw NoDecoder();
        }
    }

    public byte[]? Decode(ReadOnlySpan<byte> accessUnit, bool wantsPicture)
    {
        try
        {
            var (sample, buffer) = MediaFoundation.CreateSample(accessUnit.Length);
            try
            {
                Fill(buffer, accessUnit);

                // Only the order of the times matters, because pictures are shown as they arrive.
                sample.SetSampleTime(_pictures++ * TimeSpan.TicksPerSecond / 30);
                byte[]? picture = null;
                var result = _decoder.ProcessInput(0, sample, 0);
                if (result == MediaFoundation.NotAccepting)
                {
                    picture = ReadPictures(wantsPicture);
                    result = _decoder.ProcessInput(0, sample, 0);
                }

                Marshal.ThrowExceptionForHR(result);
                return ReadPictures(wantsPicture) ?? picture;
            }
            finally
            {
                MediaFoundation.Release(sample);
                MediaFoundation.Release(buffer);
            }
        }
        catch (COMException)
        {
            throw new CameraUnavailableException("The printer's video could not be decoded.");
        }
    }

    public void Dispose()
    {
        if (_stopped)
        {
            return;
        }

        _stopped = true;
        ReleaseOutput();
        MediaFoundation.Release(_decoder);
        _ = MediaFoundation.MFShutdown();
    }

    private static CameraUnavailableException NoDecoder() =>
        new("Windows has no H.264 decoder. On an N edition, install the Media Feature Pack.");

    private static unsafe void Fill(IMFMediaBuffer buffer, ReadOnlySpan<byte> content)
    {
        buffer.Lock(out var data, out var size, out _);
        try
        {
            content.CopyTo(new Span<byte>((void*)data, size));
        }
        finally
        {
            buffer.Unlock();
        }

        buffer.SetCurrentLength(content.Length);
    }

    // Drains every picture that is ready and converts only the newest.
    private unsafe byte[]? ReadPictures(bool wantsPicture)
    {
        byte[]? picture = null;
        while (true)
        {
            _output ??= CreateOutput();
            var (sample, buffer) = _output.Value;
            buffer.SetCurrentLength(0);
            var pointer = (nint)ComInterfaceMarshaller<IMFSample>.ConvertToUnmanaged(sample);
            var data = new OutputData { Sample = pointer };
            int result;
            try
            {
                result = _decoder.ProcessOutput(0, 1, ref data, out _);
            }
            finally
            {
                Marshal.Release(pointer);
                if (data.Events != 0)
                {
                    Marshal.Release(data.Events);
                }
            }

            switch (result)
            {
                case MediaFoundation.NeedMoreInput:
                    return picture;
                case MediaFoundation.StreamChange:
                    ReleaseOutput();
                    ChooseOutput();
                    continue;
            }

            Marshal.ThrowExceptionForHR(result);
            if (!wantsPicture || _format is not { } format)
            {
                continue;
            }

            buffer.Lock(out var pixels, out _, out var length);
            try
            {
                picture = VideoPicture.Encode(new ReadOnlySpan<byte>((void*)pixels, length), format);
            }
            finally
            {
                buffer.Unlock();
            }
        }
    }

    private (IMFSample Sample, IMFMediaBuffer Buffer) CreateOutput()
    {
        _decoder.GetOutputStreamInfo(0, out var info);

        // Without a graphics device, the Windows decoder expects the caller to allocate the samples.
        return (info.Flags & AllocatesSamples) == 0
            ? MediaFoundation.CreateSample(info.Size)
            : throw new CameraUnavailableException("The printer's video could not be decoded.");
    }

    // The size is known only after the decoder has read the stream's parameters. It then requests a new output type.
    private void ChooseOutput()
    {
        for (var index = 0; ; index++)
        {
            var result = _decoder.GetOutputAvailableType(0, index, out var type);
            if (result == MediaFoundation.NoMoreTypes || type is null)
            {
                throw new CameraUnavailableException("The printer's video could not be decoded.");
            }

            Marshal.ThrowExceptionForHR(result);
            try
            {
                if (type.GetGuid(MediaFoundation.Subtype, out var subtype) < 0 || subtype != MediaFoundation.Nv12)
                {
                    continue;
                }

                _decoder.SetOutputType(0, type, 0);
                _format = ReadFormat(type);
                return;
            }
            finally
            {
                MediaFoundation.Release(type);
            }
        }
    }

    private static Nv12Format? ReadFormat(IMFMediaType type)
    {
        if (type.GetUInt64(MediaFoundation.FrameSize, out var size) < 0)
        {
            return null;
        }

        var codedWidth = (int)(size >> 32);
        var codedHeight = (int)size;
        var (width, height) = (codedWidth, codedHeight);

        // The visible area as an MFVideoArea: two fixed-point offsets, then the size. The coded size is a multiple of
        // 16, so 1080 rows arrive as 1088.
        var area = new byte[16];
        if (type.GetBlob(MediaFoundation.DisplayAperture, area, area.Length, out var length) >= 0 && length == area.Length)
        {
            width = BinaryPrimitives.ReadInt32LittleEndian(area.AsSpan(8));
            height = BinaryPrimitives.ReadInt32LittleEndian(area.AsSpan(12));
        }

        var stride = type.GetUInt32(MediaFoundation.DefaultStride, out var named) >= 0 && named > 0 ? named : codedWidth;
        var isBt601 = type.GetUInt32(MediaFoundation.YuvMatrix, out var matrix) >= 0 && matrix != 0 ? matrix == 2 : codedHeight < 720;
        var isFullRange = type.GetUInt32(MediaFoundation.NominalRange, out var range) >= 0 && range == 1;
        return new Nv12Format(width, height, stride, codedHeight, isBt601, isFullRange);
    }

    private void ReleaseOutput()
    {
        if (_output is { } output)
        {
            MediaFoundation.Release(output.Sample);
            MediaFoundation.Release(output.Buffer);
            _output = null;
        }
    }
}
