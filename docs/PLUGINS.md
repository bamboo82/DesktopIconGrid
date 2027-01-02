# Writing a plugin

A plugin is a .NET 10 class library that fills tiles of Desktop Icon Grid. This page is for writing one; what the bar does with it is in
[FEATURES §2.8](../FEATURES.md). Every type and member is described in its own comments in
[`src/DesktopIconGrid.Plugin.Abstractions`](../src/DesktopIconGrid.Plugin.Abstractions), **the contract**: all a plugin is compiled against.

**A plugin is a program.** It runs with the rights of the user who approved it, and the bar does not limit what it does outside the contract.

## In five steps

1. Copy [`samples/ClockWords`](../samples/ClockWords) and give it another `id` in `plugin.json`, another assembly name and another namespace.
2. Build it:

   ```bash
   dotnet build samples/ClockWords
   ```

   `samples/Plugin.targets` lays the result out as a package: `bin\plugin\Debug` has `plugin.json` and, in `lib\`, the assembly with what it needs.
3. In the bar: right-click ▸ *Add special icon* ▸ *Manage plugins…* ▸ *Load from a build folder…*, choose `bin\plugin\Debug` (not the project's folder), read
   what is asked and approve it. From then on every build runs by itself; the tile has a dashed outline.
4. Add a tile: *Add to the bar* in that window, or *Add special icon* ▸ *Add plugin*.
5. For another PC: see [below](#on-your-other-pcs).

A build folder must be on a drive built into the PC, and neither in nor around the sync folder, the receive folder, Downloads or the bar's own data: whatever arrives there would run
unasked. The bar cannot see everything: a folder that another program keeps in step with a cloud, or a USB disk that says it is built in, is not refused. Do not use one.

## `plugin.json`

```json
{
  "format": 1,
  "id": "com.example.clock-words",
  "version": "1.0.0",
  "api": 1,
  "minApp": "0.21.0",
  "name": { "en": "Clock in words", "zh-Hant": "文字時鐘", "zh-Hans": "文字时钟" },
  "description": { "en": "Tells the time in words." },
  "author": "Somebody",
  "assembly": "ClockWords.dll",
  "type": "ClockWords.ClockWordsPlugin",
  "uses": [ "bar-read", "bar-launch", "notices" ],
  "tiles": [
    { "kind": "words", "name": { "en": "Time in words" }, "settings": "display", "takes": [ "wheel" ] }
  ]
}
```

It is read strictly: a member that is not here refuses the package. Anything of your own goes into `x`, an object nobody looks at.

| Member | What it is |
| --- | --- |
| `format` | 1. |
| `id` | A reverse domain name in small letters with a dot, at most 64 characters. The plugin's data, approvals and tiles belong to it; never change it. |
| `version` | Three numbers. Raise it with each file you give away: the bar compares it, and asks again about each new file. |
| `api` | The contract's version, 1. |
| `minApp` | The oldest bar it runs on. |
| `name`, `description` | In `en`, and in `zh-Hant` and `zh-Hans` if you like; at most 40 and 200 characters. |
| `author` | At most 80 characters. The approval shows it as what the plugin says of itself. |
| `assembly`, `type` | The file in `lib\`, and the public class in it that implements `IBarPlugin`. |
| `uses` | What it asks of the bar: `bar-read` the names of the items, `bar-launch` to start one, `notices`. Without a word here the call throws. |
| `tiles` | One to 8 kinds of tile. `kind` is small letters, digits and `-`, at most 32, and never changes. |
| `settings` | `acts` (also when it is not given): the settings decide what the tile **does**, so settings that arrive from another PC wait for an approval. `display`: they only change what it shows. |
| `takes` | What the user can do to the tile besides a click and its menu: `wheel`, `files`, `text`. None when it is not given. What is not named stays the bar's: the wheel scrolls it, a dropped file comes onto it. |

**A kind with a `SecretField` should still be `acts`.** With `display`, a server's address that arrived from another PC is used at once. The password kept on this one does not go with it (see below), but everything else the tile does goes there.

The approval shows `uses` and `takes` in words. They are what the bar gives, and no limit of what the plugin can do by itself.

## What is called, and on which thread

- `IBarPlugin.Start`, then `GetTiles(kind)` for each kind, then `ITileFactory.Create` for each tile on the bar. A tile shows *starting* until its first `ITileSite.Show`.
- **Everything is called on one thread**, one call after another, and an `await` goes on there. So no lock is needed, and a call that takes long holds up the others. One that takes
  longer than 10 seconds ends the process.
- **Never wait with `.Result`, `.Wait()` or `GetAwaiter().GetResult()`; use `await`.** What you wait for needs the very thread that waits, so it never ends, and the bar ends the process.
- What a call throws goes to the plugin's log, and it runs on. What is thrown on a thread of your own ends the process.
- A plugin that fails is started again after 1, 5 and 20 seconds, at most 3 times in 10 minutes. Then it stays stopped until *Restart* in the window, or the next build.
- `Stop` is called when the bar closes or the plugin is updated, turned off or removed; it has 2 seconds. It may also end without it: keep what matters as you go.

## What ends with the plugin

Each plugin has a process of its own, in a Windows **job**. Everything it starts is in that job and **ends with it**, a browser too: at a stop, an update, a crash, and when the bar closes.
For a page, a file or a folder that is to stay open, ask the bar: `IPluginHost.OpenAsync("https://…")`. It opens it as a double click in Explorer would, at most 10 a minute.

Each process may use 400 MB. One that holds more than 280 MB for a minute counts as failed.

## Settings, secrets, data

- `ITileFactory.Form` says the fields of the tile's Properties: text, number, choice, tick, colour, secret. The bar draws them, keeps them in the layout and syncs them.
  `ITileSite.Settings` has them as text: a number with a point (`1.5`), a tick as `true` or `false`.
- A **secret** is never in `Settings`, in the layout or in sync. It is kept on this PC, protected for this Windows user. Ask with `ITileSite.GetSecretAsync` when you need it, and do not keep it.
- **A secret is given only with the settings the user confirmed it with on this PC**: the OK in Properties with which it was typed, or a later one. When other settings arrive, from
  another PC or an import, the answer is `null` although one is kept, and the log says so once. The tile runs on without it. Its Properties tell the user, who confirms with a button or
  with OK; `SettingsChanged` follows. So treat `null` as "ask me to confirm or to type it", and do not keep a secret from before.
- After one OK, `SettingsChanged` is called once; the settings and the secrets are then those of that OK. A secret asked for before, for settings that are gone, comes back as `null`, and `SettingsChanged` follows.
- `IPluginHost.DataFolder` is the plugin's own on this PC. An update leaves it; it goes at the removal when the user ticks that.

## Looks

`TileFace` has a text, a caption, a glyph, a picture, a gauge from 0 to 1, a tone and a tooltip; the bar draws them as its own. Pictures are pixels (BGRA, premultiplied), at most 256 × 256.
At most 4 faces a second are shown. The tooltip shows 6 lines of yours, then the plugin's name.
`LookChanged` tells of another language, theme or icon size; make your texts again then.

An `icon.png` beside `plugin.json` (at most 1024 pixels wide and high, 1 MB) is the plugin's picture in the window, once it is approved.

## The package

`.digplugin` is a zip with `plugin.json`, `icon.png` and `lib\`: at most 50 MB, 500 files and 200 MB unpacked. *Export plugin file…* makes it from a build folder, without the `.pdb` files. **The same files
give the same file to the byte on any PC**, so its SHA-256 says which plugin it is.

- Set `<RuntimeIdentifier>win-x64</RuntimeIdentifier>` when a package you use brings native DLLs; otherwise those of every system come along.
- The contract's own DLL is not in `lib\`: the bar has it (`Private="false"` in the sample's project).
- Packages of your own may have other versions than the bar's; each plugin loads its own.

## On your other PCs

Each PC approves for itself, whichever way the file came. The approval window there shows the SHA-256; the window on the PC that made the plugin shows the same one.
A plugin that runs from a build folder is exported first: only installed plugins are shared or sent.

- **Through the sync place.** Tick *Sync the files of installed plugins* on both PCs. Yours is then listed there under *Can be installed*, as *From sync*.
  For an update, raise `version` in `plugin.json` and install the new file on your PC: the others show *Update*.
- **Directly.** *Send to PC ▾* while the other PC is connected directly (*Settings ▸ Send to PC*) and takes files. It gets a notice, once for each file
  from each PC: one that was deleted there and is sent again is listed without one.
- **From a folder.** Put the file into a folder both can reach, and add that on the other PC with *Search a folder…*.
- **By hand.** *Export plugin file…* writes one `.digplugin` file and shows its SHA-256. There: *Install from a file…*.

Settings of a tile travel with the bar's layout; passwords, and what the plugin keeps in its data folder, never do. On Google Drive the bar sees only what a bar put there: a
file you upload in the browser is not listed.

## When something is wrong

*Log* in the window shows the plugin's lines. Those that begin with `plugin>` are your own (`IPluginHost.Log`, `LogProblem`), at most 20 a second. To debug, attach the debugger to the process
`DesktopIconGrid.exe` that was started with `--plugin-host`; the bar waits for one of a build folder while a debugger is attached.
