using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TapTapCat;

internal enum TransferEffectState { Planned, Applying, Applied, Returning, Returned, Uncertain }

internal sealed record TransferReceipt(int RequestIndex, bool Move, TransferEffect[] Effects, string? FolderToCreate = null)
{
    public string? CreatedFolder { get; set; }
    public DateTime? CreatedFolderUtc { get; set; }
}

internal sealed record TransferEffect(string Id, string Source, string Destination, bool IsFolder)
{
    public FileMoveIdentity? Identity { get; set; }
    public TransferEffectState State { get; set; }

    internal void Reconcile()
    {
        if (State is not (TransferEffectState.Applying or TransferEffectState.Returning))
            return;

        try
        {
            bool original = Identity is not null && Identity.Matches(Source);
            bool transferred = Identity is not null && Identity.Matches(Destination);
            State = (original, transferred, State) switch
            {
                (true, false, TransferEffectState.Applying) when Missing(Destination) => TransferEffectState.Planned,
                (false, true, TransferEffectState.Applying) when Missing(Source) => TransferEffectState.Applied,
                (true, false, TransferEffectState.Returning) when Missing(Destination) => TransferEffectState.Returned,
                (false, true, TransferEffectState.Returning) when Missing(Source) => TransferEffectState.Applied,
                _ => TransferEffectState.Uncertain
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            State = TransferEffectState.Uncertain;
        }
    }

    private static bool Missing(string path) => AssistantProject.ExistingAttributes(path) is null;
}

internal sealed record FileMoveIdentity(uint Volume, ulong Index, long Created, long Modified, long Length)
{
    internal bool Matches(string path) =>
        AssistantProject.ExistingAttributes(path) is { } attributes &&
        (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0 &&
        Read(path) == this;

    internal static FileMoveIdentity Read(string path)
    {
        EditableFile.RejectReparsePoints(path);
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        return Read(handle);
    }

    internal static FileMoveIdentity Read(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var value))
            throw new IOException("Could not verify the file identity.", Marshal.GetHRForLastWin32Error());

        return new(value.Volume, Combine(value.IndexHigh, value.IndexLow), FileTime(value.Created),
            FileTime(value.Modified), (long)Combine(value.LengthHigh, value.LengthLow));
    }

    private static long FileTime(System.Runtime.InteropServices.ComTypes.FILETIME time) =>
        (long)Combine((uint)time.dwHighDateTime, (uint)time.dwLowDateTime);

    private static ulong Combine(uint high, uint low) => ((ulong)high << 32) | low;

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created;
        public System.Runtime.InteropServices.ComTypes.FILETIME Accessed;
        public System.Runtime.InteropServices.ComTypes.FILETIME Modified;
        public uint Volume;
        public uint LengthHigh;
        public uint LengthLow;
        public uint LinkCount;
        public uint IndexHigh;
        public uint IndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out FileInformation information);
}
