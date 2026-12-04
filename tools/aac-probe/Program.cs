using System.Runtime.InteropServices;

// Windows' own AAC encoder (Media Foundation) asked to take the protocol's format, and others for comparison.
Check(MF.MFStartup(0x00020070, 0), "MFStartup");
Console.WriteLine($"Windows {Environment.OSVersion.Version}");
var aac = new Guid(0x00001610, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
var pcm = new Guid(0x00000001, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
var audio = new Guid(0x73647561, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
var encoderCategory = new Guid(0x91c64bd0, 0xf91e, 0x4d8c, 0x92, 0x76, 0xdb, 0x24, 0x82, 0x79, 0xd9, 0x75);
var outInfo = new MF.RegisterTypeInfo { Major = audio, Sub = aac };
Check(MF.MFTEnumEx(encoderCategory, 0x00000001 | 0x00000040, IntPtr.Zero, ref outInfo, out IntPtr activates, out uint count), "MFTEnumEx");
Console.WriteLine($"AAC encoders found: {count}");
if (count == 0) { return; }
IntPtr first = Marshal.ReadIntPtr(activates);
var activate = (MF.IMFActivate)Marshal.GetObjectForIUnknown(first);
Guid transformId = typeof(MF.IMFTransform).GUID;
Check(activate.ActivateObject(ref transformId, out object transformObject), "ActivateObject");
var transform = (MF.IMFTransform)transformObject;

foreach ((int rate, int channels, int bytesPerSecond, string name) in new[]
{
    (16000, 1, 3000, "the protocol's: 16 kHz mono 24 kbps"),
    (16000, 1, 12000, "16 kHz mono 96 kbps"),
    (44100, 1, 3000, "44.1 kHz mono 24 kbps"),
    (44100, 1, 12000, "44.1 kHz mono 96 kbps"),
    (48000, 1, 3000, "48 kHz mono 24 kbps"),
    (48000, 1, 12000, "48 kHz mono 96 kbps"),
    (48000, 1, 16000, "48 kHz mono 128 kbps"),
})
{
    // Each tried from a clear transform: a type set before conflicts with the next.
    _ = transform.SetInputType(0, null, 0);
    _ = transform.SetOutputType(0, null, 0);
    Check(MF.MFCreateMediaType(out MF.IMFMediaType output), "MFCreateMediaType");
    output.SetGUID(MF.MajorType, audio);
    output.SetGUID(MF.SubType, aac);
    output.SetUINT32(MF.BitsPerSample, 16);
    output.SetUINT32(MF.SamplesPerSecond, (uint)rate);
    output.SetUINT32(MF.NumChannels, (uint)channels);
    output.SetUINT32(MF.AvgBytesPerSecond, (uint)bytesPerSecond);
    output.SetUINT32(MF.AacPayloadType, 1);
    output.SetUINT32(MF.AacProfileLevel, 0x29);
    int outputResult = transform.SetOutputType(0, output, 0);

    Check(MF.MFCreateMediaType(out MF.IMFMediaType input), "MFCreateMediaType");
    input.SetGUID(MF.MajorType, audio);
    input.SetGUID(MF.SubType, pcm);
    input.SetUINT32(MF.BitsPerSample, 16);
    input.SetUINT32(MF.SamplesPerSecond, (uint)rate);
    input.SetUINT32(MF.NumChannels, (uint)channels);
    input.SetUINT32(MF.BlockAlignment, (uint)(channels * 2));
    input.SetUINT32(MF.AvgBytesPerSecond, (uint)(rate * channels * 2));
    int inputResult = transform.SetInputType(0, input, 0);
    Console.WriteLine($"{name}, AAC-LC ADTS: output type {(outputResult == 0 ? "accepted" : $"refused (0x{outputResult:X8})")}, input type {(inputResult == 0 ? "accepted" : $"refused (0x{inputResult:X8})")}");
    Marshal.ReleaseComObject(output);
    Marshal.ReleaseComObject(input);
}

static void Check(int result, string what)
{
    if (result != 0) { throw new InvalidOperationException($"{what} failed: 0x{result:X8}"); }
}

static class MF
{
    public static readonly Guid MajorType = new(0x48eba18e, 0xf8c9, 0x4687, 0xbf, 0x11, 0x0a, 0x74, 0xc9, 0xf9, 0x6a, 0x8f);
    public static readonly Guid SubType = new(0xf7e34c9a, 0x42e8, 0x4714, 0xb7, 0x4b, 0xcb, 0x29, 0xd7, 0x2c, 0x35, 0xe5);
    public static readonly Guid BitsPerSample = new(0xf2deb57f, 0x40fa, 0x4764, 0xaa, 0x33, 0xed, 0x4f, 0x2d, 0x1f, 0xf6, 0x69);
    public static readonly Guid SamplesPerSecond = new(0x5faeeae7, 0x0290, 0x4c31, 0x9e, 0x8a, 0xc5, 0x34, 0xf6, 0x8d, 0x9d, 0xba);
    public static readonly Guid NumChannels = new(0x37e48bf5, 0x645e, 0x4c5b, 0x89, 0xde, 0xad, 0xa9, 0xe2, 0x9b, 0x69, 0x6a);
    public static readonly Guid AvgBytesPerSecond = new(0x1aab75c8, 0xcfef, 0x451c, 0xab, 0x95, 0xac, 0x03, 0x4b, 0x8e, 0x17, 0x31);
    public static readonly Guid BlockAlignment = new(0x322de230, 0x9eeb, 0x43bd, 0xab, 0x7a, 0xff, 0x41, 0x22, 0x51, 0x54, 0x1d);
    public static readonly Guid AacPayloadType = new(0xbfbabe79, 0x7434, 0x4d1c, 0x94, 0xf0, 0x72, 0xa3, 0xb9, 0xe1, 0x71, 0x88);
    public static readonly Guid AacProfileLevel = new(0x7632f0e6, 0x9538, 0x4d61, 0xac, 0xda, 0xea, 0x29, 0xc8, 0xc1, 0x44, 0x56);

    [StructLayout(LayoutKind.Sequential)]
    public struct RegisterTypeInfo { public Guid Major; public Guid Sub; }

    [DllImport("mfplat.dll")] public static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] public static extern int MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfplat.dll")] public static extern int MFTEnumEx(Guid category, uint flags, IntPtr input, ref RegisterTypeInfo output, out IntPtr activates, out uint count);

    [ComImport, Guid("7FEE9E9A-4A89-47a6-899C-B6A53A70FB67"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFActivate
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble(); void GetGUID();
        void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
        void SetItem(); void DeleteItem(); void DeleteAllItems(); void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID(); void SetString();
        void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex(); void CopyAllItems();
        [PreserveSig] int ActivateObject(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [ComImport, Guid("44AE0FA8-EA31-4109-8D2E-4CAE4997C555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFMediaType
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble(); void GetGUID();
        void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
        void SetItem(); void DeleteItem(); void DeleteAllItems();
        [PreserveSig] int SetUINT32(in Guid key, uint value);
        void SetUINT64(); void SetDouble();
        [PreserveSig] int SetGUID(in Guid key, in Guid value);
    }

    [ComImport, Guid("bf94c121-5b05-4e6f-8000-ba598961414d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMFTransform
    {
        void GetStreamLimits(); void GetStreamCount(); void GetStreamIDs(); void GetInputStreamInfo(); void GetOutputStreamInfo(); void GetAttributes();
        void GetInputStreamAttributes(); void GetOutputStreamAttributes(); void DeleteInputStream(); void AddInputStreams(); void GetInputAvailableType();
        void GetOutputAvailableType();
        [PreserveSig] int SetInputType(uint stream, IMFMediaType? type, uint flags);
        [PreserveSig] int SetOutputType(uint stream, IMFMediaType? type, uint flags);
    }
}
