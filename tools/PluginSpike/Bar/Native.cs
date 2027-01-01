using System.Runtime.InteropServices;

namespace PluginSpike;

internal static partial class Native
{
    public const uint NoErrorBoxes = 0x8003; // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX

    public const uint CreateSuspended = 0x4;
    public const uint ExtendedStartupInfo = 0x80000;
    public const uint CreateNoWindow = 0x08000000;
    public const nint AttributeHandleList = 0x20002;
    public const nint AttributeJobList = 0x2000D;
    public const uint DuplicateSameAccess = 2;

    [LibraryImport("kernel32")]
    public static partial uint SetErrorMode(uint mode);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool AttachConsole(int process);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool UpdateProcThreadAttribute(IntPtr list, uint flags, nint attribute, void* value, nint size, IntPtr previous, IntPtr returnSize);

    [LibraryImport("kernel32")]
    public static partial void DeleteProcThreadAttributeList(IntPtr list);

    [LibraryImport("kernel32", EntryPoint = "CreateProcessW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool CreateProcess(string application, char* commandLine, IntPtr processAttributes, IntPtr threadAttributes, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint flags, IntPtr environment, string? directory, StartupInfoEx* startup, ProcessInformation* information);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint ResumeThread(IntPtr thread);

    [LibraryImport("kernel32", SetLastError = true)]
    public static partial uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetExitCodeProcess(IntPtr process, out uint code);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool TerminateProcess(IntPtr process, uint code);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CloseHandle(IntPtr handle);

    [LibraryImport("kernel32")]
    public static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    public static partial IntPtr CreateJobObject(IntPtr attributes, IntPtr name);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool SetInformationJobObject(IntPtr job, int kind, void* information, int length);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool isIn);

    [LibraryImport("kernel32", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool DuplicateHandle(IntPtr fromProcess, IntPtr handle, IntPtr toProcess, out IntPtr copy, uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint options);

    [LibraryImport("kernelbase", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool CompareObjectHandles(IntPtr one, IntPtr other);

    [LibraryImport("kernel32", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static unsafe partial bool GetProcessMemoryInfo(IntPtr process, MemoryCounters* counters, int size);

    [LibraryImport("ntdll")]
    public static partial int NtQueryInformationProcess(IntPtr process, int kind, IntPtr buffer, int length, out int needed);

    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfoEx
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error;
        public IntPtr Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MemoryCounters
    {
        public int Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Private, PeakPrivate;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct JobLimits
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public nuint MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcesses;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
}

/// <summary>A job that ends its processes when its last handle closes, which Windows does when the bar ends in any way.</summary>
internal sealed class Job : IDisposable
{
    private const uint LimitProcessMemory = 0x100;
    private const uint EndOnClose = 0x2000;

    public unsafe Job(long? mostBytesEach = null)
    {
        Handle = Native.CreateJobObject(IntPtr.Zero, IntPtr.Zero); // not inheritable, no name
        var limits = new Native.JobLimits { Flags = EndOnClose | (mostBytesEach is null ? 0 : LimitProcessMemory), ProcessMemory = (nuint)(mostBytesEach ?? 0) };
        if (Handle == IntPtr.Zero || !Native.SetInformationJobObject(Handle, 9, &limits, sizeof(Native.JobLimits)))
        {
            throw new System.ComponentModel.Win32Exception();
        }
    }

    public IntPtr Handle { get; }

    public bool Has(Launched process) => Native.IsProcessInJob(process.Handle, Handle, out var isIn) && isIn;

    public void Dispose() => Native.CloseHandle(Handle);
}
