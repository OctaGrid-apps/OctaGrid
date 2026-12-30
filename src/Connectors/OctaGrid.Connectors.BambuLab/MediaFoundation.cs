using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace OctaGrid.Connectors.BambuLab;

/// <summary>
/// The part of Windows Media Foundation that decodes video. The methods of each interface stand in the order of
/// mfobjects.h and mftransform.h, which is how they are called; those not used only hold their place.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class MediaFoundation
{
    public const int NeedMoreInput = unchecked((int)0xC00D6D72);
    public const int NoMoreTypes = unchecked((int)0xC00D36B9);
    public const int NotAccepting = unchecked((int)0xC00D36B5);
    public const int StreamChange = unchecked((int)0xC00D6D61);

    public const int MessageBeginStreaming = 0x10000000;
    public const int MessageStartOfStream = 0x10000003;

    public static readonly Guid H264Decoder = new("62CE7E72-4C71-4D20-B15D-452831A87D9D");
    public static readonly Guid Video = new("73646976-0000-0010-8000-00AA00389B71");
    public static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    public static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");

    public static readonly Guid MajorType = new("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F");
    public static readonly Guid Subtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    public static readonly Guid FrameSize = new("1652C33D-D6B2-4012-B834-72030849A37D");
    public static readonly Guid DefaultStride = new("644B4E48-1E02-4516-B0EB-C01CA9D49AC6");
    public static readonly Guid DisplayAperture = new("D7388766-18FE-48C6-A177-EE894867C8C4");
    public static readonly Guid YuvMatrix = new("3E23D450-2C75-4D25-A00E-B91670D12327");
    public static readonly Guid NominalRange = new("C21B8EE5-B956-4071-8DAF-325EDF5CAB11");
    public static readonly Guid LowLatency = new("9C27891A-ED7A-40E1-88E8-B22727A024EE");

    private const int InProcess = 1;
    private const int Version = 0x00020070;
    private const int WithoutSockets = 1;

    [LibraryImport("mfplat.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFStartup(int version, int flags);

    [LibraryImport("mfplat.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int MFShutdown();

    [LibraryImport("mfplat.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFCreateMediaType([MarshalUsing(typeof(UniqueComInterfaceMarshaller<IMFMediaType>))] out IMFMediaType type);

    [LibraryImport("mfplat.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFCreateSample([MarshalUsing(typeof(UniqueComInterfaceMarshaller<IMFSample>))] out IMFSample sample);

    [LibraryImport("mfplat.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MFCreateMemoryBuffer(int length, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IMFMediaBuffer>))] out IMFMediaBuffer buffer);

    [LibraryImport("ole32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int CoCreateInstance(
        in Guid type, nint outer, int context, in Guid contract, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IMFTransform>))] out IMFTransform transform);

    public static void Start() => Marshal.ThrowExceptionForHR(MFStartup(Version, WithoutSockets));

    public static IMFTransform CreateTransform(Guid type)
    {
        Marshal.ThrowExceptionForHR(CoCreateInstance(type, 0, InProcess, typeof(IMFTransform).GUID, out var transform));
        return transform;
    }

    public static IMFMediaType CreateMediaType()
    {
        Marshal.ThrowExceptionForHR(MFCreateMediaType(out var type));
        return type;
    }

    /// <summary>A sample with one buffer of its own.</summary>
    public static (IMFSample Sample, IMFMediaBuffer Buffer) CreateSample(int length)
    {
        Marshal.ThrowExceptionForHR(MFCreateMemoryBuffer(length, out var buffer));
        Marshal.ThrowExceptionForHR(MFCreateSample(out var sample));
        sample.AddBuffer(buffer);
        return (sample, buffer);
    }

    /// <summary>Lets go of an object now. The garbage collector does not see how much memory it holds.</summary>
    public static void Release(object? instance) => (instance as ComObject)?.FinalRelease();
}

[StructLayout(LayoutKind.Sequential)]
internal struct OutputStreamInfo
{
    public int Flags;
    public int Size;
    public int Alignment;
}

[StructLayout(LayoutKind.Sequential)]
internal struct OutputData
{
    public int StreamId;
    public nint Sample;
    public int Status;
    public nint Events;
}

[GeneratedComInterface]
[Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3")]
internal partial interface IMFAttributes
{
    void GetItem();

    void GetItemType();

    void CompareItem();

    void Compare();

    [PreserveSig]
    int GetUInt32(in Guid key, out int value);

    [PreserveSig]
    int GetUInt64(in Guid key, out long value);

    void GetDouble();

    [PreserveSig]
    int GetGuid(in Guid key, out Guid value);

    void GetStringLength();

    void GetString();

    void GetAllocatedString();

    void GetBlobSize();

    [PreserveSig]
    int GetBlob(in Guid key, [Out, MarshalUsing(CountElementName = nameof(size))] byte[] value, int size, out int length);

    void GetAllocatedBlob();

    void GetUnknown();

    void SetItem();

    void DeleteItem();

    void DeleteAllItems();

    void SetUInt32(in Guid key, int value);

    void SetUInt64(in Guid key, long value);

    void SetDouble();

    void SetGuid(in Guid key, in Guid value);

    void SetString();

    void SetBlob();

    void SetUnknown();

    void LockStore();

    void UnlockStore();

    void GetCount();

    void GetItemByIndex();

    void CopyAllItems();
}

[GeneratedComInterface]
[Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555")]
internal partial interface IMFMediaType : IMFAttributes;

[GeneratedComInterface]
[Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4")]
internal partial interface IMFSample : IMFAttributes
{
    void GetSampleFlags();

    void SetSampleFlags();

    void GetSampleTime();

    void SetSampleTime(long time);

    void GetSampleDuration();

    void SetSampleDuration();

    void GetBufferCount();

    void GetBufferByIndex();

    void ConvertToContiguousBuffer();

    void AddBuffer(IMFMediaBuffer buffer);
}

[GeneratedComInterface]
[Guid("045FA593-8799-42B8-BC8D-8968C6453507")]
internal partial interface IMFMediaBuffer
{
    void Lock(out nint data, out int maxLength, out int length);

    void Unlock();

    void GetCurrentLength();

    void SetCurrentLength(int length);
}

[GeneratedComInterface]
[Guid("BF94C121-5B05-4E6F-8000-BA598961414D")]
internal partial interface IMFTransform
{
    void GetStreamLimits();

    void GetStreamCount();

    void GetStreamIds();

    void GetInputStreamInfo();

    void GetOutputStreamInfo(int stream, out OutputStreamInfo info);

    void GetAttributes([MarshalUsing(typeof(UniqueComInterfaceMarshaller<IMFAttributes>))] out IMFAttributes attributes);

    void GetInputStreamAttributes();

    void GetOutputStreamAttributes();

    void DeleteInputStream();

    void AddInputStreams();

    void GetInputAvailableType();

    [PreserveSig]
    int GetOutputAvailableType(int stream, int index, [MarshalUsing(typeof(UniqueComInterfaceMarshaller<IMFMediaType>))] out IMFMediaType? type);

    void SetInputType(int stream, IMFMediaType type, int flags);

    void SetOutputType(int stream, IMFMediaType type, int flags);

    void GetInputCurrentType();

    void GetOutputCurrentType();

    void GetInputStatus();

    void GetOutputStatus();

    void SetOutputBounds();

    void ProcessEvent();

    void ProcessMessage(int message, nint parameter);

    [PreserveSig]
    int ProcessInput(int stream, IMFSample sample, int flags);

    [PreserveSig]
    int ProcessOutput(int flags, int count, ref OutputData data, out int status);
}
