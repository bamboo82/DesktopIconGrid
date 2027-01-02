using DesktopIconGrid.Core.Sync.Direct;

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

    /// <summary>Another package is installed in the place this one's name gives it.</summary>
    PlaceTaken,

    /// <summary>A build folder that something from elsewhere could be written into, or that is not on a drive fixed in this PC.</summary>
    FolderNotAllowed,

    /// <summary>A file changed, is missing or was added since the approval.</summary>
    Changed,
}

/// <summary>Why a folder is refused as a build folder, for the window's words (<see cref="PluginProblem.FolderNotAllowed"/>).</summary>
public enum PluginFolderProblem
{
    /// <summary>A share, a relative path, or a form that says no drive letter.</summary>
    NoPathOnDrive,

    /// <summary>A stick, a network drive, a disc.</summary>
    NoFixedDrive,

    /// <summary>In, or around, the sync place, the receive folder or Downloads.</summary>
    FilesArrive,

    /// <summary>It, or a folder it is in, is a link to somewhere else.</summary>
    Link,
    NotReadable,
}

/// <summary>A refusal: why, and for the log which part.</summary>
/// <param name="detail">May be a stranger's text: it is kept without what would mislead in a log, and cut.</param>
public sealed class PluginException(PluginProblem problem, string detail) : Exception($"{problem}: {DirectStory.Printable(detail, MaxDetail)}")
{
    public const int MaxDetail = 200;

    public PluginProblem Problem { get; } = problem;

    public string Detail { get; } = DirectStory.Printable(detail, MaxDetail);

    /// <summary>With <see cref="PluginProblem.FolderNotAllowed"/>.</summary>
    public PluginFolderProblem? Folder { get; init; }
}
