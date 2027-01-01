using System.Reflection;
using System.Runtime.Loader;
using DesktopIconGrid.Plugin;

namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// Where a plugin's assemblies are loaded. It gives the plugin the contract (the host's own, so that its types exist once, also when
/// a copy lies in <c>lib\</c>), then what is in its own <c>lib\</c>, then the framework, and refuses everything else: the bar's own
/// assemblies and packages are in the same exe, and a plugin that bound to one would break when the bar changes it.
/// </summary>
internal sealed class PluginLoadContext : AssemblyLoadContext
{
    private readonly string _main;
    private readonly string _folder;
    private readonly IReadOnlySet<string> _framework;
    private readonly AssemblyDependencyResolver _resolver;

    /// <param name="main">The full path of the plugin's assembly.</param>
    /// <param name="framework">The names of the framework's assemblies.</param>
    public PluginLoadContext(string main, IReadOnlySet<string> framework)
        : base("plugin", isCollectible: true)
    {
        _main = main;
        _folder = Path.GetDirectoryName(main)!;
        _framework = framework;
        _resolver = new AssemblyDependencyResolver(main);
    }

    public Assembly LoadMain() => LoadFromAssemblyPath(_main);

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name!;
        var contract = typeof(IBarPlugin).Assembly;
        if (name == contract.GetName().Name)
        {
            return contract;
        }

        if (!string.IsNullOrEmpty(assemblyName.CultureName))
        {
            // Texts in one language. None for it is no mistake: the runtime asks for the next one, zh-Hant after zh-TW, and takes the
            // assembly's own in the end.
            return (_resolver.ResolveAssemblyToPath(assemblyName) ?? InFolder(Path.Combine(assemblyName.CultureName, name))) is { } texts ? LoadFromAssemblyPath(texts) : null;
        }

        if ((_resolver.ResolveAssemblyToPath(assemblyName) ?? InFolder(name)) is { } path)
        {
            return LoadFromAssemblyPath(path);
        }

        // Not null for what is not found: the runtime would look in the host then, where the bar's own assemblies are.
        return _framework.Contains(name) ? null : throw new FileNotFoundException($"{name} is neither in the plugin's lib folder nor the framework's");
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName) =>
        (_resolver.ResolveUnmanagedDllToPath(unmanagedDllName) ?? InFolder(unmanagedDllName)) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;

    private string? InFolder(string name) => Path.Combine(_folder, name + ".dll") is var path && File.Exists(path) ? path : null;
}
