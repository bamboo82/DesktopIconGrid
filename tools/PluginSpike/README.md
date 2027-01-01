# PluginSpike

The trial before plan 56 (插件). Not part of the program, its solution or its release. `docs/REVIEW_NOTES.md`, entries 265 to
268, say why and what came out.

- `Contract`: what a plugin and its host have in common.
- `Sample`: a plugin that does what it is told, also hanging, crashing and taking memory without end.
- `Bar`: a small WPF program that stands for the bar. Its own `Main` looks for `--plugin-host` before WPF is touched.

## Build

On Windows, from the repository's folder; the first two for a PC with .NET 10, the last two with .NET inside:

```bash
dotnet publish tools/PluginSpike/Bar -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o PluginSpike
```

```bash
dotnet publish tools/PluginSpike/Sample -c Release -o PluginSpike/plugin
```

```bash
dotnet publish tools/PluginSpike/Bar -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o PluginSpike-self
```

```bash
dotnet publish tools/PluginSpike/Sample -c Release -o PluginSpike-self/plugin
```

## Run

`PluginSpike.exe` shows the lines in a window, `PluginSpike.exe --check` writes them to the console; about 45 seconds. It uses no
network, asks nothing, and does not need an administrator. It starts hosts that crash on purpose: Windows may keep a few lines about
them in its event log. One plugin takes memory until it is stopped at 400 MB. Everything it starts ends with it, and what it writes is
in one folder under the temporary files, deleted at the end.

`UNEXPECTED` marks a line that should have held.
