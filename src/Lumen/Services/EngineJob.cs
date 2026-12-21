using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Lumen.Services;

// Only Lumen's own engines belong to this job. Windows closes the handle on process exit.
internal static class EngineJob
{
    private static readonly Lazy<SafeFileHandle> Job = new(Create);

    private static SafeFileHandle Create()
    {
        var handle = CreateJobObject(0, null);
        if (handle.IsInvalid) throw new Win32Exception();
        var limits = new ExtendedLimits { LimitFlags = 0x2000 }; // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
        if (SetInformationJobObject(handle, 9, ref limits, Marshal.SizeOf<ExtendedLimits>()))
            return handle;
        var error = new Win32Exception();
        handle.Dispose();
        throw error;
    }

    public static bool Start(Process process)
    {
        var job = Job.Value;
        if (!process.Start()) return false;
        if (AssignProcessToJobObject(job, process.SafeHandle)) return true;
        var error = new Win32Exception();
        if (!process.HasExited) process.Kill(true);
        throw new InvalidOperationException("Не удалось привязать движок к Lumen. " + error.Message, error);
    }

    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION on Windows x64, all other fields zero.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct ExtendedLimits
    {
        [FieldOffset(16)] public uint LimitFlags;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateJobObject(nint attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits limits, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AssignProcessToJobObject(SafeFileHandle job, SafeProcessHandle process);
}
