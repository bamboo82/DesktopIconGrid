using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace PluginSpike;

/// <summary>
/// A process made by our own CreateProcess: exactly the handles of a list are inherited, and it is in a job before its first
/// instruction. <c>Process.Start</c> can do neither.
/// </summary>
internal sealed class Launched
{
    private Launched(Native.ProcessInformation information)
    {
        Handle = information.Process;
        Id = information.ProcessId;
    }

    public IntPtr Handle { get; }

    public int Id { get; }

    public string ExitCode => Native.GetExitCodeProcess(Handle, out var code) ? code < 1000 ? code.ToString(CultureInfo.InvariantCulture) : $"0x{code:X8}" : "?";

    /// <summary>The most memory of its own it ever had; also told of a process that has ended, while its handle is open.</summary>
    public unsafe long PeakMegabytes
    {
        get
        {
            var counters = new Native.MemoryCounters { Size = sizeof(Native.MemoryCounters) };
            return Native.GetProcessMemoryInfo(Handle, &counters, sizeof(Native.MemoryCounters)) ? (long)counters.PeakPrivate >> 20 : -1;
        }
    }

    public static unsafe Launched Start(string program, string[] arguments, IntPtr[] handles, Job? job, Action<Launched>? look, bool listHandles)
    {
        var line = new StringBuilder(Quoted(program));
        foreach (var argument in arguments)
        {
            line.Append(' ').Append(Quoted(argument));
        }

        nint size = 0;
        Native.InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);
        var attributes = Marshal.AllocHGlobal(size);
        try
        {
            if (!Native.InitializeProcThreadAttributeList(attributes, 2, 0, ref size))
            {
                throw new Win32Exception();
            }

            var jobHandle = job?.Handle ?? IntPtr.Zero;
            fixed (IntPtr* list = handles)
            {
                if ((listHandles && !Native.UpdateProcThreadAttribute(attributes, 0, Native.AttributeHandleList, list, handles.Length * sizeof(IntPtr), IntPtr.Zero, IntPtr.Zero))
                    || (job is not null && !Native.UpdateProcThreadAttribute(attributes, 0, Native.AttributeJobList, &jobHandle, sizeof(IntPtr), IntPtr.Zero, IntPtr.Zero)))
                {
                    throw new Win32Exception();
                }

                var startup = new Native.StartupInfoEx { Size = sizeof(Native.StartupInfoEx), Attributes = attributes };
                Native.ProcessInformation information;
                fixed (char* text = (line.ToString() + '\0').ToCharArray()) // Windows may write into it
                {
                    if (!Native.CreateProcess(program, text, IntPtr.Zero, IntPtr.Zero, true, Native.CreateSuspended | Native.ExtendedStartupInfo | Native.CreateNoWindow, IntPtr.Zero, null, &startup, &information))
                    {
                        throw new Win32Exception();
                    }
                }

                var made = new Launched(information);
                try
                {
                    look?.Invoke(made);
                }
                finally
                {
                    _ = Native.ResumeThread(information.Thread);
                    Native.CloseHandle(information.Thread);
                }

                return made;
            }
        }
        finally
        {
            Native.DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(attributes);
        }
    }

    public bool HasEnded(int milliseconds) => Native.WaitForSingleObject(Handle, (uint)milliseconds) == 0;

    public void End() => Native.TerminateProcess(Handle, 99);

    /// <summary>The handles it has: value, whether it was inherited, and which of <paramref name="known"/> (this process' handles) is the same object.</summary>
    public unsafe List<(nint Value, bool IsInheritable, int Known)> Handles(IntPtr[] known)
    {
        const int Snapshot = 51; // ProcessHandleInformation
        var buffer = Marshal.AllocHGlobal(1 << 20);
        try
        {
            var status = Native.NtQueryInformationProcess(Handle, Snapshot, buffer, 1 << 20, out _);
            if (status != 0)
            {
                throw new InvalidOperationException($"NtQueryInformationProcess 0x{status:X8}");
            }

            var count = (int)*(nint*)buffer;
            var found = new List<(nint, bool, int)>();
            for (var i = 0; i < count; i++)
            {
                var entry = (byte*)buffer + 16 + (i * 40);
                var value = *(nint*)entry;
                var isInheritable = (*(uint*)(entry + 32) & 2) != 0;
                var same = -1;
                if (Native.DuplicateHandle(Handle, value, Native.GetCurrentProcess(), out var copy, 0, false, Native.DuplicateSameAccess))
                {
                    same = Array.FindIndex(known, handle => Native.CompareObjectHandles(copy, handle));
                    Native.CloseHandle(copy);
                }

                found.Add((value, isInheritable, same));
            }

            return found;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static string Quoted(string argument) => argument.Contains('"') ? throw new ArgumentException("a quote in an argument") : $"\"{argument.TrimEnd('\\')}\"";
}
