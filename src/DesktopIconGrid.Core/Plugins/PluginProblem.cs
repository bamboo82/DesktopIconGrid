namespace DesktopIconGrid.Core.Plugins;

/// <summary>Why a package, an installed plugin or a folder is refused; the window gives each its words.</summary>
public enum PluginProblem
{
    /// <summary>The file or folder is not there, or cannot be opened.</summary>
    NotReadable,

    /// <summary>A file a sync program keeps online only: reading it would download it.</summary>
    OnlineOnly,

    /// <summary>More bytes than allowed, packed or unpacked.</summary>
    TooLarge,

    TooManyEntries,

    /// <summary>No zip file as the packer and other tools write one.</summary>
    NoZip,

    /// <summary>A path in it that could leave its folder, hide itself, or be two files on Windows.</summary>
    BadPath,

    NoManifest,
    BadManifest,

    /// <summary>Written for a later format, or asks for a later bar or plugin interface.</summary>
    NeedsNewerBar,

    /// <summary>The assembly the manifest names is not in <c>lib\</c>.</summary>
    NoAssembly,

    /// <summary>In a shared place: the name does not say what the content is, or says something else.</summary>
    NameIsNotContent,

    /// <summary>A file changed, is missing or was added since the approval.</summary>
    Changed,
}

/// <summary>A refusal: why, and for the log which part.</summary>
public sealed class PluginException(PluginProblem problem, string detail) : Exception($"{problem}: {detail}")
{
    public PluginProblem Problem { get; } = problem;

    public string Detail { get; } = detail;
}
