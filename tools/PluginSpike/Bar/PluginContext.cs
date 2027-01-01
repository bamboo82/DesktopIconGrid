using System.Reflection;
using System.Runtime.Loader;
using PluginSpike.Contract;

namespace PluginSpike;

/// <summary>
/// One plugin's load context. It gives the plugin the contract (the host's own, so that its types exist once), then what is in the
/// plugin's folder, then the framework, and refuses everything else: the bar's assemblies are in the same exe and would be found
/// otherwise.
/// </summary>
internal sealed class PluginContext : AssemblyLoadContext
{
    private static readonly HashSet<string> Framework = ReadFramework();

    private readonly string _folder;
    private readonly bool _fromStreams;
    private readonly AssemblyDependencyResolver? _resolver;

    public PluginContext(string main, bool fromStreams)
        : base("plugin", isCollectible: true)
    {
        _folder = Path.GetDirectoryName(main)!;
        _fromStreams = fromStreams;
        try
        {
            _resolver = new AssemblyDependencyResolver(main);
            ResolverState = "works";
        }
        catch (Exception ex)
        {
            ResolverState = $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    public static int FrameworkCount => Framework.Count;

    /// <summary>"works", or why <see cref="AssemblyDependencyResolver"/> could not be made here.</summary>
    public string ResolverState { get; }

    /// <summary>What the resolver gave and what only the plain look into the folder gave.</summary>
    public List<string> Found { get; } = [];

    public Assembly LoadMain(string main) => From(main);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name!;
        if (name == typeof(IPlugin).Assembly.GetName().Name)
        {
            return typeof(IPlugin).Assembly;
        }

        if (Note(name, _resolver?.ResolveAssemblyToPath(assemblyName), Path.Combine(_folder, name + ".dll")) is { } path)
        {
            return From(path);
        }

        return Framework.Contains(name) ? null : throw new FileNotFoundException($"{name} is neither the plugin's nor the framework's");
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var path = Note(unmanagedDllName, _resolver?.ResolveUnmanagedDllToPath(unmanagedDllName), Path.Combine(_folder, unmanagedDllName + ".dll"));
        return path is null ? IntPtr.Zero : LoadUnmanagedDllFromPath(path);
    }

    private string? Note(string name, string? resolved, string plain)
    {
        var path = resolved ?? (File.Exists(plain) ? plain : null);
        if (path is not null)
        {
            Found.Add($"{name} by {(resolved is null ? "the folder" : "the resolver")}");
        }

        return path;
    }

    private Assembly From(string path)
    {
        if (!_fromStreams)
        {
            return LoadFromAssemblyPath(path);
        }

        using var assembly = new MemoryStream(File.ReadAllBytes(path));
        var symbols = Path.ChangeExtension(path, ".pdb");
        using var pdb = File.Exists(symbols) ? new MemoryStream(File.ReadAllBytes(symbols)) : null;
        return LoadFromStream(assembly, pdb);
    }

    private static HashSet<string> ReadFramework()
    {
        using var reader = new StreamReader(typeof(PluginContext).Assembly.GetManifestResourceStream("framework.txt")!);
        return [.. reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }
}
