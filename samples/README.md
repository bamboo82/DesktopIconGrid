# Samples

| Folder | What it is |
| --- | --- |
| `ClockWords` | A plugin with two kinds of tile, in three languages: the time in words (a form with five kinds of field, a gauge, a picture, a menu line), and a tile that starts an item of the bar (a secret, a notice). |
| `Plugin.targets` | Import it at the end of a plugin's project: a build then lays out `bin\plugin\<configuration>` as a package. |

Build it and load it into the bar:

```bash
dotnet build samples/ClockWords
```

Then right-click the bar ▸ *Add special icon* ▸ *Manage plugins…* ▸ *Load from a build folder…*, and choose `samples\ClockWords\bin\plugin\Debug`.
Each later build runs by itself. How it all works: [`docs/PLUGINS.md`](../docs/PLUGINS.md).
