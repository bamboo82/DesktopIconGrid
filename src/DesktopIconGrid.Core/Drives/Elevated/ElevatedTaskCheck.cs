using System.Xml;
using System.Xml.Linq;

namespace DesktopIconGrid.Core.Drives.Elevated;

public enum ElevatedTaskKind
{
    /// <summary>No task: the option is off.</summary>
    None,

    /// <summary>As it was registered, for this version.</summary>
    Current,

    /// <summary>As it was registered, for another version's copy, which goes on working.</summary>
    OtherVersion,

    /// <summary>Not what the bar registers: never started by it.</summary>
    Changed,
}

/// <summary>What the registered task is, told from its XML alone, never from a stored wish (0.20.0 plan 53 WP5).</summary>
public readonly record struct ElevatedTaskCheck(ElevatedTaskKind Kind, string? Version = null)
{
    /// <param name="xml">The task as Windows gives it, or none when there is no task.</param>
    /// <param name="arguments">The literal argument expected (<see cref="ElevatedNames.RunArguments"/>).</param>
    public static ElevatedTaskCheck Of(string? xml, string programFiles, string version, string? arguments, string sid)
    {
        if (xml is null)
        {
            return new(ElevatedTaskKind.None);
        }

        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var task = XDocument.Load(reader).Root;
            XNamespace at = ElevatedTask.Namespace;
            var actions = task?.Element(at + "Actions")?.Elements().ToList() ?? [];
            var principals = task?.Element(at + "Principals")?.Elements().ToList() ?? [];
            if (task?.Name != at + "Task" || actions.Count != 1 || actions[0].Name != at + "Exec" || principals.Count != 1)
            {
                return new(ElevatedTaskKind.Changed);
            }

            string? Of(XElement parent, string name) => parent.Element(at + name)?.Value;
            var command = Of(actions[0], "Command");
            var isOurs = ElevatedNames.VersionOf(programFiles, command) is not null
                && arguments is not null && string.Equals(Of(actions[0], "Arguments"), arguments, StringComparison.Ordinal)
                && string.IsNullOrEmpty(Of(actions[0], "WorkingDirectory"))
                && string.Equals(Of(principals[0], "UserId"), sid, StringComparison.OrdinalIgnoreCase)
                && Of(principals[0], "GroupId") is null
                && Of(principals[0], "LogonType") == "InteractiveToken"
                && Of(principals[0], "RunLevel") == "HighestAvailable"
                && task.Element(at + "Triggers")?.HasElements != true;
            if (!isOurs)
            {
                return new(ElevatedTaskKind.Changed);
            }

            var registered = ElevatedNames.VersionOf(programFiles, command)!;
            return new(registered == version ? ElevatedTaskKind.Current : ElevatedTaskKind.OtherVersion, registered);
        }
        catch (XmlException)
        {
            return new(ElevatedTaskKind.Changed);
        }
    }
}
