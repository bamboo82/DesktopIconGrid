using System.Security;

namespace DesktopIconGrid.Core.Drives.Elevated;

/// <summary>
/// The scheduled task of the elevated helper (0.20.0 plan 53 WP5): for this user, with the highest privileges, only while
/// they are signed in, started only on demand. Its command and argument are literal texts: nothing in them is filled in when
/// it runs, from the user's environment or by whoever starts it.
/// </summary>
public static class ElevatedTask
{
    public const string Namespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    /// <summary>
    /// Administrators and the system may change it; the user may read and start it. Set here, not left to what Windows gives a
    /// task by itself.
    /// </summary>
    public static string Security(string sid) => $"O:BAG:BAD:P(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{sid})";

    public static string Xml(string exe, string arguments, string sid) =>
        $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="{Namespace}">
          <RegistrationInfo>
            <Description>Desktop Icon Grid: makes the bar's drives for programs run as administrator. Remove it with the box in the bar's drive mapping window.</Description>
            <SecurityDescriptor>{Security(sid)}</SecurityDescriptor>
          </RegistrationInfo>
          <Triggers />
          <Principals>
            <Principal id="Author">
              <UserId>{Escape(sid)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>true</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <WakeToRun>false</WakeToRun>
            <ExecutionTimeLimit>PT2M</ExecutionTimeLimit>
            <Priority>5</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{Escape(exe)}</Command>
              <Arguments>{Escape(arguments)}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    private static string Escape(string text) => SecurityElement.Escape(text);
}
