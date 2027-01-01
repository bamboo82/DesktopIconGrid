using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using DesktopIconGrid.Core.Launching;
using DesktopIconGrid.Core.Plugins.Hosting;
using Microsoft.Win32.SafeHandles;

namespace DesktopIconGrid.Services;

/// <summary>
/// A plugin's host as a process, made by a CreateProcess of our own because <c>Process.Start</c> can do neither of two things: it
/// inherits exactly two handles, its pipes' ends, and it is in its job from its first instant. The job ends the host, and whatever
/// the plugin started, when the bar lets go of it or ends in any way, and gives each of them <see cref="PluginRunner.MostBytes"/>.
/// </summary>
internal sealed class PluginProcess : IPluginProcess
{
    private readonly AnonymousPipeServerStream _to = new(PipeDirection.Out, HandleInheritability.None, 64 * 1024);
    private readonly AnonymousPipeServerStream _from = new(PipeDirection.In, HandleInheritability.None, 64 * 1024);
    private readonly SafeWaitHandle _job;
    private readonly SafeProcessHandle _process;

    /// <param name="program">The bar's own exe.</param>
    /// <param name="folder">Its working folder: the plugin's own.</param>
    /// <exception cref="Win32Exception">Windows did not start it.</exception>
    public PluginProcess(string program, string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(program);
        try
        {
            _job = NewJob();
            (_process, Id) = ProcessLauncher.Alone(() => Start(program, $"\"{program}\" {PluginHostMain.Argument} {_to.GetClientHandleAsString()} {_from.GetClientHandleAsString()}", folder,
                [_to.ClientSafePipeHandle.DangerousGetHandle(), _from.ClientSafePipeHandle.DangerousGetHandle()], _job.DangerousGetHandle()));
        }
        catch
        {
            _job?.Dispose();
            _to.Dispose();
            _from.Dispose();
            throw;
        }
        finally
        {
            _to.DisposeLocalCopyOfClientHandle(); // so that each pipe ends with the host
            _from.DisposeLocalCopyOfClientHandle();
        }
    }

    public int Id { get; }

    public Stream ToHost => _to;

    public Stream FromHost => _from;

    public long PrivateBytes
    {
        get
        {
            var counters = new MemoryCounters { Size = Marshal.SizeOf<MemoryCounters>() };
            return GetProcessMemoryInfo(_process, ref counters, counters.Size) ? (long)counters.Private : 0;
        }
    }

    public bool IsDebugged => CheckRemoteDebuggerPresent(_process, out var isDebugged) && isDebugged;

    public string Ending => GetExitCodeProcess(_process, out var code)
        ? code < 1000 ? string.Create(CultureInfo.InvariantCulture, $"code {code}") : $"code 0x{code:X8}"
        : "no code";

    public bool HasEnded(TimeSpan wait) => WaitForSingleObject(_process, (uint)Math.Max(0, wait.TotalMilliseconds)) == 0;

    public void End() => TerminateJobObject(_job, 99);

    public void Dispose()
    {
        _job.Dispose(); // what the plugin started ends here, also when the host ended by itself
        _to.Dispose();
        _from.Dispose();
        _process.Dispose();
    }

    private static SafeWaitHandle NewJob()
    {
        var job = CreateJobObject(IntPtr.Zero, IntPtr.Zero); // no name, not inheritable
        var limits = new JobLimits { Flags = EndOnClose | LimitProcessMemory, ProcessMemory = (nuint)PluginRunner.MostBytes };
        if (job.IsInvalid || !SetInformationJobObject(job, ExtendedLimits, ref limits, Marshal.SizeOf<JobLimits>()))
        {
            var error = new Win32Exception();
            job.Dispose();
            throw error;
        }

        return job;
    }

    private static (SafeProcessHandle Process, int Id) Start(string program, string commandLine, string folder, IntPtr[] handles, IntPtr job)
    {
        nint size = 0;
        InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size); // fails, and says how much it wants
        var attributes = Marshal.AllocHGlobal(size);
        var values = Marshal.AllocHGlobal(IntPtr.Size * (handles.Length + 1));
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 2, 0, ref size))
            {
                throw new Win32Exception();
            }

            try
            {
                Marshal.Copy(handles, 0, values, handles.Length);
                foreach (var handle in handles)
                {
                    // Only now, and only until this returns: another program started in between would have them too, and hold the pipes
                    // open when the host is gone.
                    if (!SetHandleInformation(handle, Inheritable, Inheritable))
                    {
                        throw new Win32Exception();
                    }
                }

                var jobs = values + (IntPtr.Size * handles.Length);
                Marshal.WriteIntPtr(jobs, job);
                if (!UpdateProcThreadAttribute(attributes, 0, HandleList, values, IntPtr.Size * handles.Length, IntPtr.Zero, IntPtr.Zero)
                    || !UpdateProcThreadAttribute(attributes, 0, JobList, jobs, IntPtr.Size, IntPtr.Zero, IntPtr.Zero))
                {
                    throw new Win32Exception();
                }

                var startup = new StartupInfoEx { Size = Marshal.SizeOf<StartupInfoEx>(), Attributes = attributes };
                if (!CreateProcess(program, new System.Text.StringBuilder(commandLine), IntPtr.Zero, IntPtr.Zero, true, ExtendedStartupInfo | NoWindow, IntPtr.Zero, folder, ref startup, out var made))
                {
                    throw new Win32Exception();
                }

                CloseHandle(made.Thread);
                return (new SafeProcessHandle(made.Process, ownsHandle: true), made.ProcessId);
            }
            finally
            {
                foreach (var handle in handles)
                {
                    SetHandleInformation(handle, Inheritable, 0);
                }

                DeleteProcThreadAttributeList(attributes);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(values);
            Marshal.FreeHGlobal(attributes);
        }
    }

    private const uint ExtendedStartupInfo = 0x80000;
    private const uint NoWindow = 0x08000000;
    private const nint HandleList = 0x20002;
    private const nint JobList = 0x2000D;
    private const uint LimitProcessMemory = 0x100;
    private const uint EndOnClose = 0x2000;
    private const int ExtendedLimits = 9;
    private const uint Inheritable = 1;

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nint attribute, IntPtr value, nint size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32", EntryPoint = "CreateProcessW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateProcess(string application, System.Text.StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags, IntPtr environment, string folder, ref StartupInfoEx startup, out ProcessInformation information);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint code);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool CheckRemoteDebuggerPresent(SafeProcessHandle process, out bool isPresent);

    [DllImport("kernel32", EntryPoint = "K32GetProcessMemoryInfo", SetLastError = true)]
    private static extern bool GetProcessMemoryInfo(SafeProcessHandle process, ref MemoryCounters counters, int size);

    [DllImport("kernel32", EntryPoint = "CreateJobObjectW", SetLastError = true)]
    private static extern SafeWaitHandle CreateJobObject(IntPtr attributes, IntPtr name);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeWaitHandle job, int kind, ref JobLimits limits, int length);

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeWaitHandle job, uint code);

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, Reserved2Size;
        public IntPtr Reserved2, Input, Output, Error;
        public IntPtr Attributes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    /// <summary>PROCESS_MEMORY_COUNTERS_EX.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryCounters
    {
        public int Size, PageFaults;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, PageFile, PeakPageFile, Private;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits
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
