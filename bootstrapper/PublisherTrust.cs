using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace LaunchFlow.UniversalInstaller;

internal static class PublisherTrust
{
    // Require trust for both files and match the leaf certificate exactly.
    // After a certificate rotation users must obtain a new signed downloader.
    internal static void Verify(string setup)
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot verify this downloader.");
        if (!OperatingSystem.IsWindows() || !Trusted(self) || !Trusted(setup))
            throw new InvalidDataException("A trusted Windows signature is required on both the downloader and Setup.");
        using var owner = X509Certificate.CreateFromSignedFile(self);
        using var candidate = X509Certificate.CreateFromSignedFile(setup);
        if (!owner.GetRawCertData().AsSpan().SequenceEqual(candidate.GetRawCertData()))
            throw new InvalidDataException("Setup uses a different signing certificate. Obtain the current signed downloader.");
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public uint Size;
        public string Path;
        public IntPtr Handle, Subject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr PolicyCallback, SipClient;
        public uint Ui, Revocation, Choice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, Url;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);

    private static bool Trusted(string path)
    {
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file = new FileInfo { Size = (uint)Marshal.SizeOf<FileInfo>(), Path = path };
        var ptr = Marshal.AllocHGlobal((int)file.Size);
        try
        {
            Marshal.StructureToPtr(file, ptr, false);
            var data = new TrustData
            {
                Size = (uint)Marshal.SizeOf<TrustData>(), File = ptr,
                Ui = 2, Choice = 1, Revocation = 1, StateAction = 1
            };
            try { return WinVerifyTrust(new IntPtr(-1), ref action, ref data) == 0; }
            finally
            {
                data.StateAction = 2;
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                Marshal.DestroyStructure<FileInfo>(ptr);
            }
        }
        finally { Marshal.FreeHGlobal(ptr); }
    }
}
