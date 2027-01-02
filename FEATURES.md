# DesktopIconGrid — Feature Plan

A compact Windows launcher bar that shows your programs, folders and web links as
icons in a grid. One click launches the item. The plan below is derived from the
reference screenshots (launcher bar, context menus, *Shortcut Properties* and
*Group Properties* dialogs) and from the project brief.

Stack: .NET 10 (LTS), WPF, C#. No third-party UI packages. MVVM with a small
in-repo `ObservableObject` / `RelayCommand`. Layout persisted as JSON.

---

## 1. The launcher window

Matches the first screenshot: a borderless bar with a grip on the left, a close
button at the top-right and a small options arrow at the bottom-right.

| Area | Behaviour |
| --- | --- |
| Left grip (`‖`) | Press and drag to move the bar. Double-click toggles *always on top*. A press on the grid's empty part moves the bar as well, and since 0.16.1 so does one on the bar's bare background (its frame line and the margins around the grid, the grip and the buttons). |
| Close button (`×`) | Phase 1: exits the app. Phase 3: hides the bar to the tray instead (a setting). A hidden bar has no taskbar button (0.17.0); it comes back with the bar. |
| Taskbar button (0.17.0) | Unless *Keep the bar off the taskbar and out of Alt+Tab* (不在工作列與 Alt+Tab 中顯示工具列, `hideFromTaskbar`) is ticked under Settings ▸ Window, the bar has a taskbar button and an Alt+Tab entry like any program's window, with `app.ico` and the title *Desktop Icon Grid* (before 0.17.0 it had neither). A click on the button brings the bar to the front, and an auto-hidden bar comes out (it does too whenever it is activated, a dialog of its own closing included); a click while the bar is in front minimises it to its button, and the next restores it. The show/hide hotkey, the tray icon and a second start bring a minimised bar back. A floating bar with *Lock grid* on keeps its minimise box for that, still with no sizing frame or maximise box (`BarResizing`: `CanMinimize`); off the taskbar it has none, as in 0.16.1. A docked bar is not minimised: it keeps its edge, SC_MINIMIZE is ignored, and its button only brings it forward. A bar hidden to the tray has no button. Its size and place are saved as the restored ones, never minimised, and a bar closed while minimised starts normal. Ticked, the bar is off both as before; the choice applies when Settings is saved, both ways, without a restart (WPF hides and shows the window again, without activating it, so the taskbar reads it). Only the bar: its dialogs (owned by it, so its button brings up the bar or its open dialog), the window at the pointer, the group popup and the tray menu have no button. |
| Bottom-right arrow | Opens the options menu: *Settings…*, *Launch Multi Launch group*, *About*, *Exit*. |
| Edges / corners | Resizable (WindowChrome resize border, no caption). The icon grid reflows to the new width. Docked, the inner edge sets the bar's thickness; docked with auto-hide, and while *Lock grid* is on (0.16.1), it cannot be resized by hand: there is no resize border and no sizing frame then (`BarResizing`, the one place that decides). |
| Program icons (0.14.0) | The icon set in `assets/icons` (drawn by `make-icons.ps1`): `app.ico` is the program's icon in Explorer, on the taskbar and in Alt+Tab, and every window's title bar takes the frame of its size from it; `tray.ico` gives the notification area the frame for its size (exact at 16, 20, 24 and 32 px, the nearest otherwise, chosen again when the scaling changes); `sendto.ico` is the Send to entry's. The Store pictures and the readme's are kept for 1.0.0 and are not published. |
| Tray icon | While the app runs, an icon in the notification area offers: Show/Hide bar, Reset bar position (moves it to the middle of the primary screen when it is lost on a disconnected monitor), New shortcut, New group, Edit names, Launch Multi Launch group, Always on top, Settings, Sync across PCs, Log viewer, Open layout file location, About, Exit. Left-click toggles the bar. The close button hides the bar to the tray (setting). With the bar kept off the taskbar (0.17.0 setting), the tray icon and the show/hide hotkey are the ways back to it. Run as administrator (0.17.0), Windows drops Explorer's messages to the program's windows unless they let them in: the tray's hidden window lets in exactly the icon's callback and TaskbarCreated (`ChangeWindowMessageFilterEx`, before the icon is added), and the docked bar's window its AppBar notifications, so the icon answers and comes back after Explorer restarts; nothing else is let in, and the call is the same unelevated, where it changes nothing. Files cannot be dropped from Explorer on an elevated window (Windows blocks it), and programs started from the bar run elevated: the log says both at start, with no dialog. |
| Background transparency | Settings → Background transparency (0–80 %) lets the desktop show through the background of the bar and the group popup; with a Mica or Acrylic background it sets how much of the blurred backdrop shows. Only the background fades: icons, names, captions, lines, gauges, tiles, badges and the notice row stay solid, and hover and press highlights are as they were (0.14.0; before, without a backdrop, the whole bar faded). Under Windows High Contrast the background stays opaque. |
| Show/hide hotkey | A system-wide combination set in Settings (e.g. `Ctrl+Alt+Space`) hides the bar or brings it to the front from any program. |
| Lock grid (0.15.0) | *Lock grid* (鎖定格線), a ticked item in the menu of the bar's empty area (the same menu in a group and in the window at the pointer) and in the ▸ menu right under *Always on top*, keeps everything on the grid where it is: no drag starts from an icon, a group, a special icon or any separator, in the bar, a group or the window at the pointer, and no drop moves one of the bar's items (one already on its way when the lock comes on included). The release after a refused drag is no click. Clicks, menus, Properties, adding, removing and renaming still work, as do files and links dropped from elsewhere (added, or opened with the icon they land on), moving and docking the bar, a press-and-hold icon's hold, and sync or a restore changing the order. The first refused drag in a run says so for 10 seconds in the notice row under the bar's icons, and under the icons of the window at the pointer, which grows by it: "The grid is locked, which also keeps the bar's size. Right-click an empty part of the bar to unlock it." (until 0.16.1 without the middle part). Later ones are silent, and unlocking takes the notice back. There is no mark on the bar; it is not in Settings or the tray menu; it syncs. The bar's window keys have no keys that move an item. Since 0.16.1 (the owner's request) the lock also keeps the bar's size, docked or not: no edge or corner can be dragged and none shows a resize cursor: the edge is the bar's own, and a press there moves the bar as a press on its empty part does (on an icon, ✕ or ▸ it is a click on that); the system menu (Alt+Space) has *Size*, *Maximize* and *Minimize* greyed, and Windows snaps the bar to no half or whole screen. It follows the lock at once, from either menu or a sync, and unlocking makes the edges work again (except docked with auto-hide, which has none). The bar's own changes of size go on: icon size, spacing, text size, names shown, ▸, docking and the saved size. Both menu items have a tooltip that says what the lock keeps, the size included; a resize attempt says nothing. |
| Show at pointer while held (0.15.0) | A third combination, set under *Keys* right below the show-at-pointer one, opens the same window at the pointer while it is held, and its first key to come up (the main key or any of its modifiers) hides it. The keys are looked at 20 times a second while it is held, as the voice key's are; there is no keyboard hook. A short tap shows and hides it (the show-at-pointer key is the one that stays). Key repeat does nothing more. While it is held a click on an icon, or Enter on the icon that has the focus, is a plain click: the combination's own modifiers still down do not make it a modified one; the launch hides the window as any launch does, and the rest of that hold is nothing. Let go while one of the window's menus is open or a drag from it is under way, and the window hides when that ends. A press while the window is already open, from the other key, does nothing, nor does its release. Losing the focus hides it, during a hold as ever. The command line and the pipe have nothing for it. Since 0.16.0 (the owner's request) the window shown this way has no search box: it is shorter by the box's row and the gap under it, its icon area keeps the bar's size, and the icons, or an open group's header with its way back, sit directly at the top, the pointer 14 units under the top edge as before. Nothing takes the keys for typing: the icon area itself has the keyboard focus, without a frame; an arrow key steps into the icons as Down does from the box, and Enter opens the icon that has the focus; typing starts no search. A search left from the bar or the tap form is cleared when it shows, so every icon is there. One window serves both forms; the box comes back for the show-at-pointer key. Where the window sits relative to the pointer, in both forms, can be chosen since 0.16.0: *Window position at the pointer* in the settings table. |
| Show-at-pointer hotkey (0.7.0) | A second combination opens the icons in a window under the mouse pointer with the search box focused (the window shown while the key above is held has none since 0.16.0), on the pointer's monitor and inside its work area. It works while the bar is hidden or auto-hidden; groups open in place with a back button (or Backspace); it closes after a launch, on Esc and when it loses the focus. Since 0.15.0 it is the bar's twin: its icon area has the bar's size in WPF units as the bar has it shown and expanded (not its auto-hide strip), so the icons fall into the same rows and columns, row lines and lines at a row's start where the bar has them, and they scroll where the bar's do; the search box is above them, a group's header under it while a group is open, and the icon area keeps its size. Until the bar has been shown in a run, its saved size is taken. On a monitor whose work area is smaller (a maximised or edge-docked bar), the icon area keeps to it and the icons flow again. Its background is the bar's, drawn by the same code: the theme's colour with the background transparency, Mica or Acrylic when the bar has one, the bar's border and square corners, and while see-through the edges of the text and the lines' colour; under High Contrast it is opaque. The search box keeps a solid fill. It has no grip, ✕ or ▸, and it is not resized or docked. A change to the bar's size, look, font or text size shows at the next opening. |
| Search box (0.7.0) | Typing while the bar has the focus (or `Ctrl+F`) opens a box at the bottom of the bar; see §3. |
| Command line and *Send to* (0.9.0) | `DesktopIconGrid.exe --add <path>… [--group <name>]` adds shortcuts (into that group, made when missing), `--launch <name>` starts a shortcut as a click does, `--workspace <name>` starts a workspace (0.10.0), `--show`, `--hide` and `--toggle` work the bar. `--group <name>` may also come right after `--add`, so a *Send to* shortcut edited to `--add --group Tools` adds into Tools. Paths must be full (`C:\…` or `\\server\share\…`). When the bar runs already, the second start hands the commands over through a pipe only this Windows user can open, and ends; it exits with 0 when they arrived, 2 for a command line it cannot read, and 3 when no bar took them (none answered, or the bar runs with other rights: elevated against plain). Commands that arrive while a dialog of the bar is open wait until it closes: at most 200, more are refused to the start that sent them (exit code 3); a `--launch`, `--workspace` or `--voice` that waited more than 30 s is dropped, and of `--show`, `--hide` and `--toggle` only the last one is carried out (0.11.0). *In Explorer's Send To menu* (options and tray menus) puts the bar in *Send to*, so selected files and folders land at its end. Since 0.14.0 the entry shows `sendto.ico` (the program's icon with a plus), which ships next to the program; a copy without that file shows the program's own icon. An entry this program made for this copy before 0.14.0 gets the new icon at the next start; one that starts another copy is left alone. |
| Background | A theme: Classic (the olive grey of the reference), Graphite, Paper, Midnight, Sand, or a Custom colour with automatically matched text and highlight colours. See [docs/THEMES.md](docs/THEMES.md). |

- Icons are laid out in reading order and **wrap** to fill the width: the number of
  columns is `floor(availableWidth / cellSize)`. Rows grow as needed; a vertical
  scrollbar appears if the bar is shorter than its content.
- No labels by default (as in the reference). Labels can be switched on in Settings.
- Position, size and *always on top* are remembered between runs. If the saved
  position is off-screen (monitor removed) the bar is moved back on screen.
- Keyboard: `Tab`/arrows move focus between icons, `Enter` launches, `Delete` removes,
  `F2` opens Properties, `Ctrl+N` new shortcut, `Ctrl+G` new group, `Ctrl+,` settings,
  `Ctrl+F` or any letter, digit or punctuation key the search box. All but Tab, the arrows, Enter
  and Escape can be changed in *Settings → Keys in the bar* (0.9.0).

## 2. Items

Everything on the bar is an *item*: shortcuts, groups, Windows items and special icons, and from 0.7.0
separators (§2.5). Any item can carry a colour tag (§2.6).

### 2.1 Shortcut

A launchable entry. Fields come straight from the *Shortcut Properties* dialog:

| Field | Notes |
| --- | --- |
| Name | Caption (shown as tooltip, and as label when labels are enabled). Pre-filled from the file name. |
| Location | A file, a folder or a URL. `%ENV%` variables are expanded at launch. The `…` button opens a file picker. |
| Parameters | Command-line arguments passed to the program. `{file}`/`{files}` take dropped files; a click leaves them out, so write them last: an option before them (`--open {file} --wait`) would take the next word on a click (0.8.1). `{clipboard}` inserts the clipboard text and `{ask:Question}` asks for a value when the shortcut is started (Cancel cancels the launch). Each value is quoted as one argument, so write a placeholder as an argument of its own, as part of an unquoted word (`--name={clipboard}`) or alone in quotes (`"{file}"`): inside quotes with other text (`"--in={file}"`, WSL's `'…'` too), or right next to a quote or another placeholder, it is refused, since its quotes would end the template's; in a quoted command for ssh's remote shell or PowerShell (`ssh host "tail {ask:File}"`), which take bare words anyway, it goes in as it is (0.8.1). All of them go in with one pass, so a value that holds a placeholder keeps it as text, and dropped files are judged where the template puts them, `{files}` as two `{file}` (0.8.1). A value is refused, before anything starts, when the program could run it: through cmd.exe (a batch file, also one found for a command without an extension, or cmd.exe itself) `" % ! ^ & | < >`, and `%` or `!` in a dropped file's name (0.8.1); as PowerShell script text anything but letters, digits, spaces and `. _ - \ / :`, and a word that starts with `-` (a parameter there); the same for the command ssh or plink sends after its destination; in ssh's destination, `-l` and `-J` (and a host written before the colon of scp's or sftp's `host:path`), only what `user@host`, `[v6]:port` and `ssh://` need, with no `-` to start the name or a part of it (0.8.1); where the template writes more of that destination around the placeholder (`{ask:User}@server2:/tmp/`, `scp://server2:{ask:Port}/x`, `scp://host{x}`), only letters, digits and `. _ -`, so the value completes a name and cannot move the host, and no `.` where the value ends a host name the template begins (`scp://host{x}/p`, `user@srv.{x}:/p`), which would move it to another domain (0.11.0); an scp operand written without a colon may not get one from the value (no `host:path`, no `scp://`), checked on top of whatever reads the line (cmd.exe, WSL, the remote shell), and an scp line whose operands name no other computer is read as cmd.exe reads it, since Windows' scp copies from here to here through cmd.exe (0.11.0); in ssh's `-o` nothing at the start of the value or in the setting's name, nor after a setting that runs or loads something (`ProxyCommand`, `PKCS11Provider`, `Include`…), nothing in `-F` or `-I`, scp's `-S`, sftp's `-D` or `-b`, plink's `-proxycmd` or `-m`, and nothing among an option's letters, before or after the host (0.8.1); PuTTY's options after the host are its own, and a bare word there is the port (0.8.1); through a Linux shell in WSL (`wsl.exe` without `-e`/`--exec` or `--shell-type none`, System32's `bash.exe`) also `$` and `` ` ``; each placeholder is judged where it stands (0.8.1); through Windows Terminal (`wt`) also `;`; after Windows Terminal, conhost, sudo or gsudo, which hand arguments on without quotes when they hold no space, a placeholder that cmd.exe or WSL's shell reads is refused, and elsewhere a value with a quote or a tab, or one with a space that ends in `\`, and a batch file such a relay (or runas) starts is read as cmd.exe reads it (0.8.1); for cmd.exe itself, the command after `/c` (also `/d/c`, `/V:ON/C`) keeps its values' quotes, and a value before it is refused (0.8.1). A placeholder inside code for another program (`python -c`, `node -e`, `bash -c`) is code there: the template's choice. For every program, a value is refused when it has more than one line, holds `＂`, or begins with `-` where an argument starts with no `--` of the program that reads it before it (0.8.0; a wrapper's `--`, as in `wsl -- python3 {x}`, ends only the wrapper's options, 0.8.1), or there begins with `/`, except in a command for a Linux shell (WSL), ssh's remote shell or PowerShell, where a path may begin with it (0.8.1). Under the box, Properties shows two lines on what the placeholders do; *More* lists the rules above (0.12.0), and they open by themselves while the parameters are refused. |
| Icon | Default = extracted from the Location. *Change icon…* picks a `.png/.jpg/.ico/.bmp` image or an `.exe/.dll/.ico` resource (`path,index` is accepted). *Text or symbol icon…* draws text or a symbol instead (see below). *From a web address…* downloads an image once, scales it to 256 px, centres it on a transparent square and keeps it as a local PNG. *Use default* clears the override. The three buttons wrap beside the preview when they do not fit on one line, as in English (0.12.1). |

**Running badge and output log.** A green dot in the corner of a shortcut shows that a program
started from it is still running (processes started from the bar are followed until they exit;
executables are also matched by their full path against the running processes every few seconds,
so a program started elsewhere counts too, while a same-named program elsewhere and the Windows
shell itself do not). *Keep a log of the program's output* in the properties starts console programs and
batch files with their output redirected to `%LocalAppData%\DesktopIconGrid\logs\<name>_<time>.log`
(the ten newest per shortcut are kept) and adds *Show log…* to the context menu: a live window with
the command line, start time, output, errors and exit code.

**Text icons.** Any shortcut or group can show text on a tile instead of an image: up to
12 characters (e.g. 宋體 characters or an abbreviation) in a chosen font family, size (6–72),
weight and colour. The default family is 宋體 (SimSun), falling back to 新細明體 (PMingLiU) and
Segoe UI when it is not installed; the colour defaults to the theme's text colour. Hovering an
icon shows its name and location in a tooltip regardless of how the icon is drawn.

**Symbol icons** (0.12.0). The same window has two sides, *Text* and *Symbol*. *Symbol* offers 197 symbols that
Segoe Fluent Icons (Windows 11) and Segoe MDL2 Assets (Windows 10) both have, in nine groups (Common, Files and
folders, Communication, Media, Devices, Network, Tools and settings, People and places, Arrows and marks), in a grid
of twelve to a row; the table is the review session's design. A search filters it as you type: every word must
begin a word of a symbol's English name or keywords (names are English only; the group headings are translated). A
click chooses, a double-click with the left button is OK, the arrow keys, Home and End move; Down in the search box
chooses the first symbol found, and Enter there with exactly one found chooses it and closes as OK does. A symbol is
stored as a text icon of one
character in "Segoe Fluent Icons, Segoe MDL2 Assets" with `fit`: it is scaled to 68 % of the tile, centred, so it
grows with the icon size, and has no frame. Both sides have a *Tile colour*: the swatches of Settings > Appearance,
with a ring on the tile colour in use, and on a line under them a `#RRGGBB` box and *None*. A tile colour is a filled square
over the whole tile (corner 6 at 32 px, growing with the tile, no border); with no text colour the text on it is
white or `#202020`, whichever has the higher WCAG contrast with it (the theme's rule for a custom background is
unchanged). Text drawn at its size keeps the frame text icons always had. A symbol neither font of the PC has (an
old Windows 10) is drawn as the placeholder icon. A symbol icon whose character the catalogue lacks (one a later
version adds, come through sync) opens on *Symbol* with that character kept: the preview shows it, and OK keeps it
unless another symbol is chosen. The preview is drawn at the bar's icon size. Send to PC
shows the Send symbol and Voice the Microphone symbol; an icon that still has the emoji 0.10.0 or 0.11.0 gave it is
drawn with the symbol, and its layout is not changed. `fit` and `background` are written only when set: 0.11.0 and
older keep them unread and draw a symbol as text of size 26. The bar, a group's popup, the pointer window and both
previews draw text icons with one control.

**Text over the picture** (0.14.0). Under the fields of both sides, *Keep the icon picture; draw the text on top*
keeps the item's picture (its own icon, or the picture chosen for it, with the running mark and the badges, as without a
text icon) and draws the text or symbol over it; *Position* offers the middle and the four corners, and is enabled
only with the box ticked. In the middle the text takes the whole tile, at its size or fitted (a symbol always); in a
corner it takes a box of 55 % of the tile's side and is always fitted to it. Without a tile colour the text is white
unless it has a colour of its own, with a one-unit outline in the contrasting tone (near-black under light text, white
under dark); with a tile colour that colour is a plate just behind the text (its box and 2 more, corner 3), not the
whole tile, and the text follows the tile colour's contrast rule. The hover fill and border are the picture's. The
preview shows the item's real picture with the text on it, and the hint under the fields says that one or two
characters or one symbol work best. A picture chosen for the item is kept when the text goes over it, and choosing
another picture keeps the text; text drawn in the picture's place replaces it, as before. Stored as `overImage`
and `place` (`topLeft`, `topRight`, `bottomLeft`, `bottomRight`; the middle is not written, and another value is the
middle), written only when set: a version before 0.14.0 draws the text tile alone. Shortcuts and groups have the box
(their Properties offer *Text or symbol icon…*); special icons have their own properties, without it. The names table
draws no icons.

**Up or down** (0.15.0, 垂直位移). Under the fields of both sides, before the colour, a slider moves the text or
symbol down or up by whole percent of the tile's height, −20 to +20 (negative is up), with its number beside it and
*Reset* (歸零) back to 0; the preview follows at once. It applies alone on a tile and over the picture, in the middle and
in every corner (with a tile colour the plate moves with the text). The distance is that share of the tile in whole
units; what passes the tile's edge is cut. Stored as `offsetY`, written only when it is not 0; any other value at load
(out of range, a fraction, text) is 0, and the rest of the icon is still read. A version before 0.15.0 draws the text
in the middle.

**The same window for captions and widgets** (0.15.0, the owner's request). The text icon window also sets a row line's
caption and a widget's own text; only what it shows differs, and its title says what is being set:

| Mode | Title | Shows |
| --- | --- | --- |
| Icon | 文字或符號圖示 / *Text or symbol icon* | Everything, as before. |
| Caption | 標題文字 / *Caption text* | The caption (up to 100 characters; empty is no caption, and its look goes with it), font, size, bold, colour, 底板顏色 / *Plate colour*, up or down, and the Text and Symbol switch: a caption can be a symbol, drawn in the symbol font at the caption's size. No picture box and no place. |
| Widget | "<name> 的文字" / *Text of <name>* | The look only, with what the widget shows now, read-only, where the text box is. No switch, no picture box, no place. |
| Widget, name part (0.16.0) | the same | A second part of the widget's window, chosen at its top with the value's part (時間 / *Time* for the clock, 數值 / *Value* for the others) and 名稱 / *Name*: the name's look, with the name, read-only, where the text box is, and a preview of the name as the bar draws it under the tile, at the bar's name size; 底板顏色 / *Plate colour*. Switching parts keeps what was changed in the other; OK saves both, Cancel neither; a reset in one part leaves the other; OK waits until both parts can be saved. |

The look (`TextLook`: `font`, `size`, `bold`, `color`, `tileColor`, `offsetY`) has every field optional, and absent is
the text as it was drawn before 0.15.0, pixel for pixel. The window starts from the text's own font (*(as before)*,
first in the font list), size and weight, and writes only what differs, so OK without a change leaves no look. A font
that came with a look from a PC that has it, and this one does not, stays a choice, *<name> (not on this PC)*, when its
name passes the showable check; a caption and a widget's text are shown as that check allows (the characters it refuses
left out, other spaces made plain, a long run of spaces cut), so the box shows what OK saves. A size is a caption's in the
bar's units and a widget's in its tile's 100 units, the units its value is drawn in (the clock's time at 42 for up to
four characters), so it grows with the icon. The preview draws a caption as its strip, caption then line, and a widget's
text on its tile.

**Advanced** (0.7.0), the options a Windows `.lnk` has:

| Field | Notes |
| --- | --- |
| When it is running | Switch to its window, or start another (§3). Follows the Location until picked. |
| Start in | The working folder; empty uses the program's own folder. `%ENV%` variables are expanded. |
| Run | Normal window, minimised or maximised. |
| Run as administrator | An ordinary UAC prompt every time it starts. |
| Open web links in | The default browser, or a profile of Edge or Chrome (read from their `Local State`), started with `--profile-directory`; *Open as an app window* adds `--app=<url>`. |

**On other PCs** (0.8.0). A synced bar can point at a program that sits elsewhere on another PC
(`U:\E\WinSCP\WinSCP.exe` here, `C:\Program Files (x86)\WinSCP\WinSCP.exe` there):

- *Missing here*: a shortcut whose location is a path on a local fixed drive that names neither a file
  nor a folder is drawn grey with a small "?" and says so in its tooltip and to a screen reader (the tile's help text
  ends with *Not found on this PC: click to look for it*). The check is a quick
  existence test on the icon worker; links, `shell:`/`special:` locations and bare program names are never
  checked, and until 0.20.0 neither were UNC paths and network, removable or optical drives (see *Out of reach*
  below). A drive letter this PC does not have at all (another PC's `D:`, a stick that is not plugged in) is not a
  slow drive: Windows says so without touching any drive, so such a shortcut is marked. Since 0.17.1 (plan 43 WP2):
  - *The look.* The picture is its own pixels in grey, where it was see-through still see-through, at half opacity
    (made once per picture on the icon worker); a text or symbol icon has its text in the theme's hint colour and a
    tile colour in a fainter one, at half opacity; the name under it is at 0.6. The "?" stays at full strength, and the
    tile's background, hover, press and focus are as for any tile. A search that fades the tile fades it whole, the
    "?" too. Under Windows High Contrast no text is faded: the name and a text icon are in the system's grey text
    colour, the picture grey. The same on the bar, in a group's window and in the window at the pointer.
  - *When it looks.* As before when the picture loads and at a click; for every tile of a layout that arrives (a
    sync load, the start, *Restore an earlier layout*, an import), since each is drawn anew; when the bar is activated
    or comes out of auto-hide, every shown tile, on the icon worker, at most once a minute; and after *Repair…*, an
    edit of the location, or a drive Windows reports as arrived or removed (a second after the last such message).
  - The names table's *Missing on this PC* filter has the same answers, folder stacks among them.
  - *Out of reach* (0.20.0 plan 45 WP4). A drive letter with no drive behind it (GetDriveType, no I/O) is grey at
    once, with *Drive E: is not connected.* as its tooltip line. A network, removable or optical drive and a UNC path
    (`\\server\share\…`) are looked at by their root (`E:\`, `\\server\share\`) on a thread of the look's own, never
    the bar's: one look at a time a root, given 2 s; one that does not answer in time counts as not reachable, and no
    new look of that root starts while it still hangs. When such a look answers at last that its root is there (a NAS
    or a disk waking from sleep often takes 3–10 s), what it found is taken and the tiles under it are set again at
    once; a late "not there" or a late failure changes nothing, and neither does an answer about a drive that went
    meanwhile. A root that did not answer makes every tile under it grey with
    *`\\server\share` cannot be reached now.*; a root that answered without the target makes it grey as a missing
    target; else it is not grey. Until a root's first look ended nothing under it is grey. A root is looked at at the
    moments above, but at most once a minute; 5 s after the network's addresses change; and at a click. A folder stack
    on slow storage follows the same rule.
  - *A click on a grey tile* still starts nothing and counts no use. A letter without a drive says *Drive E: is not
    connected.*. A tile on slow storage has its root looked at (2 s, not on the bar's thread, none while a look of it
    hangs): when it answered and the target is there, the click goes on and starts it; when it did not, the click says
    *… cannot be reached now.*. Neither opens *Repair…*, which stays in the menu. A target that is not there on a root
    that answered opens *Repair…* as before (a folder stack says its folder is not here).
- *Repair…* (the context menu of a missing shortcut, or a click on it) looks for the program: the same
  file in a sibling folder that differs only by its version number, newest first
  (`app-1.0.9172` → `app-1.0.9203`, also a level or two up the path); the program's `App Paths` entry;
  a folder of the same name in Program Files, Program Files (x86) and `%LocalAppData%\Programs`; then
  the same file name in each of them, up to three folders deep, with a cap on how many folders are looked
  at in each (it says so when it stopped early). The Store's `WindowsApps` folder is searched only for
  the program's own package. A match on the file name alone is listed last and not chosen for you: it
  may be another program's `launcher.exe`. *Browse…* picks one by hand. The fix applies to *this PC
  only* (the default) or to *every PC that shares the bar*, where a PC with a location of its own keeps
  it (it has one because its path differs). A *Start in* that was only the program's folder moves with the
  program: it is cleared, so every PC starts the program in its own folder, and a *Start in* that is not on
  this PC falls back to the program's folder instead of stopping the start (0.8.1).
- *This PC only* is stored in the shortcut as `"locations": { "<this PC>": "…" }` beside the common
  `location`, so it travels with the sync copy and each PC finds its own path. *This PC* is the PC and
  Windows user, keyed by a hash of Windows' machine id and the user's SID that is worked out at every
  start and never stored on the PC, so a portable copy on a stick, or data copied to another PC, does
  not carry one PC's paths to the next. Sync settings made on another PC (copied data, a stick, a cloned
  VM) get a device id and name of their own on this one. *Properties* shows the location on this PC and has the
  same *Only on this PC* box ("Other PCs keep …"). Launching, icons, the running badge and Open with all
  use the location on this PC.

Extra flags kept out of the dialog's main layout but supported:

- **Multi Launch member** (toggled from the context menu, see §5).
- Launch uses `ShellExecute` semantics, so `.lnk`, documents, folders, `http(s):`,
  `mailto:`, `ms-settings:` and `shell:` locations all work.

**Folder stack (0.10.0).** *Properties → Advanced → Open a folder as a stack*: a click on a folder
shortcut opens a small list at the pointer with what is directly in the folder (hidden and system entries
left out, as Explorer leaves them out; a name starting with a dot is listed, as Explorer lists it), folders
first by name, or newest first; at most 100, with a count of the rest. A click or Enter
opens an entry and closes the stack, a drag takes the real file out (to Explorer, a mail, a program),
*Open folder* shows the folder in File Explorer, Esc or a click elsewhere closes it. The list follows
changes in a local folder; a network share or mapped network drive is read when the stack opens, in the
background, and a folder that cannot be read says so instead of looking empty. The list is not
refreshed while the pointer is over it, so rows do not move under a click. Shift+click or a middle click
on the icon opens the folder in File Explorer as before. A folder on a local fixed drive that is not there is
drawn as a missing shortcut is (§2.1, 0.17.1): a click says *This folder is not on this PC* with its path, and the menu
has no *Repair…*, since there is no program to look for; a folder on a removable or network drive that is not there
opens in File Explorer, as before.
Drag a file inside the stack onto a program, a batch file or a shortcut there to open the file with it
(0.11.0); it goes the way a drop onto a shortcut of the bar goes, with the same checks. A shortcut to a
folder takes no drop: the shortcut file says so itself, so its target is not asked.
The stack has the dialogs' colours, as the Transfers window has (0.20.0, review 70 E5; until then the bar's theme,
which a custom theme with light text on a pale background made unreadable): its lines *N more* and *This folder is
empty* in the dialogs' hint colour at full strength, where they were the text colour at 0.7.

**Health light (0.9.0).** *Properties → Advanced → Health check* gives a shortcut a light in its top-left
corner: `ping host`, `tcp host:port`, or an `http://` or `https://` address that must answer 2xx or 3xx
(redirects are not followed). Every 30 s to 10 min (a minute by default), each check limited to 5 s;
green is up, red is down, grey is not known yet. The tooltip has the latency or the reason, and since
when; an address is shown, logged and notified by its scheme, host and port only (it may carry a token).
Lights and command tiles inside a group start with the bar, not when the group is first opened.
**Approval (owner's decision on review 21 H1):** a check contacts nothing until it is approved on this
PC, as a command tile runs nothing. Typing a check where there was none, or editing one already approved
here, approves it on saving *Properties*; a check that came with the bar from elsewhere (sync, a restore,
an import, a hand-edited file) shows a faint grey dot, stays paused after any *OK* in *Properties* (even
one that changes its interval), and is approved only with *Approve health check…* in the icon's menu,
which shows the whole check, the host it contacts (in its `xn--` form for international names, without
user info) and its interval, with *Cancel* as the default. A check whose address would read differently
from what is contacted (an escaped bidi override or zero-width character) is refused. In both approval
windows *Approve* is enabled only once the whole text has been scrolled into view. The approval covers the check
as written back and the interval, so a change of either on any PC needs approving again; it is kept with
the command tiles' in the local `command-trust.json`. A change goes to the log under *Health*, and to a notification when *Notify me* is ticked. `tcp`
works where firewalls drop pings; no check needs administrator rights.

### 2.2 Group (a folder of items)

A group is a folder: it holds its own ordered list of shortcuts. Its properties
dialog is the same form with Location and Parameters disabled:

| Field | Notes |
| --- | --- |
| Name | Required. |
| Icon | Default = the system folder icon. *Change icon…* / *Use default* as for shortcuts. |

- Clicking a group opens a **popup grid** anchored to its icon showing the group's
  items, using the same grid control and the same context menus. The popup closes when
  an item is launched or when you click outside it.
- Drag an item onto a group icon to move it into the group. Drag an item from the
  popup onto the main bar to move it out.
- Groups cannot contain other groups (one level deep). Removing a group asks for
  confirmation and removes its contents too.

### 2.3 Windows items (ready-made shortcuts)

*Add Windows item ▸* (the reference app's "Add special item") inserts a ready-made
shortcut for a Windows location or tool. They are ordinary shortcuts afterwards
(editable, removable). Catalog, updated for Windows 10/11 while keeping the reference set:

| Menu entry | Location |
| --- | --- |
| This PC | `shell:MyComputerFolder` |
| Network | `shell:NetworkPlacesFolder` |
| Network Connections | `shell:ConnectionsFolder` |
| Control Panel | `shell:ControlPanelFolder` |
| Printers | `shell:PrintersFolder` |
| Settings | `ms-settings:` |
| — | |
| Recycle Bin | `shell:RecycleBinFolder` |
| Show Desktop | `special:show-desktop` (toggles the desktop via the Shell COM object) |
| Search | `search-ms:` |
| Run… | `special:run` |
| — | |
| File Explorer | `explorer.exe` |
| Calculator | `calc.exe` |
| Notepad | `notepad.exe` |
| Paint | `mspaint.exe` |
| WordPad | `write.exe` (hidden when not installed, e.g. Windows 11 24H2) |
| Command Prompt | `cmd.exe` |
| Windows Terminal | `wt.exe` (hidden when not installed) |
| Task Manager | `taskmgr.exe` |
| — | |
| Desktop / Documents / Downloads / Pictures | the user's known folders |

`shell:` locations are launched through `explorer.exe`; `special:` locations are
handled in-app. Icons for `shell:` folders are taken from their CLSID parsing names.

### 2.3a Installed apps (0.8.0)

*Add app…* (icon and empty-space menus) lists every app the Start menu shows, read from
`shell:AppsFolder`, Microsoft Store apps included, with their icons; the list filters as you type (case,
width and Chinese handled as in search) and marks what is already on the bar. Ticked apps become
shortcuts named as the Start menu names them, right after the clicked icon or at the end. A desktop
program is stored as its real path, so the running badge, switching and the missing check work as for
any program: an entry that is a path (below a known folder or plain) is that path, and an entry under an
id the program registered (`Chrome`, `Microsoft.AutoGenerated.{…}`) is the `.exe` its Start menu
shortcut starts, when it starts it without arguments (Chrome's and Edge's note of where they were
started from does not count). An id whose shortcut adds arguments keeps the id and loses the badge and
switching. A Store app is stored as `shell:AppsFolder\<app id>` and started through Explorer; links of
any kind (`https:`, `steam:`) stay links. Before 0.8.0 the usual way
to get a Store app onto the bar was to make a desktop shortcut first.

### 2.3b Import (0.9.0)

*Import…* (icon and empty-space menus) lists what other programs keep on this PC, grouped by where it comes
from, with icons: the taskbar's pinned shortcuts and the desktop's shortcuts and links (a `.lnk` becomes its
target when that is a file, with its arguments and *Start in*), Windows Terminal profiles (`wt -p "<profile>"`),
WinSCP and PuTTY sessions (from the registry, and a portable WinSCP's `WinSCP.ini` when that WinSCP is on the
bar), and the hosts of `%UserProfile%\.ssh\config`, wildcards left out (`wt ssh <host>`, or `ssh <host>`
without Windows Terminal). What is on the bar already, by its location and parameters, is marked and left
unticked by *Select all*. Ticked items go right after the clicked icon or at the end; on the bar itself they
can go into a group per source instead (*Taskbar pins*, *Desktop*, …). A source that cannot be read is skipped,
and a name that could not stay one argument (a quote, a line break, a leading `-`, a `;` for Windows Terminal,
what a shell would act on in a host) is not offered.

### 2.4 Special icons (active icons)

A special icon has behaviour of its own: a click action, a live value, drops of files onto it
and a kind-specific properties dialog. Since 0.15.0 the clock, every monitor (CPU, disk, memory, battery, network,
microphone, volume) and the command tile have *文字外觀… / Text look…* in their menu and as a button in their own window:
the text icon window's Widget mode sets the look of the text they draw, saved as `textLook` with the item and drawn at
once, without the widget being made anew (a command tile does not run again; the look is no part of its approval). The
font and the colour go to the value and its caption, the size, the weight and up or down to the value. The colour is the
normal state's: a value's warning and alarm colours (orange, red) still win; on a plate without a colour of its own the
text is white or near-black, whichever reads better. The plate is the tile's fill, with a text icon's tile corner. The
ring's and the bar's value is made smaller where it would not fit; the number style's box already does that. While the
bar is see-through, text in a chosen colour keeps an edge in the tone that stands out from it, and none on a plate. The
Drive bucket and the sound replayer, which draw a picture with a short text only while busy, and Voice and Send to PC,
which draw a glyph, have no text look.

Since 0.16.0 (the owner's request) the same widgets' names have a look of their own, set in the window's second part,
名稱 / *Name*, and saved as `nameLook` with the item (synced with it; a version before 0.16.0 keeps it unread). Absent is
the name as before, pixel for pixel, the value's font and colour still reaching the caption inside the tile. Present:

- the name under the tile, while names are shown, has the look's font (the bar's after it), size in the bar's units, bold,
  colour, plate and up or down (its percent of the name's line, the bar's name size × 4/3), as a row line's caption has
  them; what it leaves out is the bar's name's (its size and weight, the theme's colour). A name wider than its cell at
  the look's size is made smaller to fit rather than widening the cell, and a name too long even at the bar's size is cut
  with an ellipsis as before. It keeps the see-through edge a caption has;
- the caption inside the tile (the bar style's and the number style's, where the widget's name stands) takes, field by
  field, the font and the colour the look sets, else the value's as before, and the bold the look sets, else its own (the
  value's bold never reached it); its size, place and the tile stay the tile's (the look's size, plate and up or down do
  not apply there). So a name look that sets none of those three leaves that caption exactly as it was without one.

Since 0.20.1 (plan 54, the owner's request) the name itself is typed in that part too, by the rule of the widget's own name
box: any text but an empty one, without a limit. A name left as it was is not written. From the bar's menu OK renames the
item as the names table does, with the looks in one save; from the widget's own window the name goes to its name box and
waits for that window's OK. The other part's text stays read-only: it is what the widget shows now. For *This PC's name* it
is the tile's name, not the PC's. A caption inside a tile that is the item's name (clock, command tile, This PC's name) and
the clock's notices follow a rename without the tile being made anew.

Available now from *Add special icon ▸*:

- **CPU usage** — the processor's busy percentage, refreshed every 2 seconds; click opens Task Manager.
- **Disk usage** — how full a drive of your choice is, refreshed every 10 seconds; click opens the drive.

- **Memory usage** (0.10.0) — physical memory in use, refreshed every 4 seconds; click opens Task Manager.
- **Battery** (0.10.0) — the charge, refreshed every 30 seconds; amber from 20 % and red from 10 % while
  on battery, green while plugged in; a PC without a battery shows "…". Click opens the battery settings.

- **Network** (0.10.0) — how fast all connected adapters together receive, as the tile's text (`850K`,
  `1.2M`, bytes per second), refreshed every 2 seconds; the tooltip has down and up. As a ring or bar it
  is the download rate against its own peak of the last two minutes. It only reads Windows' counters,
  adapter by adapter: an adapter's filter layers are left out, and when an adapter has a gateway only
  those with one count, so the same traffic is not counted several times.
  Click opens the network settings.

All of these draw the value in a design you pick (ring, bar or number) with green/amber/red levels, and
their tooltips end with a line of the last 60 samples (`▁▂▃▅▇█`; the network's against its own peak). The
number design writes the tile's name under the number from 48 px icons on, cut at its end with `…` when it is
too long; at smaller sizes, and when the bar shows labels (the label names the tile), the name is left out and the
number is centred (the tooltip names the tile, 0.11.0 and 0.12.0).
A value of up to nine characters is made smaller to fit the tile ("100%"); a longer text, such as a command tile's
first line, is cut with `…` at its own size (0.11.0).

- **Google Drive Bucket** — a Google Drive folder. Drop files or folders on it to upload them
  (progress ring on the icon; same-name policy: keep both, replace or skip); click to open the
  folder in the browser; **Ctrl+click** or *Browse…* opens the Bucket Viewer, an Explorer-like
  window to browse the folder, open files, *Download to…* a local folder, drag items out to the
  desktop or Explorer (they are downloaded first), and drop files in to upload. Needs full Drive
  access, which the app asks for the first time (see the sync section for the credentials setup).
  **Paste (0.10.0):** `Ctrl+V` on the focused bucket, or *Paste* in its menu, uploads what the clipboard
  holds: copied files and folders; otherwise a picture, as `Screenshot 2026-11-06 143005.png`; otherwise
  text (up to 10 million characters), as `Pasted text … .txt` in UTF-8. Text is asked about first, with
  its length and its first 200 characters, since it may just be what was copied last (a password); the
  question's default is *No*, so Enter right after `Ctrl+V` sends nothing. Files and pictures go without
  a question. The same-name policy applies.

- **Sound Replayer** — press and hold the icon to record from the microphone (only while
  stopped); release to play the recording back in an endless loop; a single click stops it.
  A click while stopped replays the last recording. Shows REC / LOOP on the icon, over SOUND.

- **Microphone** (0.10.0) — a click mutes or unmutes the default microphone (the one meetings use, else
  the general default) for every program. `ON` in green while on, `MUTE` in red while muted, `—` when
  there is no microphone or Windows' audio calls fail (the tooltip says which; app.log has the reason);
  it follows mutes made elsewhere within 2 seconds. As a ring or bar it shows the microphone's level.
  Windows' audio is asked off the bar's own thread (0.11.0): a call or reading that has not answered after
  10 seconds shows `—` ("cannot be reached") until it answers, and a reading taken while a click's mute was
  under way does not put the old state back.

- **Volume** (0.11.0) — the speakers' volume as a ring, bar or number. The mouse wheel over the icon
  turns it up or down 2 points a notch (turning up unmutes), a click mutes or unmutes; red with `MUTE`
  while muted, `—` when there are no speakers or they cannot be reached (the tooltip says which). It
  follows changes made elsewhere within 2 seconds. A touchpad's small scroll steps add up to whole notches
  (what is left of one is dropped when the pointer leaves the icon or the direction changes). A scroll of the
  bar that brings the icon under the pointer goes on scrolling the bar: the wheel is the icon's when the
  scroll begins on it, or after a pause of 0.4 seconds. Steps and clicks are carried out as the microphone's
  are: one at a time, the notches that come meanwhile in one step, `—` after 10 seconds without an answer.

- **Voice** (0.11.0) — a click makes the bar listen for one spoken name, as the voice hotkey does (see *Voice
  launch* in §6.1). Nothing to set; its tooltip shows the language it listens in.

- **Computer** (0.18.0, plan 42 WP3) — one of the user's other PCs, from Neighbors (see *Neighbors* in §2.4's Send to PC
  part). It is not in the menus' list of special icons: the map's *Add to the bar as a Computer icon* adds it, at the end
  of the bar, at once. It keeps the PC's device id (its identity: one icon per PC) and what it last saw of the PC (name,
  addresses, when the card was updated; `deviceId`, `deviceName`, `addresses`, `updated` in its settings), and syncs with
  the bar. Its caption is the PC's name, and follows a renamed PC while it is still the PC's old name (saved and synced
  once, as a Send to PC icon's); a caption the user gave in the names table stays, and the original name there is the
  PC's name as last seen. The tile is the PC glyph (E977) in the tile's text colour. Two states:
  known, and *not in Neighbors* when the cards were read and its PC's is not among them (the glyph at 45 %, a line in
  the tooltip). While the direct connection is on (0.19.0 WP6): online, a dot 9 units across in the gauges' green at the
  tile's lower right, ringed by 1 unit of the bar's background colour (the system's highlight colour under High
  Contrast); not online, no dot; *not in Neighbors* stays the faint glyph; the tooltip's first line is *Online* or
  *Offline*. It follows its PC's card at once (what
  it keeps, its tooltip, its look); what it keeps goes with the bar's next save. Tooltip: the name;
  on its own PC *(this PC)*; each address (or *No address*); *updated* …. A click (or a double-click, as set), and the
  voice saying its name, open a small window: the name, under it *Online* or *Offline* while the direct connection is on,
  the addresses in a read-only box with Copy, when the card was updated, and *Send files…* at the left of Copy (Windows'
  file picker, several files; they go as dropped files go; greyed, with the reason in its tooltip, while the PC is
  neither online nor taking files through the sync place; not on this PC's own icon). Properties does nothing more. Files dropped on it go to its PC (0.19.0 plan 44 WP4, see *Direct connection*
  in §2.4): directly while the PC is online; else through the sync place, as a Send to PC icon sends, while that PC
  takes files there; else nowhere, and the notice says the PC is not online and does not take files through the sync
  place. The notice always says which way (*Sent … to … directly.*, *… is not online: … goes through the sync place.*).
  Folders are refused as a Send to PC icon refuses them; files dropped on this PC's own icon are refused. While files
  go directly the tooltip's first line is *Sending report.pdf… 42 %*, and the icon's window has that line with *Cancel*.
  Since 0.20.0 (plan 45 WP1) a dropped folder goes too, directly only, as one folder with its paths (see *Folders over
  the connection* in §2.4), after the files and folders dropped before it; while the PC is not online it is not sent
  and the notice says it waits for that (*a folder goes only while that PC is online.*), and the files dropped with it
  go the way that is open. The notice for several things sent says how many items.

- **Send to PC** (0.10.0; through Google Drive since 0.11.0) — drop files on it (or `Ctrl+V` with it
  focused) to send them to another PC that uses the same sync folder, or is signed in to the same Google
  account with the app's credentials; its properties pick the PC. The icon shows an outbox tray (📤), also an
  icon made before 0.11.0. With Google the inbox is the same
  layout inside the app's own `DesktopIconGrid` folder on Drive (`inbox/<device id>/`), which the basic
  Drive permission covers, and whoever can sign in to that account with the app can send. **Receiving is off until you ask for it:**
  a PC takes part only when *This PC also receives files* is ticked in the properties of a *Send to PC* icon on
  that PC, or *Receive files from my other PCs* (options and tray menus) is ticked. The box is ticked for a new
  icon; an icon that arrived with a synced bar shows it unticked, and saving its properties turns receiving on only
  when the box is ticked (0.11.0). While the menu item is on, the box shows ticked and cannot be changed. Both are
  kept on the PC and not synced. Since 0.13.0 the icon can be added before Sync across PCs is set up: it goes on the
  bar without a PC, and a notice that opens the Sync window says to set up sync and then choose the PC in its
  properties. Nothing is announced and the PC does not receive; its tooltip and a click say no PC is chosen yet, and
  files dropped or pasted on it are refused. Once sync is set up, its properties start with the box ticked, as for
  a new icon, because a note kept on this PC (beside the marks, never synced) says it was added here; an icon with no
  PC that arrived from another PC starts with the box empty. Until sync is set up, the properties of an icon already
  on the bar only say where sync is set up. A PC that takes part has a folder `inbox\<device id>` in the sync folder (or on
  Drive) with a `device.json` that says its name; only a PC with one is offered and can be sent to. When receiving
  is turned off (the menu item cleared and no icon of this PC with the box ticked), the PC takes its `device.json`
  back within a minute: the others stop offering it, and files already waiting for it stay until it receives again.
  The properties open at once and look for the other PCs in the background (↻ looks again; a failure is said on
  the status line); nothing is said to the others or changed until OK. OK needs a name and either a PC or the box
  ticked, so the first PC can be set to receive before there is another to choose. Through Google Drive a look that
  failed is tried again after 1, 2, 5, then every 15 minutes (opening the properties ends the wait), a renamed PC
  shows its new name, and a folder deleted on Drive is made again. A sent file is copied into the target's inbox
  (up to 2 GB; folders are not sent). The receiving PC looks once a minute while the bar runs, moves
  what waits (at most 20 files and 4 GB per look, and never leaving less than 1 GB free on that drive; a
  file that has to wait for space is announced once, with its size and the space there is, after the notice of
  the files received in the same look) into its
  receive folder under a free name (Downloads unless another was chosen in Settings ▸ Send to PC / Sync, below; until
  0.14.0 always Downloads), marks it as downloaded from another computer
  (so SmartScreen and Protected View apply), and shows a notification that names that folder. Nothing received is opened. A file
  arrives once, as a plain file: read-only and hidden attributes do not travel, it is marked before it
  gets its name, and when the drive keeps no such mark the notification says so. Files that Explorer
  reads and follows just by showing their folder (`.url`, `.lnk`, `.scf`, `.library-ms`,
  `.searchConnector-ms`, `.search-ms`, `.website`, `.pif`, `.appref-ms`, and `desktop.ini`) arrive with
  `.received` added to their name: they are shown as plain files and nothing in them is followed;
  remove the ending to use one.
  Whoever can write to the sync folder can send, as they can change the synced bar. Not in: a click
  that opens the received file's folder.

  **Directly while its PC is online** (0.20.0 plan 45 WP2). While this PC's direct connection is on (see *Direct
  connection* in §2.4) and the icon's PC has a card in Neighbors, the icon goes the Computer icon's way: dropped or
  pasted files go over the direct connection while that PC is online, by the same code (`PcSends`, named
  `ComputerSends` in 0.19.0), else through the sync place as above. The notice, titled with the icon's name, says
  which way, in the Computer icon's words with the PC's name from its card (*Sent … to … directly.*, *… is not online:
  … goes through the sync place.*). The icon has the Computer icon's green dot while that PC is online, and its
  tooltip starts with *Online* or *Offline*, then *Sending report.pdf… 42 %* while files go directly. An icon for this
  PC (it came with a synced bar) never goes directly. Without the direct connection, or without that PC's card, the
  icon works, says and looks as in 0.19.0. Its properties and its click are unchanged. A folder (WP1) goes as on a
  Computer icon, only directly; offline, with that PC's card, it waits for that PC to be online; without the card it is
  refused as in 0.19.0 (*only files can be sent, not folders.*).

  **Settings ▸ Send to PC / Sync** (0.14.0; *Send to PC* until 0.17.1) is this PC's own tab; nothing on it travels with the bar:
  - *This PC's name* (A3) is the one name the others use for this PC: in their Send to PC lists and the captions
    made from it (`Send to {0}`), in the notices for files it sent, for the copies it saved ("saved by"), and in the
    log. It is the Sync window's *Device name* (the same value, kept in `sync.json`, at most 64 characters, Windows'
    name for the PC when empty), and it can be set before sync is set up. A PC that sends but does not receive leaves
    a small card with its name (`sender-<id>.json`) in the inbox it sends to, so its files are not announced with the
    start of its id; versions before 0.14.0 pass the card over. A renamed PC is renamed on the others: a Send to PC
    icon keeps the name of its PC (`deviceName`), and when the PCs are listed (at most every 5 minutes while the bar
    runs and an icon has a PC) and its PC has another name, the kept name follows, and so does the caption while it
    is the one made from the old name; a caption typed by hand stays. Only those two values change, not the icon's
    time of change, so every PC that sees the new name writes the same icon and the next look finds nothing; the
    change is saved and synced like any other. Two PCs may have the same name; a list then shows the first four
    characters of the id after it, `NOTEBOOK (3fa9)`. The start of the id stays only for a PC without a name.
  - *Receive files from my other PCs* is the menu's item (the same value), with its hint.
  - *Folder location* is where received files go: Windows' Downloads folder unless another is chosen (*Browse…*,
    *Back to Downloads*, *Open folder*). It is kept in `sync.json` as `receiveFolder` (not written for Downloads),
    never synced, imported or sent; environment variables are expanded where it is used, and in a portable copy a path
    on the program's drive is written with `%APPDRIVE%`. The folder must be a full name (a drive or a share), within
    Windows' 248 characters, not the bar's data folder or in it, and not the sync folder or in it (a received file
    would be sent on); at Save it must be there or be made, and take a file. A folder that fails is refused with the
    reason beside the box, and the tab shows ⚠. The same rules are checked each time files arrive: when the folder
    cannot be used then (a stick pulled out), the files go to Downloads, one warning names the folder and the file,
    the log has a Warning, and the setting stays. The free-space rule counts on the folder's drive.
  - *Sync across PCs* says how sync is set up (a sync folder, Google Drive, or not), with the button that opens the
    Sync window over Settings; when it is not set up, a hint says sending and receiving need it.
  - A Send to PC icon's own properties say, on their last line, that the receive folder is in Settings ▸ Send to PC / Sync.
  - *Neighbors* (0.18.0) has *Show this PC and its network addresses to my other PCs* (see Neighbors below).

  **Neighbors** (0.18.0, plan 42) — each PC's card in the sync place, so the others can show it and its addresses. The
  addresses are shown, never used: nothing is sent to them, no socket is opened, nothing is fetched from the web.
  - The card is `neighbors\<device id>.json` in the sync folder, or in a `neighbors` folder in the app's folder on Google
    Drive (the oldest when two were made at once), with `id`, `name`, `addresses`, `updated` (UTC) and `version`.
    Since 0.20.0 also `receives` (plan 51 WP3): `true` or `false`, whether this PC takes files now, as its direct inbox's
    rule says (receiving on, or a Send to PC icon of this PC with its box ticked, and a sync place). A card that has no
    such field (0.18.0 and 0.19.0 write none), or one that is not `true` or `false`, does not say; the card is taken all
    the same. 0.18.0 and 0.19.0 read a card with the field as before: their reader skips a field it does not know. The
    card is written again when that changes (the menu item, Settings, the offer's click, a Send to PC icon added or
    removed; seen by the inbox's next look), keeping its `updated`, and once at the first start of
    0.20.0 over a card that does not say yet. It is another PC's claim: it decides nothing here but the text below, and
    a drop is still tried (the card can be a minute old).
  - Its addresses come from the interfaces that are up, not loopback and not tunnels: IPv4 without 169.254, IPv6 global
    and unique-local (fc00::/7) without link-local and temporary ones; IPv4 first, and within each, interfaces with a
    default gateway before those without (virtual adapters such as Hyper-V, WSL or Docker have none), Windows' order
    otherwise; at most 8 after that ordering.
  - It is written at start once sync is set up, when the place or this PC's name changes (the Sync window closed,
    Settings saved), and 5 s after the last change of the network's addresses; and only when the name or the addresses
    differ from the card there, so a start does not rewrite it and `updated` is the time of the last real change. Every
    touch of the sync folder (the card, the listing, the watcher) is made off the bar's thread, so a share that does not
    answer does not freeze the bar; a watcher that fails is made again at the next look. A sync folder that is not
    there (a share that dropped, a drive not plugged in) is a failed look, logged once until one works again: the map
    keeps what it last read, no Computer icon is said to be gone, and nothing is made there; only a sync folder without
    a `neighbors` folder has no cards. Through
    Drive a failed look waits 1, 2, 5, then 15 minutes, as the inbox's does.
  - *Show this PC and its network addresses to my other PCs* (Settings ▸ Send to PC / Sync ▸ *Neighbors*) is on unless
    turned off; it is this PC's (`shareNeighbors` in `sync.json`), never synced. Off, this PC's card is deleted at once
    (once per place) and not written again; this PC still reads the others.
  - The others' cards are read once a minute, and on a sync folder also 2 s after the folder reports a change. Only the
    cards whose size or time changed are read again; on Drive the others are not downloaded. At most 64 cards, the newest
    first. A card is taken only when it is at most 16 KB, its `id` is a device id and its file's name; its name is trimmed,
    cut to 60 characters and shown as written, else the id's first 8 characters; an address only when it parses (IPv4 in
    its plain dotted form only), when it is one this PC would put on its own card (no loopback, 0.0.0.0, multicast,
    link-local or IPv4-mapped IPv6 address), and as the parsed value writes it. A card that fails is passed over and logged once,
    never deleted.
  - **The map** (Settings ▸ Send to PC / Sync ▸ *Neighbors*, WP2): this PC's card at the left (132 units wide: the PC
    glyph, its name, *This PC* and its first address), a line from its middle to a trunk 22 units to its right, and a
    branch to each other PC's row. The rows are a list (one selected, the keys a list has, read by a screen reader as
    the name and its second line); the lines and the glyphs say nothing to it. A row is 48 high, 6 apart, a 1-unit border
    with corners of 4: the PC glyph, the name (cut with an ellipsis), then the first address (or *No address*) · *updated*
    today with the time, yesterday, so many days ago up to 30, then the date. Its tooltip has every address, one per
    line, and the full date and time. By name, ignoring case; this PC is never a row. Four rows are in view (210 units),
    then the map scrolls, lines and all, and this PC's card stands at the top instead of the rows' middle. No other PC
    yet: one line says so. Before sync is set up: one hint and the button to the Sync window instead of the map. ↻ at
    the group's top right reads the cards again; the group waits (the wait cursor, ↻ greyed) while it does.
  - A row's menu (right-click, Shift+F10, the Menu key): *Copy address* (the first; greyed without one) and *Remove
    from Neighbors…*, which asks first (Cancel is the default) and then deletes that PC's card from the sync place at
    once, not undone by Settings' Cancel; the PC shows itself again the next time the program runs there.
  - A row's menu also has *Add to the bar as a Computer icon* (WP3, first): the icon is on the bar at once, whatever
    Settings' Save or Cancel does then; greyed, with a tooltip that says so, when the PC has its icon already. Removing a
    PC from Neighbors leaves its Computer icon, which then shows *not in Neighbors*.
  - The map follows the cards while Settings is open, and reads them again after the Sync window closes over it.
  - While the direct connection is on (0.19.0 WP6), each row ends with a dot 8 units across and a word, centred on the
    row: online, the dot filled in the gauges' green and *Online*; not online, a ring in the hint colour and *Offline*.
    The row's spoken name ends with the word. The rows follow a PC coming online or going.
  - A PC whose card says it does not take files (0.20.0 plan 51 WP3) has a tag *Not receiving* in its row, left of the
    state, as the Sync window's *Linked* tag is drawn (a thin frame and the text in the row's text colour); the name and
    the second line are cut before it, and it is never cut. Its tooltip: *That PC is not receiving files now. On that
    PC click the notice on its bar, or tick “Receive files from my other PCs” in the menu.* The row's spoken name has
    the tag's words before the state. The same sentence is a line under the state in that PC's Computer icon's tooltip
    and window, and in the tooltip of a Send to PC icon for it (whichever way the icon would send). None for a card that
    does not say or says it receives, a Computer icon's kept card (the PC gone from Neighbors), or this PC.

  **Direct connection** (0.19.0 "Direct", plan 44) — two of the owner's PCs that both have it turned on
  keep one WebRTC data connection between them while both run; *Online* means that connection is open now. It is set up
  through the sync place, the one thing both PCs trust, and nothing else.
  - The engine (WP1): the WebRTC library SIPSorcery 10.0.21, the program's second package (the owner's decision,
    2026-12-05), in the app only; Core holds the door (`Sync/Direct/IPeerLink`: make an offer, take an offer and
    answer, take an answer, send text or bytes, events for open, closed and a message) and every rule that can be tested
    without the engine; one class in the app (`Services/PeerLink`) speaks to it. A data channel only, named `dig`: no
    audio, video or SIP, and a channel with another name is closed. An offer or answer goes out whole, with every
    candidate gathered (the engine gathers as soon as the connection is made; at most 5 s are waited). The engine's own
    log lines go to the program's log at Debug only (they carry addresses), from its Information level up.
  - Signalling (WP2): `signal\<to id>\<from id>-<session>.json` in the sync folder, the same under the app's folder on
    Drive. One message each way: the offer with every candidate, then the answer; fields `from`, `to`, `session` (32
    hex), `kind` (`offer`, `answer` or `ready`), `sdp`, `created` (UTC). The PC whose device id sorts lower offers; the
    other answers, and says it is there with a `ready` (below). A message is another PC's file, so it is data, read under rules: at most 64 KB; `from` and `to` device ids,
    `to` this PC, `from` and the session the file's name, never this PC itself; the sender has a card in Neighbors;
    `created` within 10 minutes of now either way; the SDP starts `v=0`, has exactly one `m=` line, `m=application … DTLS/SCTP
    …`, a fingerprint line (`sha-256`, `sha-384` or `sha-512` with exactly 32, 48 or 64 hex pairs; no SHA-1, review 59
    S4) and no control character but tabs and line ends; an offer only from a PC that offers to this one; an answer only
    for the session this PC offered and still waits on (two minutes); a `ready` without an SDP (absent or empty) and only
    from a PC that answers this one; never a session this PC took before: the sessions taken (offers, answers, readies)
    are remembered while a message of them could still pass, so the same file put back changes nothing, while a new
    session from that PC is a new try (S1). Anything else is dropped and logged once. The addressee deletes each message it read, whether it passed or not, and
    those in its folder older than 10 minutes unread; it reads at most 16 in a look, the newest; of two offers from one PC
    only the newest is answered. Nobody deletes another PC's folder or anything there not named as a message. A missing
    sync folder is a failed look, and nothing is made there. A failed try waits 1, 2, 5, then 15 minutes for that PC; at
    most 8 PCs, the first by name.
  - Who the other PC is: its DTLS certificate must match the fingerprint in the SDP that came through the sync place;
    the engine checks that itself and closes the connection otherwise (shown by a test both ways: a changed fingerprint
    in the answer or in the offer never opens).
  - The connection and *Online* (WP3, `DirectService` in the app, `DirectPeer` in Core): while this PC's switch is on
    (`directConnect` in `sync.json`, off by default, this PC's alone; Settings shows it, WP5) and its card is shared, one
    connection with each other PC that has a card, at most 8 by name. ICE servers: the STUN server of the setting only
    (`stunServer`; absent is `stun.l.google.com:19302`, empty none, so only the same network connects); no TURN; the
    engine makes no mDNS candidates. When the channel opens each side sends `hello` (`id`, `session`, `version`) first;
    anything else first, bytes or a text over 1 KB before it, or the wrong id or session close the connection.
    *Online* is the channel open and the other's hello passed. A keep-alive every 20 s; no word for 60 s closes it; a
    connection not online 60 s after its answer (the offerer: 2 minutes for the answer and then 60 s) closes too. A PC
    whose card goes (removed, sharing off there, out of the eight) is closed and nothing is taken from it. The switch or
    the share off closes every connection at once and empties this PC's signal folder. A try: at start, when a card
    comes or changes, when the switch goes on, 5 s after the network's addresses change, and after a connection closed
    (at once after one that was online). The own signal folder is made while on, watched on a sync folder (2 s quiet,
    off the dispatcher, made again after an error), looked at once a minute, and every 5 s while an offer waits. An
    offer not answered in two minutes is taken back from the other PC's folder by its sender (only that file). A PC
    that offered and was not answered waits 1, 2, 5, then 15 minutes before it offers again, counted from the moment
    the try failed (review 60 T2).
  - The answering PC's `ready` (review 59): written by the PC whose id sorts higher, to each PC that offers to it, at its
    start while on, when its switch goes on, when that PC's card comes or changes, and 5 s after its addresses change
    (each at once, and each starts its count for that PC over), and after a connection it answered closed without
    having been online, then only when its own count for that PC is due: 1, 2, 5, then 15 minutes from the failure, so
    two PCs that cannot reach each other do not try every minute; a connection that came online starts the count over
    (review 60 T1). Its earlier `ready` to that PC is taken back first,
    so at most one waits there, and those written are taken back when the switch goes off. Its only effect on the PC that
    offers: when it has no connection and no waiting offer to that PC, the back-off for it starts over and a step
    follows (an offer), at most once a minute for each PC; the rest are read and dropped, logged at most once a minute.
    So a PC started after the other's offer went unanswered is online within seconds, not after the back-off.
  - Addresses: the engine offers its host candidate on the interface of the default route (the engine's default), so
    a PC whose default route is a VPN offers the VPN's address.
  - The setting (WP5): Settings ▸ Send to PC, the Neighbors group, under the share switch: *Connect directly to my
    other PCs*, with a hint (what it shows and sends; set up through the sync place and encrypted between the two PCs),
    and *STUN server:* (`host:port`, `stun.l.google.com:19302` until changed; enabled only while the switch is on; a
    hint that it is asked only for this PC's address and no file passes through it, and that empty connects only PCs on
    the same network). A text that is not a host (a name of letters, digits and hyphens in dotted parts, an IPv4
    address, or an IPv6 address in brackets) and a port from 1 to 65535 is refused under the box and in the tab's usual
    line, so Save waits; while the box is not in use nothing is refused and the stored server stays. The default is
    stored as absent, so a later default follows; empty is stored as none. With sharing off the switch is greyed and
    off in effect, and keeps its value. Off closes every connection within seconds and empties this PC's signal
    folder. No firewall rule is made.
  - Files over the connection (WP4, `FileTransfers` in Core): JSON text messages and the bytes as binary messages of
    at most 16 KB. `file` (`transfer`, 32 hex; `name`; `size`; `sha256`) → `accept` or `refuse` (`reason`: `off`,
    `too-large`, `no-room`, `bad`, `disk`) → the bytes → `done` → `received` or `failed` (`reason`: `hash`, `size`,
    `disk`); `cancel` from either side. One file at a time to each PC, the rest wait in order; the sender hashes the
    file first and holds back while the channel has more than 1 MB waiting. The receiver takes a file by the inbox's
    own rules and code: only while this PC takes files (receiving on, or a Send to PC icon here, as the inbox decides),
    at most 2 GB, with room (`FolderInbox.HasRoom`, 1 GB always left), into the receive folder (Downloads when the
    chosen one cannot be used, with the inbox's warning), the name through `PlainName` (a path is never a path: `\`
    and `/` become `_`; `.lnk`, `.url`, `desktop.ini` … get `.received`), never over a file (`name (2)`), written as
    `.part`, its SHA-256 checked at `done`, then marked as downloaded and named (`FolderInbox.Deliver`, the inbox's own
    last steps) and announced with the inbox's notice and the sender's name from its card. A connection that closes, a
    wrong hash, a short file or a cancel leaves nothing. More bytes than `size`, a binary message over 16 KB (review 59
    S3), bytes with no file, a `done` with no file, a second `file` before the first ended, or a text over 4 KB (32 KB
    since 0.20.0, for a folder's deep paths) close the connection. The other PC's `reason` is its own text: only these
    words choose what the sender's notice says; another is told as "could not keep it" and logged at Debug as printable
    ASCII, at most 40 characters (S2). A message type this version does not know is left alone.
  - A file refused because this PC does not take files (`off`; 0.20.0 plan 51 WP1, WP2). **Here**, besides the log line,
    the bar offers to turn receiving on, in a row above its notice row: *Laptop tried to send a file here, but this PC is
    not receiving files. Click here to start receiving.*, the name from the sender's card (the inbox's name rule, never
    the message's text). A click on the row turns *Receive files from my other PCs* on, by the menu item's own path
    (its tick, Settings' box and the inbox follow; the next file from that PC is taken at once), and the notice row
    says *This PC now receives files. Send again from the other PC.* for 10 s; the refused file is not asked for again.
    ✕ takes the offer away; it goes by itself after ten minutes, and when receiving is turned on another way (the menu,
    Settings, a Send to PC icon). Nothing is turned on without the click. At most one offer for each sending PC in ten
    minutes (`RefusedNotices`: a batch of 20 files is 20 refusals and one offer; each keeps its log line); a second
    PC's offer takes the place of the first's. None without a sync place (the click could not turn receiving on then):
    the log line only. Folders count as files. **At the sender** the notice's words for it are *that PC is not
    receiving files now. On that PC click the notice on its bar, or tick “Receive files from my other PCs” in the
    menu, then send again.*, without the sync place's "give it a minute" (over the connection the setting counts at
    once); through the sync place the words are as before. A 0.19.0 receiver offers nothing, and the words still name
    the menu item.
  - Folders over the connection (0.20.0 plan 45 WP1, review 64 Q2–Q4; `FolderSend` and `FolderReceive` beside
    `FileTransfers` in Core). A folder goes only directly, and only to a PC whose `hello` says 0.20.0 or later; the
    inbox in the sync place stays files only.
    - **The sender** walks it on a worker before anything goes: files only; a link inside it (a symbolic link, a
      junction or a mount point: a reparse point with a link target) is neither followed nor sent, while any other
      reparse point, such as the one OneDrive puts on every file and folder it keeps, is walked and sent as what it is
      (review 70 E1; `FileLinks.IsLink`, which the sync place's cards and signals use too); an empty folder inside it
      is not made on the other PC. The notice says how many links were left out (*1 link(s) in "Trip" were not
      sent.*); a folder with nothing but links in it is not sent (*"Trip" has nothing to send (only links inside).*);
      one with nothing in it at all goes, and the notice says it was empty (*The empty folder "Trip" was sent to
      Laptop.*) (review 70 E2). The limits: 5,000 files, 16 folders down, 2 GB a file, 20 GB in all. Over one, nothing
      is sent and the notice says which (*the folder is over the limit (5,000 files).*). A folder that cannot be read
      whole is not sent in part.
    - **The messages:** `folder` (`transfer`, `name`, `files`, `size`) → `accept` or `refuse`, decided once for the
      whole folder by the file rules, with room for the whole size and the limits again. Then for each file `file` with
      `folder` (the folder's transfer) and `path` (the folders between, `/`-separated), without a hash → the bytes →
      `done` with its `sha256` (so the sender reads each file once). These follow one another without waiting; the
      receiver answers each file's `received` as it goes, and the sender keeps at most 64 files or 8 MB unanswered, so a
      cancel or a failure takes effect soon. Then `folder-done` → `received` or `failed`. A failure or a `cancel` names
      the folder's transfer and ends all of it; what of it the sender sent before it heard is dropped.
    - **The receiver** writes into `<receive folder>\<name>.part\`, each file as `.part` inside and named there when its
      hash passed and it was marked as downloaded. At `folder-done` the count and the bytes are checked, and the
      directory gets a name made free again (it may have been taken meanwhile) by a move that never replaces anything.
      Each path is checked before anything is written: relative, `/`-separated, at most 16 folders, no empty, `.` or
      `..` part (else the connection closes); no device name (`CON`, `NUL`, `COM1`… with or without an extension), no
      trailing dot or space, no colon in any part, and no path received before whatever its case (else the folder
      fails); each part then through `PlainName`. One notice for the folder, with its name and its file count (*The
      folder "Trip" (12 files) is in the folder "Downloads".*), whose click shows it.
    - **All or nothing:** a file that fails (its hash, its size, the disk, a name), a cancel at either side, or a closed
      connection removes the whole `.part` directory; one that lands while a file of it is being delivered (held by the
      mark, or moved in after) removes that file and the directory again when the delivery ends (review 68 C1). More files or bytes than the `folder` message said, a path that
      leaves the folder, a `file` for a folder that is not open, or a second `folder` before the first ended close the
      connection.
    - **Names in the way:** a file or a folder in the way counts for both kinds, under the name and under the name +
      `.part`; a folder's number goes after its whole name ("v1.2 (2)"). This also fixes a lone file named like a folder
      already there, which before got that name and then failed at its move; it is now "name (2)".
    - **Speed:** the engine's receive window is fixed at 256 KB, so across the internet a transfer is bounded by 256 KB
      a round trip (about 5 MB/s at 50 ms, 2.5 MB/s at 100 ms); 20 GB then takes hours. Nothing promises a time.
  - The Transfers window (0.20.0 plan 45 WP3, `TransferBoard` in Core, `Transfers` and `TransfersWindow` in the app):
    one small window for both ways, so the receiving PC sees a file arrive and can stop it.
    - **The window:** at the lower right of the work area of the screen the bar is on, 12 units from its edges; 360
      wide (by the dialogs' text size), as high as its rows, four in sight, then it scrolls. The dialogs' colours, not
      the bar's theme (review 70 E5: a custom theme with light text on a pale background made it unreadable; until then
      it took the bar's), and the dialogs' font; a title line *Transfers* with ✕. The colours are those of the look the
      dialogs have (`DialogColors`): the light or dark Fluent look (#F9F9F9 / #1B1B1B, #2C2C2C / #FFFFFF), the classic
      look's Window and WindowText, or High Contrast's system colours; the second line in the dialogs' hint colour at
      full strength; the border and the ✕'s hover, pressed and focus looks are those of the dialogs' buttons. On top,
      with no taskbar button and not in Alt+Tab; it never takes the focus when it appears (a click on it is the user's
      own).
    - **A row:** ↑ for sending or ↓ for receiving (Segoe Fluent `E898` / `E896`), the file's or folder's name cut with
      "…", under it the PC (*To Laptop* / *From Study*), a folder's files (`12 / 340`), `42 %`, and from a second of
      measuring on the rate and the time left at it (*5 MB/s · about 2 min left*): what went over the last 5 s, never a
      promise; the time left rounded up (by 5 s under a minute, then by the minute, then hours and minutes). A 2-unit
      line along its bottom says how far: a track across the row in the text colour at 0.2, Windows' accent colour
      over it as far as the row went (the darker shade on a light look, the lighter on a dark one, Highlight under High
      Contrast; the text colour where that is under 3:1 against the background, review 70 E5); a row that failed or
      was cancelled shows the track alone, one done the accent
      across (review 68 C2). ✕ at its right (*Cancel*) gives up that file or
      folder alone: a sending row's own cancel (the Computer window's *Cancel* still gives up all that goes to the PC),
      a receiving row's `CancelIncoming(transfer)`, which leaves another transfer alone. Rows in the order they began.
    - **When:** it appears at once when a transfer begins, on both PCs (review 70 E4; until then after 2 s, so a zip over
      the LAN or an empty folder, which end sooner, never showed it), and goes 3 s after the last row ended; a row that
      ended says *Done*, *Cancelled* or *Failed* for those 3 s, without its ✕, so the shortest transfer is seen for 3 s. Its own ✕ (and Alt+F4) hides it until every row went and a new one begins, so a batch's next file does
      not bring it back; the transfers go on. It is closed only with the program.
    - **What arrives:** `FileTransfers.Receiving` says when a file or folder began arriving (after `accept`), how far
      it is at most five times a second, and how it ended (kept, cancelled at either side, or failed: a wrong hash, a
      refused file of a folder, the disk, or a closed connection), each message numbered, so one raised late on
      another thread never undoes a later one. A file refused before `accept` is never shown.
    - **The setting:** *Show a small window while files are sent or received directly*, on by default, under the
      receive folder in Settings ▸ Send to PC / Sync; this PC's own, `showTransfers` in `sync.json`, never synced. Off,
      the transfers go on unseen. The tooltips' and the Computer window's sending line and the notices at the end stay
      as they were.
  - What the log tells (plan 47 WP1, `DirectStory` in Core): the category `Direct`, in English, every line naming the
    other PC as `NAME (e48334aa)` (the name on its card without control or invisible characters, cut at 40, Chinese
    kept; the id's start alone without a card). The settings it runs with, once while they stay (on: the sync place,
    the folder or *Google Drive*; the STUN server or none; this PC's id start; for each PC whether this PC offers, its id
    being lower, or waits for its offer; off: why). Each try by its number since the start: offer written (its session's
    start) or its offer answered, and *asked for by hand* for 立即重試. How long the sync place took to carry each
    message, from the `created` it says (over 30 s: *the sync place is slow, the connection waits on it*; in the future
    or over 10 minutes old: *the clocks of the two PCs differ by about N s*). The engine's steps, with the seconds since
    the try began: gathering, what was gathered (*2 on this network, 1 from the STUN server, 0 relayed*), the STUN server
    not answering (told by no address from it when gathering ends: the engine has no event of its own for that), the
    address pairs tried, connected *on the same network (192.168.1.20 ↔ 192.168.1.31)* or *across the internet (through
    the STUN server's addresses: …)*, the channel open, then online with the hello. Why it is offline and for how long it
    was online (*the other PC closed it*, *no keep-alive answer for 60 s*, *the connection failed (network path lost)*,
    *its card is gone*, *the switch was turned off*, *the sync place changed*, *the program is closing*, and a few more
    of a try that never came online). The next try (*next try at 19:12:03 (in 2 min; 4th wait)*), or that this PC waits
    for its offer, or that it was tried now because the other said it is here; a word that it is here dropped, and
    which of its three reasons. An offer not answered: whether it is still in the other PC's folder (*not taken: the other
    PC is not running, its switch is off, or the sync place has not carried it yet*) or not (*taken but no answer came
    back*). At Debug: each address gathered, each state of the engine, a keep-alive missed (30 s of silence, once). A line
    is written when something happens: an idle minute writes nothing, and a next try or a wait is said once while it
    stays the same. Never an SDP, a fingerprint, a key, or a signal file's path; the other PC's text only through the
    name's rule. Another sync place ends the tries that wait in the old one (online connections stay) and tries at once.
  - What the log tells of files and folders (0.20.0 review 70 E3, `TransferLog` in Core), in `Direct`, every line naming
    the other PC as the story does, so *Connection log…* shows them; names and paths by the name's rule (up to 260
    characters), the other PC's own words as printable ASCII of at most 40. A file sent: a line when it starts (name,
    bytes) and one when it ends (how: *sent*, *refused there (off)*, *failed here (…)*, *cancelled here* / *there*, *not
    ended: the connection closed*; the bytes that went, how long, the mean rate). A folder sent: a line when it starts
    (its full path on this PC, its files and bytes, the links left out), a line for each file as the other PC answers
    it (*file 3 of 12 received there: "sub/b.txt" (20 bytes)*), and an end line (files answered of its files, their
    bytes, how long, the mean rate, how it ended). A folder received: a line for each file kept, the same way. Past 50
    files the per-file lines are Debug, with an Info line every 100 (*300 of 5,000 files*). A file arriving has a line
    when it begins; every refusal and cancel at the receiving PC has its line with the name. A folder not sent (a limit,
    only links, an older version, one that cannot be read whole) has its line with its full path. Files through the
    sync place have a line each in the category `Inbox` (name, bytes, the name in that PC's inbox, how long; or why not).
  - The buttons (plan 47 WP2, WP3): under the Neighbors map *Check connection*, *Retry now* and *Connection log…* (↻
    stays where 0.18.0 put it, in the group's heading), and the same three in a row's menu. Check and retry act on the
    selected PC, or on every PC listed, and only while the direct connection is on (else greyed, with *Turn on the
    direct connection first.*); the log whatever the switch says. *Connection log…* opens the program's log on its
    `Direct` lines, following the newest; from a row's menu and from a Computer icon's window (left of *Copy*, not on
    this PC's own) on that PC's lines (its id's start as the filter text); *Reset* gives the whole log. A log window that
    stood before a dialog opened over the bar is opened anew, so it can be used beside the dialog. On the map a row's
    *Offline* has a tooltip, asked each time it opens: *Offline: Next try at 19:12:03* or *Offline: Waiting for that PC to
    connect*, then the log's last line of why (in the log's English).
  - *Retry now*: a PC this one offers to is tried at once, its wait cleared (a try waiting for its answer is ended and its
    offer taken back first, so the other answers the new one); to a PC that offers to this one, this PC says it is here,
    at most once a minute (sooner, the log says when the next can go); a try under way there ends in its own way; a PC
    online already is left as it is. Other than that last, a PC gets at most one retry by hand every 10 s, either way (a
    sooner click is logged as *a retry was asked for by hand less than 10 s ago* and does nothing). Each is logged.
  - *Check connection* (`DirectCheck` in Core): one line each, `Check: NAME (id): …`, Info when it passed and Warning
    when not, for each PC checked: the sync place written and cleaned up in this PC's own signal folder (a `check-….tmp`
    file, which no look reads) and how long that took; this PC's card in the sync place and when it was updated; the
    other PC's card, when it was updated (a card changes only when a name or an address does, so its age says nothing of
    whether that PC runs), its version (before 0.19.0: no direct connection) and a network both list (*both are on
    192.168.1.x*) or none (*the connection has to go across the internet*); the STUN server asked once over UDP (a
    binding request, its answer within 5 s, the address in it not read; skipped when none is set; one that does not
    answer fails only for two PCs without a common network, a warning otherwise); the connection now (online for how
    long and which way, or the last reason and the next try); and the closing line, *everything needed is there* (online
    now, or nothing failed) or *not connected yet:* the first failure's fix (start the bar on that PC, update it there,
    wait for the sync place, check the STUN server, or turn its direct connection on and allow the program in Windows'
    firewall on both PCs). One check at a time (the button greyed while it runs) and a PC at most once in 10 s; then the
    connection log opens on its lines. Nothing but the sync place and the STUN server of the setting is contacted.
  - The licences of SIPSorcery and the eight packages it brings are in `THIRD-PARTY-NOTICES.md` (SIPSorcery's sections 1
    and 2 whole and unchanged), next to the program in both zips; *About* has *Third-party notices*, which opens it in
    Notepad. The small zip grows from about 1.6 MB to about 8.4 MB, mostly the cryptography library.

- **Clock** (0.10.0) — the time (`14:05`) on this PC or in a time zone you pick. *On a click* can be
  nothing, a countdown of N minutes, or a Pomodoro (N minutes of work, a break, and again until
  clicked). While it runs the tile shows what is left (green for work, amber for a break), each phase
  ends with a notification, a finished countdown shows `0:00` in red until clicked, and a click while
  it runs stops it. After the PC slept through a phase the next one starts from the wake-up. A zone id
  a PC does not know shows that PC's own time there, and follows a change of that PC's time zone; its
  properties list the id as "not known on this PC" and keep it, so the PCs that do know it are not changed.
  An id that Windows understands without listing it (an IANA id such as `Asia/Tokyo`) is listed with its
  zone's name and the id, and kept as well (0.11.0).

- **This PC's name** (0.19.0, `pc-name`) — after the clock in the menu, any number of them: the tile shows the name of
  the PC it is on, as Settings ▸ 傳送到電腦/同步 has it (`SyncSettings.DeviceName`, the one name of 0.14.0, printable, the
  id's start when empty), so one synced bar tells which PC this is. The item stores no name or id: every PC draws its
  own, and a rename (in Settings or the Sync window) shows at once. Drawn as the widgets' text: centred, in the theme's
  text colour, semi-bold, from 34 of the tile's 100 and made smaller to fit its width less 6 each side; below 16 it
  goes on two lines, broken at a space, after a hyphen or between a CJK and a Latin run (the break whose longer line is
  shortest), else in the middle, each line as large as fits up to the start and never below 16; a line still too wide
  ends in "…". No tile colour unless *Text look…* gives one (text then by the contrast rule); the widgets' edge over a
  picture and while see-through. *Text look…* has 電腦名稱 and 名稱: the value's font, bold, colour, tile colour and up or
  down; a size set there is where the fitting starts. Under the tile it is named 這台電腦 (This PC) until renamed. The
  tooltip: the name, `ID` and the first 8 characters of the id, the addresses this PC's card lists (left out while
  *Show this PC…* is off), and with the direct connection working how many PCs are online. A click or Enter (and the
  voice or type-to-find by its name) opens Settings on 傳送到電腦/同步 with the name focused and selected; its menu has
  *Copy name* above *Remove*; Properties has nothing to set. A new one carries the PC symbol (E977) as its text icon for
  versions before 0.19.0, which do not know the kind: they draw that symbol under its name, say it needs a newer version
  on a click and in the tooltip, and keep it as it is when they save. This version does not draw that symbol.

- **Command tile** (0.9.0) — runs a program without a window, every N seconds (at least 10) or only on a
  click, and shows the first line of its output, or the first number in it as a ring, bar or number with
  amber and red thresholds. The exit code picks the colour (0 green, 1 amber, anything else red); a run
  over its time limit (default 30 s) is stopped with its child processes and shows red. The tooltip has
  the command, the exit code, the time and the first lines of output. A click runs it again, or opens a
  folder, file or address instead; *Run now* is in its menu. Batch files run through `cmd.exe /d /c`.
  **Trust:** a tile runs only once what it runs is approved on this PC: its program, arguments, start
  folder, timer and, when a click opens something, that target. Saving the properties of a new tile, or
  of one already approved here, approves it. A tile that comes with the bar from elsewhere (sync, a
  restored layout, an import, a hand-edited file) shows ⏸; saving its properties does not approve it,
  only a click does, which opens a window showing all of the above, wrapped, with *Cancel* as the default
  button. Fields may not hold line breaks, invisible characters (bidi overrides, zero-width), space
  characters other than the plain space, or more than 8 spaces in a row, so what is shown reads as what
  runs and padding cannot hide part of it. Approving a bare program name approves whatever it resolves to on this PC
  (the app's folder first, then the system folders and `PATH`); for a batch file the arguments are cmd
  syntax. Approvals are kept per PC in `command-trust.json` in the local data folder, which is never
  synced (when Windows' machine id cannot be read, the PC cannot be told from another one a portable copy
  visits, so approvals then last only until the program ends); changing any of these on any PC needs a new approval everywhere. Runs under way are stopped
  when the app ends.

- **Drive mapping** (0.20.0, plan 52) — drive letters for folders and shares: §2.7.

The item model, handler interface, registry and the bucket are specified in
[docs/SPECIAL_ICONS.md](docs/SPECIAL_ICONS.md).

### 2.5 Separators (0.7.0)

*Add separator ▸* on an icon (inserts after it) or on empty space (appends) offers five kinds, stored as
`"$type": "separator"` with `"kind": "line" | "rowhead" | "rowline" | "gap" | "label"`, in that order in the menus
(the two row kinds since 0.14.0):

| Kind | Looks like |
| --- | --- |
| Line | A thin divider between two icons in a row, nine units wide, or only what is left at the end of a full row (it never starts a row of its own); across the column in a bar one icon wide (docked left or right). |
| Line at row start (0.14.0) | Ends its row where it is and is the first thing of the next one: an upright line nine units wide and a row high, with the items after it following it in that row (wrapping as usual). At a row's start it makes no empty row. Across the column in a one-icon-wide bar, as a line. No text. |
| Line, new row (0.14.0) | Ends its row where it is and lies across the bar under it, nine units high, the line inset six units from each end; the next item starts the row under it. At a row's start (after a full row, or after another one) it makes no empty row, so two in a row are two strips. It can carry a caption: *Text…* on its menu, a double-click or `F2` asks for it (with the current text; an empty answer takes it away, Cancel changes nothing). The caption sits at the left in the caption style, six units in, and the line goes on six units after it to the right edge; a caption too long for the bar ends in "…" and leaves the line at least 24 units. With a caption the strip is as tall as the text. Across the column in a one-icon-wide bar, as a line. |
| Gap | An empty cell. |
| Label | A small caption, as wide as its text; across the column in a one-icon-wide bar. *Label…* asks for the text; `F2` edits it, and since 0.14.0 so does a double-click. |

Changing a separator's kind keeps a caption between *Label* and *Line, new row*, either way, without a question; the
other kinds drop it. A drop just before a row line or a row-start line goes at the end of the row above, and the drop
marker is drawn there; the upper half of a row line means before it, the lower half after it.

Separators have no click action and are left out of searches and of the names table; they are outlined
under the pointer so they can be found, dragged like icons, changed into another kind or removed from
their own menu, and may sit inside groups. Versions before 0.7.0 show them as items from a newer version
and keep them. Since 0.8.0 lines and gaps are saved with the name "Divider" or "Gap", which the bar ignores:
0.6.0 names every nameless item from a newer version "Group" and saves that, so lines saved nameless by
0.7.0 came back from a 0.6.0 PC called "Group". A kind this version does not know is kept and drawn as a
line. The two row kinds are saved as "Divider" too, a row line with a caption by its caption; versions before
0.14.0 draw both as a line and keep them as they are. A row line whose caption is the word "Divider" reads back
without one.

A row line's caption has a look of its own since 0.15.0: *Text…* (標題文字…), `F2` and a double-click open the text icon
window's Caption mode in place of the plain question, and the look is saved as `captionLook` with the item (kept with
any kind, drawn only on a row line with a caption; a version before 0.15.0 keeps it unread). The font goes first and the
bar's after it for what it lacks; the colour replaces the caption's grey; the plate is the rounded plate a text icon has
over a picture, just behind the text; a size too large for the room is made smaller, never cut; up or down is a percent
of the strip's height. While the bar is see-through the caption keeps its edge, in the tone that stands out from a chosen
colour, and none on a plate. A caption without a look is drawn by the template exactly as before.

### 2.6 Colour tags (0.7.0)

Right-click → *Colour tag ▸* gives any item one of seven colours (red, orange, yellow, green, blue, purple,
grey) or none. It is drawn as a small corner at the top left of the icon, stored as `"colorTag": "red"`,
and the names table can show only the items with one colour, or those without (§6.1). A tag name this
version does not know is kept but not drawn.

### 2.7 Drive mapping (0.20.0, plans 52 and 53)

A special icon (`drives`, the MapDrive glyph) whose click opens the window 磁碟機對應: this PC's drive letters for folders and
network shares. The icon syncs like any other and holds no settings, so on another PC it opens that PC's own list.

- **Two kinds, told by the path alone:** a local folder (`D:\Work\CG`) becomes a virtual drive (what `subst` makes), a
  network path (`\\server\share` or deeper) a network drive. Refused: a relative path, `\\?\` and `\\.\`, `.` and `..`,
  a device's name (`NUL`, `COM1`…), a quote, a wildcard or a control character, and a folder on the letter itself.
- **The list** is this PC's: `drives.json` in the data folder, a block for each PC (so a portable copy does not make one
  PC's drives on another), at most 64 entries: letter, path, label (at most 32 characters), user name (network only;
  empty is the Windows sign-in), *connect at start*. Never synced, never imported. What a newer version wrote goes
  back as it was; a file that is not this app's JSON is kept as `drives.json.corrupt-<date>`; one that cannot be read
  just now is never written over. It holds no password.
- **Made by Windows' own calls**, never by a program with a command line: `DefineDosDevice` for a virtual drive,
  `WNetAddConnection2` without flags for a network one, so Windows neither keeps the drive for the next sign-in nor asks
  for or saves a password itself. A drive is made only on a letter with nothing behind it, and removed only when it is
  the entry's kind to the entry's path. Windows keeps no mark of who made a drive, so another program's drive to the very
  same place counts as the list's.
- Each call runs on a thread of its own with 15 s to answer; one that hangs keeps only its letter busy.
- A failure is told in words; Windows' code goes to the log.
- The label is written for this Windows user only and taken away with the drive, only while it is still the list's.
- **The account memory** (WP2, `IAccountMemory`): the bar's own, by server (`\\server`), since Windows takes one user for
  each. `accounts.json` in the data folder holds the server, the user name and the password protected by Windows' DPAPI
  for this Windows user on this PC, under a purpose of its own. Never synced, imported or logged; Windows' credential
  store is neither read nor written. On another PC or for another Windows user the entry reads as no password, and can
  still be listed and removed. A listing never has passwords, and none stays in memory between uses. A file that is not
  this app's JSON is kept as `accounts.json.corrupt-<date>`.
- **The window** (WP3): 440 wide, beside the bar, one at a time. The list (five rows in sight): the letter and label, the
  path, and *Connected*, *Not connected* or in a few words why not. Virtual and network drives made by other software are listed
  read only (*Other software*) unless the box hides them. Under it the fields of the chosen entry or a new one: the drive (free
  letters from Z down), the label, the path with `…`, and for a network path the user name, the password and *Remember the
  password*. *Add* and *Save* only store, and say so under the fields; *Connect* makes the drive, and a failure is said in
  the row and under the fields. A save that changes the letter, path or user takes the old drive away and does not make the new one; a
  changed label reaches a connected drive at once. *Remove* asks, and forgets a remembered password
  when no other entry uses its server. Open files are asked about before a drive is forced.
- **The password box is never filled back:** a remembered one is an empty box with the hint *Remembered*. Unticking the box
  and saving forgets it. A save with the box ticked keeps what was typed without trying it. One the server refuses is not kept. A
  remembered one it refuses is forgotten, with words that say so, when the user asked for the connection (*Connect*, *Connect all*, a grey
  tile's offer); at the program's start and when it is tried again by itself it stays, since a server still starting may refuse once. *Remembered accounts…* lists servers and user names, each
  removable, never a password.
- **A new entry:** the list's last row, *New drive…*, is always there and chosen in an empty list. It empties the fields, takes the
  first free letter from Z down, and a click or Enter on it goes on to the path; *Add* is the default button then.
- **Opening a drive:** a double-click or Enter on a connected row of this PC opens it in File Explorer; the row's tooltip says so.
- **Without a user name** Windows signs in by itself and may use credentials it has stored itself; the bar neither reads nor
  writes those. The hint under the empty field says so.
- **The program's start** makes the list's drives one after another after the bar shows (a box, on). One that fails gives a
  notice with its letter and why (a box, on); a click opens the window on it. A user without a remembered password is not tried.
- **Tried again by itself:** a network drive that failed at the start because its server was not reached (not found, no network, no
  answer in time) is tried again when the network changes: 5 s after the last event, at most once in 60 s and ten times, only while
  drives are made at the start. A refused account, denied access or a taken letter never is. When it connects, a notice says so
  if one had told of the failure.
- **The icon:** its tooltip has a line for each of the first six drives; its dot shows while every drive is there; its menu has
  *Connect all*, *Disconnect all* (never by force) and the window.
- The bar's grey tiles of a letter are looked at again as soon as its drive is made or removed. The drives stay when the
  program ends; Windows drops them at sign-out.
- **A grey tile offers its drive** (WP4): a click on a tile grey because its letter has no drive gives, when the list has that
  letter, the notice *Drive Y: is not connected. Click here to connect.* A click on it connects the drive and then starts the
  tile; when it fails, a notice says why and leads to the window. For a letter not in the list the click says what it said before.
- **Not in this version:** remembering through Windows' store, a mapping without a letter.

**For programs run as administrator** (plan 53). Windows gives an administrator two sign-ins, a normal and an elevated one, and
a drive is seen in one of them only. The window's fourth box, *Also create the drives for programs run as administrator*, off by
default, makes the same drives in the elevated one:

- **Turning it on** asks Windows' own question once. It copies `DesktopIconGrid.ElevatedDrives.exe`, which is beside the program, to
  `%ProgramFiles%\DesktopIconGrid\ElevatedDrives\<version>\` and registers one task for this user in the Task Scheduler's folder
  `\DesktopIconGrid`: highest privileges, only while the user is signed in, no trigger, hidden, two minutes at most. No service, nothing
  in the registry. When others than administrators could change the copy it is removed and nothing is registered. **A portable copy
  writes outside its folder for this one option.** Clearing the box, after the same question, removes the drives, the task and the
  copy (an empty Task Scheduler folder may stay). While another user of the PC has the option on, the copy stays.
- **The box shows the task itself**, not a stored wish. An older version's copy goes on working, and a click on its line updates it.
  A task that is not what the bar registers is never started.
- **While it is on** the bar notes in `drives.json` which of its drives are connected (`elevated`) and starts the task after
  its start and after each change of what is connected. The helper makes those, and removes the ones it made that are no longer there. A network drive with
  a user needs its password remembered. A row says *Administrator programs: …* where it stands otherwise there.
- **The helper** is a small native program and the only thing that runs elevated; the bar never does. It reads `drives.json` and
  `accounts.json` alone, as files anybody could have written: only on a free letter does it make a drive, only one it made itself, still to
  the same path, does it remove, and never by force. A folder that is a link is refused. It starts nothing from them, shows no window, and refuses to run
  from anywhere but its copy, or for a data folder that is not the user's. What it did is in `users\<SID>.json` and `.log` beside its
  copies, which only administrators write and only that user reads; no passwords and no user names. A refusal leaves a line with its name there,
  once the log exists.
- **The trade:** Windows keeps a normal program's drive letters away from administrator programs on purpose; with this box on, any
  program running as this user can decide, through `drives.json`, what a free letter in the list points to for administrator programs. A
  letter in use is never taken. The box's tooltip says it.
- **What of the user's could reach the helper at its start:** no setting of the .NET runtime, and not the environment, which it
  replaces first. Windows' compatibility layers, which a user can choose for a program, select by name among those in the system's own
  database; one that loads a chosen DLL needs a database installed by an administrator. This last point is believed, not documented by Microsoft
  in one sentence.
- **Where it does not work:** for an account that is not an administrator (another account's password at Windows' question is refused),
  and where User Account Control asks administrators for credentials or gives them an account of its own, since each elevation is then a
  sign-in of its own. The window says so. After each run the bar compares the helper's sign-in with the one Windows links to its own, and
  says when they differ. A bar that itself runs as administrator offers nothing here and says that normal programs do not
  see its drives.

### 2.8 Plugins (in work, plan 56)

A plugin is a .NET class library that fills tiles on the bar: one the user wrote, or got from somebody they trust. It comes as a file the user
opens, from a folder that is searched, from the sync place, from another PC, or as the build folder of one they are writing. How to write one is in `docs/PLUGINS.md`.

- **The menu.** *Add special icon* ends with *Add plugin* (the kinds of each approved plugin under its name; a plugin with one kind is one
  line; one that waits is grey with "(waiting for approval)" and opens the window) and *Manage plugins…*; without a plugin with *Manage
  plugins…* alone. The tray menu's settings group has the same two, and *Settings → General* a link.
- **The window 插件** (980 × 760, its size kept on this PC; one at a time): the list with *Installed* and *Can be installed*, the details, and the buttons.
  *Install from a file…* with one file goes on to the approval; several files, or files dropped on the window, are listed under *Can be installed*
  until the program ends. A file that is no plugin, is damaged, needs a newer bar or is older than what is installed is listed with its reason.
  *Load from a build folder…*, *Export plugin file…* (one file for another PC, with its SHA-256), *Turn off* / *Turn on*, *Restart* of a stopped one,
  *Remove…*, *Pause all plugins*, and *Log*, which opens the log viewer at that plugin. F5 reads everything again, Delete is *Remove…*. The plugin's own
  picture is drawn only once it is approved; before, the first letter of its name.
- **Where packages are looked for.** When the window opens, with F5, and every 10 minutes while it is open. Only each package's list and manifest are
  read, no picture and nothing unpacked. What is installed shows at once; a folder that has not answered after 10 seconds says so, and nothing waits for it;
  it is not asked again while that answer is still out.
  Each package found is under *Can be installed* with where it is from, and its approval window says that it was never approved here.
  - *Searched folders*: up to 16 that the user names (*Search a folder…*), network and synced ones too, this PC's alone. They are only read.
  - *The sync place*: the folder `plugins` beside the setup copies, in the sync folder or on Google Drive, while *Sync the files of installed
    plugins* is ticked on this PC (in this window or in the Sync window; off by default). Then the packages of this PC's approved plugins are put there as they were
    installed, never their data, passwords or approvals; at most 50 MB each and 500 MB together. A package's name says its version and the start of its SHA-256, and one whose
    content is another is refused before the question, and the PC that has the real one puts it in its place. *Delete from the sync place…* takes one away for all
    PCs, after a question (of one that is not what its name says only that file goes, not the real one); it stays installed, and no PC puts it back by itself, also not after the tick was taken away and set again. Under the tick is how much of the 500 MB is used. Removing a plugin from a PC leaves its package there.
  - *Another PC*: *Send to PC ▾* lists the PCs that are connected directly, and sends the kept package while it is still the approved one. There it waits in
    `plugin-inbox\` in the bar's data folder, not in the receive folder, while that PC takes files: at most 20, dropped after 30 days. One that
    waits already is not taken again and keeps its age. A PC before 0.21.0 cannot take one.
- **A newer version** found in any of them shows *Update* at the installed plugin, with *Review and update…*. It is never installed by itself.
- **Tiles whose plugin is not here** (a synced bar brings them) are listed as *Missing for icons on the bar*, with the package when one was found; the tile's tooltip says so too.
- **Two notices**, each once for a package: one in the sync place that is new (looked for at the start and every 30 minutes while sharing is on; not for
  what was there when it was turned on), and one that another PC sent
  (of one a minute from each PC). A click opens the window at it.
- **Approving.** The window 核准插件 says what an approval means, and shows name, version, id, what the plugin says of its author, the whole
  SHA-256 in groups of four, each file with its size, and what of the bar and of the user's input it uses. *Approve* can be pressed once the end of the file list
  was in view, or after 2 seconds when all of it is; *Cancel* is the default, and Enter never approves. An update shows both versions and marks the
  files that are new, changed or gone. The package is copied into the bar's own store before the question, so what was shown is what is approved and run,
  whatever becomes of the file meanwhile. *Cancel* leaves nothing behind.
- **Updating** stops the plugin, puts the new version in its place and starts it again; the tiles stay, and so do their settings, secrets and data. An
  older version is asked about once more.
- **Removing** takes the approval and the files. Its data folder and its secrets go only with the tick for it, which is not set. Its tiles stay as puzzle pieces.
- **As administrator** the window opens, lists everything and says why no plugin runs; nothing is installed or approved then. Turning off and removing work.
- **A notice** tells when a plugin stopped after its failures, at most once in 10 minutes for each; a click opens the log at it.

What is behind it:

- **The package** (`.digplugin`): `plugin.json` and `lib\`, with a limit for everything in it, a SHA-256 over the files, and an installed
  folder that is never changed. Installing approves nothing. An approval is this PC's, in `plugin-trust.json`; a tile whose kind *acts*
  (starts something) also needs its settings approved here.
- **The contract**, `DesktopIconGrid.Plugin.Abstractions`: all a plugin is compiled against. Text, a glyph, a picture or a gauge on a
  tile, a form with six kinds of field, menu lines, a notice, the names on the bar, the start of a shortcut. Files and text can be
  dropped on a tile (a text of up to 32768 characters). The bar opens a page, or a file or folder by its full path, for a plugin, as a
  double click in Explorer would.
- **How often a plugin may ask in a minute:** the names on the bar 30 times, a start 10, something to open 10, a notice 5, a secret 120.
  A host that sends more than one of the bar's own ever would is ended.
- **The tile.** A gauge is the bar's own (a ring, a bar or a number, chosen in Properties) with the face's text in it; else a picture, whole,
  with the text over its lower part; else a glyph; else the text fills the tile, in two lines where that lets it be larger. The caption
  shows from 40 px icons on. Tone uses the gauges' colours; 文字外觀… works as on the clock. Pictures come as pixels; nothing is decoded.
- **A tile without a face** is a puzzle piece: plain while its plugin starts; grey when the plugin is not here, is turned off, paused, or cannot
  run on this bar; grey with an amber **!** while the plugin or the tile's settings wait for approval; grey with a red **×** when it stopped
  or its files changed. The tooltip says which; a running tile's ends with the plugin's name, after at most 6 lines of the plugin's own. The tile keeps its name, place, looks and settings through all of it, and follows its
  plugin without being made anew.
- **A click** goes to the plugin with Ctrl, Shift and Alt, each click by itself: *Double-click to launch* and the guard against a second
  click do not apply. The wheel, files and text, dropped or pasted, go to it only where the kind in `plugin.json` has them in `takes`;
  else they do what they do on any icon. The plugin's own menu lines are in a submenu with its name, first in the tile's menu. On a tile whose settings wait, a click opens the approval window with everything the approval covers; on a stopped one, the
  log at that plugin; on one whose plugin is not here, waits for approval or is turned off, the window 插件 at it.
- **Properties** show the plugin's form (text, number, choice, tick, colour, secret), and without the running plugin the settings as they are, read-only.
  What was not touched is not written. Settings typed here are approved here; those that arrived still wait. A secret's box is never
  filled back (已記住). The plugin is told of one OK once, settings and secrets together: it gets no secret with the settings of before it, nor the
  other way round. Nothing is approved or remembered when the edit is not applied.
- **The host.** Each plugin runs in a process of its own, which is the bar's exe with `--plugin-host`, started only when a tile of an
  approved, enabled plugin is on the bar and its installed files are still what was approved. It talks to the bar through two pipes;
  every message is checked on both ends. **The process has the user's own rights**: what a plugin does outside the contract is not
  limited, and that is what an approval means. The installed files are checked at each start, not while the plugin runs: a program of
  the same user could change them, or the running process, in between.
- **When one fails:** it does not answer for 10 seconds, its process ends, or it holds more than 280 MB for a minute (400 MB is
  Windows' limit for each of its processes). The time the PC sleeps does not count. It is started again after 1, 5 and 20 seconds, at most 3 times in 10 minutes, then stopped.
  The bar goes on in each case. What a plugin started ends with it; what the bar opened for it stays.
- **No plugin runs** while plugins are paused on this PC, while the bar runs as administrator, or when the bar was started as
  `dotnet DesktopIconGrid.dll` instead of from its exe.
- **開發模式:** a plugin runs from a copy of its build folder, once that folder is approved on this PC, and starts again after each build,
  **without a new question**: its approval window says so. Refused, with the reason: a network path, a drive that is not built in, a folder in or around the
  sync folder, the receive folder, Downloads or the bar's own data, one reached through a link, and one without a built plugin in it.
- **Secrets** typed into a tile's form are in `plugin-secrets.json`, DPAPI-protected for this Windows user, as the drives' passwords are
  (§2.7). Never in the layout, in sync, or in a log. **Each is given to its plugin only while the tile has the settings that an OK on this PC confirmed it with**: a password typed
  for one server does not go to another whose address arrived by sync, import or from an older copy. Properties then say so, with a button that confirms the settings shown; OK does the same. A tile's go when it has left the bar and can no longer be put back with *Undo*.
- **This PC's alone**, in `this-pc.json`: the plugins turned off, the pause, the folders searched and the build folders.
- **The log** has each plugin as a source of its own. What the plugin itself wrote begins with `plugin>`; what the bar says about it does
  not. A plugin's lines are in a file of their own, `logs\plugins\<id>\plugin.log` (1 MB and the one before), at most 20 a second and
  3000 an hour. The bar's lines about it are in both files.

`samples/ClockWords` is a small plugin in three languages that uses most of the contract. The tests pack it, install it and run it.

## 3. Grid interactions

| Action | Result |
| --- | --- |
| Left click an icon | Launch (shortcut) or open popup (group). Option: double-click instead (groups and special icons still act on one click). Repeated clicks within 400 ms launch once. |
| Left click a running program (0.7.0) | Like the taskbar: brings its window forward (restored if minimised); a second click while it is in front minimises it; with several windows each click goes to the next one. Store apps are found through the frame they are drawn in, also when minimised and suspended (by the app ID the frame keeps, since 0.8.0). Per shortcut, *Properties → Advanced → When it is running* can make clicks start another instead; documents, folders and links do that by default. |
| Shift+click or middle-click an icon | Starts another instance. |
| Ctrl+Shift+click an icon | Starts it as administrator (an ordinary UAC prompt). |
| Right click an icon | Item context menu (§4). |
| Right click empty space | Bar context menu (§4). |
| Drag an icon | Reorder: a drop indicator shows the insertion point; dropping inserts there. |
| Drag an icon onto a group | Moves it into the group (the group highlights while hovering). |
| Drop files/folders/URLs from Explorer or a browser | Creates one shortcut per dropped path at the drop position. |
| Drop files onto a special icon that accepts them (e.g. a Google Drive Bucket) | Handled by the icon: the bucket uploads them. |
| Press on empty background | Moves the bar, like the grip. |
| Click a shortcut missing on this PC (0.8.0) | Checks again, and if it is still not there opens *Repair…* (§2.1) instead of failing; a folder stack whose folder is not there says so instead (0.17.1). |
| After a launch (0.7.0) | The icon (or the group it was in) is framed and pulses until the bar loses the foreground — usually when the program's window appears — or for five seconds at most. Without Windows animations it is only framed. |
| Type a name (0.7.0) | Opens the search box under the icons. Shortcuts and special icons that match, also inside groups, stay lit with the groups that hold them; everything else fades. Ranking: the name on the bar whole, at its start, at the start of a word, by word initials (`vsc` → Visual Studio Code), anywhere in it; then the original name (from the location) and the file name. Case and width are ignored, and Chinese is typed through the IME (no pinyin table). The best match is framed, and the group holding it with it; its name shows beside the box. `↓`/`↑` move the frame round the matches, `Enter` opens it (Shift and Ctrl+Shift as for a click), `Esc` clears and then closes. Only the bar's own items are searched: no web, calculator or file index. |
| Mouse wheel | Scrolls when the bar is shorter than its content. |

## 4. Context menus

Icon menu (as in the screenshot):

```
New shortcut…
New group…
Add app…                (every installed app, 0.8.0)
Import…                 (taskbar, desktop, Terminal profiles, WinSCP/PuTTY sessions, SSH hosts, 0.9.0)
Add Windows item        ▸
Add special icon        ▸
Add separator           ▸   Line / Gap / Label…   (0.7.0)
────────────────────────
Remove                (Undo for ten seconds in a banner under the icons)
Add to Multi Launch group    (becomes "Remove from Multi Launch group" when it is a member; hidden for groups)
Open file location
Repair…                 (only for a shortcut missing on this PC, 0.8.0; not for a folder stack, 0.17.1)
Colour tag              ▸   seven colours / None  (0.7.0)
────────────────────────
Properties
```

Separator menu (0.7.0): *Line*, *Gap*, *Label…* (the current kind checked), *New shortcut…*, *Remove*.

Empty-space menu:

```
New shortcut…
New group…
Add app…                (0.8.0)
Import…                 (0.9.0)
Add Windows item        ▸
Add special icon        ▸
Add separator           ▸   (0.7.0)
────────────────────────
Launch Multi Launch group
Settings…
```

*New shortcut…* / *New group…* open the properties dialog with an empty item and
insert it at the clicked position (or at the end). *Remove* acts at once and offers *Undo* for ten
seconds in a banner under the icons (also `Ctrl+Z`); removing a group still asks first.

## 5. Multi Launch group

A set of shortcuts that start together.

- Membership is a flag on the shortcut, toggled from the icon menu. Members show a
  small badge in the corner of their icon.
- *Launch Multi Launch group* (options menu, empty-space menu) starts every member in
  bar order with a short delay between launches. Failures are reported once, together.
- Groups cannot be members, but shortcuts inside groups can.

**Workspaces (0.10.0).** Several named sets, each remembering where its windows go on this PC. The
Multi Launch group is the built-in one (its flag is unchanged, so older versions still see it).

- *Workspaces ▸* in a shortcut's menu ticks the workspaces it belongs to; *New workspace…* asks for a
  name (1–40 characters). A workspace exists while it has members.
- *Start workspace "X"* (options and tray menus, or `--workspace X` on the command line) starts, 300 ms
  apart, the members that show no window; a member with a window is only moved. A process without a
  window (closed to the tray, a start-up boost) does not count as running, and a member with parameters
  counts only what the bar started for it, so two members on one program both start.
- *Remember window positions of "X"* records each running member's window: its rectangle in
  screen pixels and whether it is maximised (also when it is minimised from maximised); a window snapped
  to a half or into a snap layout is remembered where it is on the screen, not at its rectangle from before
  the snap (0.11.0). Starting the workspace then moves each member's window there: at once when it runs
  already, when a window of its own shows (up to 15 s) when it was just started, and once more 2 seconds
  after its own placement for programs that restore their own position late, unless it was minimised or
  maximised or restored meanwhile. A window without a sizing border (a dialog-like main window) is moved and
  keeps its size. A member
  that is closed when positions are remembered keeps the place it had. A window remembered on a monitor
  that is no longer there is put on the first monitor instead.
- Which window is whose (0.11.0): a window belongs to one member at most, so two members on one program
  (two documents, two servers) are remembered and placed as two windows. A member's own window comes
  first: one of the processes the bar started for it. A member the bar has just started takes only a window
  that was not there before it was started, the oldest first, so it never takes the user's other window of
  the same program. A window with neither a title bar nor a sizing border (a splash screen, as a rule) is
  not moved while the program starts; it is taken only when the 15 s are over and nothing else showed. A
  member whose window closes during the start (a splash screen that made way for the main window) takes
  the next one, and is placed again. When remembering, a member with parameters that the bar did not start
  takes its program's free window only when it is the one such member of that program and exactly one such
  window is left; otherwise it keeps the place it had (0.11.0).
- Positions are kept in `workspaces.json` in the local data folder and are never synced: they belong to
  this PC's monitors. Membership is part of the layout and syncs.
- Limits: one window per member (one the taskbar would show); a window of an elevated program cannot be
  moved by the bar. A program that opens a member's document in a window it already shows gets no new
  window, so it is not moved.

## 6. Properties dialogs

Both dialogs follow the reference layout: a labelled form, an icon preview with
*Change icon…* / *Use default*, and *Save* / *Cancel*.

- *Save* is enabled when Name is non-empty and, for shortcuts, Location is non-empty.
- A soft warning (not blocking) appears when a rooted Location or icon path does not
  exist, so paths on removable drives can still be saved.
- Changing the Location refreshes the icon preview and fills in the Name if it was
  still the automatic one.
- *Advanced* (shortcuts): *When it is running* — switch to its window or start another (§3; until it is
  picked, the choice follows the Location and nothing is stored); start folder, window state, run as
  administrator and the browser profile for web links (§2.1).

### 6.1 Edit names table

Options menu (▸) or tray → *Edit names…*, or *Edit names and phrases…* under Settings ▸ Voice (0.17.0; there the
table opens over Settings at the first row's *Also say (voice)* cell, its *Save* applies at once, and Settings' own
*Save* or *Cancel* afterwards keeps it), lists every item on the bar in one grid: *Given
name* (editable), *Original name* (what the item would be called automatically: the file name
of a shortcut, the kind of a special icon), *Kind*, *In group*, *Colour tag* (0.7.0), *Modified*
(when the item was added or last edited) and *Location*. *Show:* above the grid narrows it to the
items with one colour tag, or those without (0.7.0), or to the shortcuts missing on this PC (0.8.0);
separators are not listed. Click a column header
to sort; *Use original name*
resets the selected rows, *Use original names for all* resets everything; *Save* applies all
changes at once. The given names are the captions on the bar and the phrases voice launch listens for; the
*Also say (voice)* column (0.11.0) gives a shortcut or special icon more phrases, separated by `;`, `；`, `、` or
`|`, stored tidied as `alsoSay` with the item (at most 8, each at most 60 characters, tidied on every load). Saving
the table approves, on this PC, the phrases typed or changed here; one that came with a synced bar stays unapproved
until it is picked in the voice window.

**Usage (0.12.0).** Two read-only columns after *Colour tag*: *Uses* (how often a shortcut was started or brought
forward by the bar on this PC, sorted as a number) and *Last used* (today, yesterday, so many days ago up to 30,
then the date; "—" when never; the tooltip has the full date and time; a never-used shortcut sorts before any date).
A use is a click or key on the shortcut, a drop onto it, `--launch`, voice, its start in a workspace or Multi Launch,
or its folder stack opened, when the start succeeded (a window brought forward counts; a failure or a cancelled
approval does not, nor does a click that minimises the program's window, which was in front: 0.12.2), once per activation however many files it opens. Special icons, groups and separators have no
count, and a program opened inside a folder stack counts for nothing. *Show:* has a last entry, *Not used in 90
days*: shortcuts last used longer ago, or never used once this PC has counted for 90 days. The line under the table
says since when this PC counts, and until then when *Not used in 90 days* is complete. The counts are read when the
window opens; Save does not touch them. The window opens 1,230 wide, or as wide as the work area, and can then be
sized and maximised freely. Every column keeps a width it can be read at (*Uses*, *Last used* and *Modified* their
whole width, *Kind* and *Colour tag* their English texts, *Location* 160) and a narrower window scrolls the grid
sideways instead of squeezing one. Every date in it (*Modified*, *Last used*, its tooltip, the line under the
table) is in Windows' regional format, whatever the interface language (0.12.1).

**Voice launch (0.11.0).** The voice hotkey (Settings ▸ Voice, system-wide, none by default; kept on this PC in
`this-pc.json` and never synced, restored or imported, like the voice language and microphone; a portable copy keeps one set
for each PC it is used on, and none on a PC whose own id cannot be read), a click on a *Voice* icon,
or `--voice` makes the bar listen for one utterance and start what is called so, as a click on it would (so a
paused command tile still asks, and a shortcut's questions still come).

- The hotkey is push to talk: listening starts when it goes down and ends 0.7 seconds after it is let go, so
  the end of the word is still heard. What was heard by then is acted on; when nothing was, the window just
  goes away (letting go is how one cancels). A tap shorter than 0.4 seconds is a plain trigger instead:
  listening then lasts until a name was said or the limits below; a second press stops it without a word.
- What is listened for: the names and *Also say* phrases of shortcuts and special icons (also inside groups),
  the workspace names, and "Show bar" / "Hide bar" in the language listened in. Groups and the Voice icon are
  not started by voice. A phrase must have a letter or digit, no `"`, at most 60 characters, and pass the same
  "shown as written" rule as command tiles. Phrases are compared folded (full-width letters as plain ones, any
  case, punctuation and spaces dropped), so "Hide bar.", "Hide-bar" and "hidebar" are one phrase; an *Also say*
  phrase may not be a built-in one. The recogniser still gets each way of saying a phrase once: "win S C P" in
  *Also say* is listened for beside the name "WinSCP", and starts it as the name does. The
  recogniser answers with the phrase's number, not its text. At most 2000 phrases: the built-in ones and the names
  go in first, and the log says how many were left out.
- Which phrases may start at once: an item's own name, a workspace's name and the built-in phrases; an *Also say*
  phrase only when it is approved on this PC (typed in the names table here, or picked once in the window after it
  was heard).
- How sure: the best answer starts its item only at 0.80 or more, by a phrase with that one item that may start at
  once, and with no answer for another item within 0.10 of it (Word 0.85 next to WordPad 0.84 is a choice).
  Otherwise the items of the answers at 0.40 or more are offered as up to three buttons. Below that nothing starts
  and the window says so. Starting a program is never a guess, and there is never a choice without buttons.
- The choice (*Which one?*): one button per candidate with its name in bold, a line saying what it is and starts
  (*Shortcut · location*, also *in group “X”*; a special icon's kind; *Command tile · program arguments*, with
  *(not approved on this PC)* while it waits for that; *Workspace · N items: A, B, C…*; *The bar*), and, for a phrase
  that came from another PC, a warning line. A bar along the bottom empties over the 20 seconds the choice waits. No
  button is the default; Cancel closes without a word. A button whose item is gone or now reads differently (a sync
  load meanwhile) starts nothing and the window says *The bar changed. Say it again.* A screen reader reads each choice
  by its name, with the line of what it is as its help text, both on the button and on its row of the list (0.17.1).
- A small window near the bottom of the main screen shows *Listening…* with Cancel, then what was started (only
  once it did start: an approval may be declined) or why nothing is; it never takes the keyboard. Cancel says
  nothing, and an answer that arrives after it is dropped. Listening ends with the utterance, after 6 seconds of silence, or
  after 15 seconds at most. One listening at a time.
- Language: *Voice language* in Settings lists the recognisers this PC has; *Same as the bar* takes the bar's
  language (zh-Hant: zh-TW, then zh-HK; zh-Hans: zh-CN, then zh-SG; else another region of the language), and
  the PC's first recogniser when it has none for that. A setting that came from another PC and has no
  recogniser here is kept, and the bar's language is used meanwhile.
- Microphone (0.17.0, the owner's request): *Microphone* in Settings ▸ Voice, Windows' default recording device (the
  default, as before) or one of this PC's recording devices by the name Windows' sound settings show. It is kept on
  this PC as the device's endpoint id with its name (`voiceMicrophone` and `voiceMicrophoneName` in `this-pc.json`,
  written only when a device is chosen; an id or name over 200 characters drops both). The list: *Windows default:
  name of the default device* (just *Windows default* without one), then the active devices by name in the interface
  language, then the chosen one while it is not connected (*name (not connected)*, still selected and kept by Save,
  with a line under the box that Windows' default listens until it is). With no active device, a line says no
  microphone is available. The list is read when the tab is first shown and each time the box opens, so a device
  plugged in meanwhile is there and the selection stays; reading it reads names and states only, and Settings never
  opens a device. The device is found before the voice window opens, which names it under the language
  (*Microphone: name*), and, when the chosen one is not connected, says that Windows' default listens in its place.
  The log has one line per listening with the device's name and why that one: the chosen one, Windows' default, or
  Windows' default in place of the chosen one. The Microphone tile keeps acting on Windows' default microphone.
- Voice phrases (0.17.0, the owner's request): *Voice phrases* in Settings ▸ Voice, under the microphone, a button
  *Edit names and phrases…* (always enabled) with a hint: it opens the names table (§6.1) over Settings, the *Also say
  (voice)* column in view and the first row's cell focused. What the table saves is saved at once and stays whatever
  Settings is closed with; the next listening listens for it.
- Engine: Windows' desktop recognisers (SAPI) through Microsoft's `System.Speech` package, on the device. No
  audio and nothing that was said is stored, logged or sent; the log has the number of answers and the best
  confidence. A name the recogniser has no pronunciation for is left out of the list (it needs an *Also say*
  phrase). Without a recogniser, or without a recording device, the window says so, and a problem points at
  Settings ▸ Voice (0.17.0). With Windows' default the recogniser reads the device itself, as before. A chosen device
  (0.17.0) is opened for that one listening only, never at start, in Settings or between listenings: Core Audio in
  shared mode, asked for 16 kHz, 16-bit mono PCM, which Windows converts the device's own format to, read every 10 ms
  on a thread of its own into a stream the recogniser reads (no package; the interfaces declared by hand). A read of
  that stream waits until it can be filled, since SAPI takes a short read as the end of its input, and gives less,
  then nothing, only once the capture has ended; silent packets are zeros of their length, so the 6-second limit keeps
  time; it holds at most 2 MB unread, the oldest going first. Every way a listening ends (an answer, silence, the
  15-second limit, Cancel, letting go of the hotkey, an error) stops the capture and ends the stream before the
  recogniser goes, so no read is left waiting. A device that goes away while listening ends it with *The microphone
  was disconnected.* as a problem. When a chosen device cannot be opened, or stops while listening, the window gives
  Windows' reason in the program's language where it is one of these (review 50 M1): Windows' privacy switch keeping
  desktop apps from the microphone (*Windows does not let desktop apps use the microphone: Windows Settings → Privacy &
  security → Microphone.*), another program using the device on its own (exclusive mode), a device that is gone (*The
  microphone was disconnected.*), or one that did not answer within 5 seconds; any other reason as Windows words it.
  The log keeps Windows' words and code either way. With Windows' default, the recogniser's own words, as before.

**Voice spike (0.7.0).** The question: does `Windows.Media.SpeechRecognition.SpeechRecognizer` with a list
constraint recognise these names in zh-TW from an unpackaged app on Windows 11 — yes or no?

**Result of the first run (2026-11-06, on the owner's PC): no, for want of the zh-TW speech pack.**

```
Windows 10.0.22631.0, 64-bit process, not packaged
Speech languages installed: en-US
Windows speech language: en-US
Failed: 0x800455BC COMException: 找不到與此錯誤碼關聯的文字。
The requested language is not supported.
ANSWER: no (see the error above)
```

Windows 11 23H2, unpackaged: the recogniser was reached, but only the en-US speech pack is installed, so
zh-TW is refused (`0x800455BC`). As planned for this case, the zh-TW speech pack becomes a documented
requirement of voice launch, and the probe runs again once the pack is installed (see below). Whether a
list constraint then recognises these names, on the device and without online-speech consent, is still
open until that second run.

**Second and third run (2026-11-12, same PC, still only the en-US pack).** zh-TW gave the same refusal. en-US,
whose pack is installed, failed too:

```
Windows 10.0.22631.0, 64-bit process, not packaged
Speech languages installed: en-US
Windows speech language: en-US
Failed: 0x800455A0 COMException: 找不到與此錯誤碼關聯的文字。
Internal Speech Error.
ANSWER: no (see the error above)
```

So this is a "no" for another reason than the speech pack, and which step failed is not known: the probe did
not say. It now prints the microphones Windows lists, the step that failed, and the older desktop (SAPI)
recognisers on the PC. The answer stays open until a run with that output; nothing is built.

**Fourth run (2026-11-12, after `Language.Speech~~~zh-TW` was installed; Windows reports it as Installed).**
The newer recogniser still lists only en-US and cannot be created for either language (`0x800455A0` for en-US,
`0x800455BC` for zh-TW, both "while creating the recogniser"). The PC has seven recording devices, and the
older desktop recognisers (SAPI) for both 繁體中文 - 台灣 and 英文 - 美國. So the answer for
`Windows.Media.SpeechRecognition` on this PC is **no**, for a reason other than the speech pack, and the
fallback is the candidate. The probe now also asks the desktop recogniser the same question (through the
`System.Speech` package, in the probe only). What the app would use, if that answers yes, is the owner's call:
`System.Speech` (a Microsoft package, the first in the app) or SAPI's COM interfaces declared by hand (no
package, more code). Nothing is built until then.

**Fifth run (2026-11-12): the desktop recogniser answers yes.**

```
Recogniser: Microsoft Speech Recognizer 8.0 for Windows (Chinese Traditional - Taiwan)
  nothing recognised
  "小算盤", confidence 0.96
  "檔案總管", confidence 0.97
ANSWER (SAPI): yes (2 of 3 heard; check above that they were the names you said)

Recogniser: Microsoft Speech Recognizer 8.0 for Windows (English - US)
  "Notepad", confidence 0.93
  nothing recognised
  nothing recognised
ANSWER (SAPI): yes (1 of 3 heard; check above that they were the names you said)
```

A list of names is recognised on the device, in zh-TW and en-US, from an unpackaged process, with confidence
above 0.9 when something is heard. Whether the misses were silence within the 8 seconds or speech not
recognised, the run does not show. Voice launch is therefore workable through SAPI on this PC. Still the
owner's to decide before anything is built: `System.Speech` in the app or SAPI by hand, and how listening is
started.

What was known before running it:

- The recogniser is a WinRT API. An unpackaged .NET process reaches it through the Windows SDK projection of
  a `net10.0-windows10.0.19041.0` target framework, with no package added: `tools/VoiceProbe` compiles that
  way. It is not part of the app, its solution or its release.
- A list constraint is recognised on the device, so it should not need the online-speech consent that
  dictation needs (error `0x80045509`). To be confirmed by the probe.
- An unpackaged app declares no capabilities; its microphone access is *Settings → Privacy & security →
  Microphone → Let desktop apps access your microphone*. With that off, expect `0x80070005`.
- zh-TW must be listed in `SpeechRecognizer.SupportedGrammarLanguages`, which shows the installed speech
  packs (*Settings → Time & language → Language & region → 中文(台灣) → Speech recognition*).
- Microsoft has deprecated Windows Speech Recognition, the desktop dictation app, in favour of Voice access.
  Whether that will affect `Windows.Media.SpeechRecognition` is not stated anywhere; the probe shows the state
  of a current build.

To run it (a few minutes; again once the zh-TW speech pack is installed):

```
dotnet run --project tools/VoiceProbe -- zh-TW 記事本 小算盤 檔案總管
```

It prints the installed speech languages, compiles the list, listens three times and ends with
`ANSWER: yes` or `ANSWER: no (reason)`; the output goes here. Then: **yes** → #11 is built in 0.10.0 as
planned; **no** for want of a speech pack → that pack becomes a documented requirement and the probe is run
again; **no** for any other reason → the SAPI fallback (`System.Speech`, a package) is the owner's call.
Nothing is built for voice until the answer is in this section.

**Decision (2026-11-12, the owner).** Voice launch is built on the desktop recognisers through `System.Speech`
in the app, and the listening language is a setting that follows the bar's language by default.

### 6.2 Log viewer

Tray → *Log viewer…* (also in the options menu) opens the application log: everything the
app did and what happened to it, newest at the bottom, live. Entries have a time (to the
millisecond), a level (Debug, Info, Warning, Error) and a category: *App* (start, layout loaded,
bar shown/hidden, position reset, exit, crashes), *Auth* (browser sign-in, granted scopes,
token refreshes, sign-out, token errors), *Sync* (connect, save/load/delete copies, auto-upload
results, conflicts, startup checks), *Drive* (API errors with status codes, resumable uploads),
*Bucket* (queued, uploaded, replaced, skipped, downloaded, cancelled, failures), *Launch*
(started, cancelled, failed shortcuts, process exits), *Layout* (added, removed, replaced
items), *Settings* (every applied change) and *Hotkey*.

Viewer features: filters by minimum level, category, time range (last 15 minutes, last hour,
today) and free text (`Ctrl+F`, `Esc` clears); *Reset* clears all filters; *Follow* keeps the
newest entry in view; a details pane shows the selected entry in full; *Copy* copies the visible
lines, `Ctrl+C` the selected ones, double-click one line; *Save as…* (`Ctrl+S`) writes the
visible entries to a text file; *Open log file* opens `app.log`; the context menu offers *Copy
line*, *Copy message*, *Show only this category* and *Reset filters*; the status line counts
warnings and errors. The rows are the Windows 11 look's own (0.17.1), in grey for Debug, the warning colour and the
error colour in semibold, the message as a tooltip. The last 2000 entries stay in memory and all of them are appended to
`%LocalAppData%\DesktopIconGrid\logs\app.log` (rotated to `app.previous.log` at 2 MB).

## 7. Settings

| Setting | Default |
| --- | --- |
| Icon size | 32 px (listed: 16 / 20 / 24 / 28 / 32 / 40 / 48 / 56 / 64 / 72 / 80 / 96 / 128; the box also takes a typed whole number from 16 to 256, a number outside that going to the nearer end and anything else back to the size before; 0.15.0, before which the five of 16 to 64. A version before 0.15.0 shows a size it does not list as its nearest one, 72 as 64, and writes that back at its next save, which then syncs) |
| Cell padding | 10 px (cell = icon size + 2 × padding) |
| Show labels | off |
| Launch on | single click (or double click) |
| Always on top | off |
| Lock grid | off (0.15.0; stored as `lockGrid` and synced; in the menus, not in Settings; since 0.16.1 it also keeps the bar's size) |
| Theme | Classic (Graphite, Paper, Midnight, Sand, or Custom colour; since 0.15.0 the custom colour has *Pick a colour…*, the colour picker of [docs/THEMES.md](docs/THEMES.md), beside its code, and so do the text icon window's colour and tile colour; since 0.16.0 the custom theme's six rows are there only while *Custom* is chosen, as a block *Custom theme* under the theme box, kept while another theme is chosen: [docs/THEMES.md](docs/THEMES.md)) |
| Custom background picture | none (0.15.0): the custom theme's *Background picture* from a file or an `https://` address, stored anew in the data folder's `backgrounds`, drawn over the colour in the bar and the window at the pointer at its *Picture strength*, placed and zoomed with *Adjust position…*; stored as `backgroundImage` and synced; the file itself travels with sync too (beside the profile copies as `background-<name>`, kept on another PC only when its hash is its name and it decodes as the JPEG or PNG it claims, at most 20 MB and 3840 px; the colour shows until it is there), and with the import and the data-location copy as `icons` does. While it is drawn, widgets' text and icons' glyphs have a stronger edge (full strength, twice as wide; green, orange and red values one too), the names keep theirs. The rules: [docs/THEMES.md](docs/THEMES.md) |
| Custom hover and focus colours | automatic (0.15.0): the custom theme's *Hover colour* (with *Hover strength*, 10–100 %) and *Focus border colour*, each derived from the background until *Automatic* is unticked; stored as `hoverColor`, `hoverStrength` and `focusColor`, absent for the derived ones, and synced. Where they go, the preview and the contrast warning: [docs/THEMES.md](docs/THEMES.md) |
| Bar background | solid colour (Mica or Acrylic on Windows 11 22H2+, tinted with the theme) |
| Windows 11 style dialogs | on (follow the system light/dark mode). In both looks a hint under a field, and any other line that explains, is in the dialog's text colour, told apart by its place (0.13.0; it was grey); grey stays where it says something: the log's Debug lines and the Drive viewer's path dividers |
| Dock to edge | not docked (top, bottom, left or right edge as a desktop toolbar) |
| Auto-hide | off (with a dock edge: two-pixel strip until the pointer touches the edge) |
| Start with Windows | off (current user's Run key; repaired when the program moves). One entry serves every copy: a copy changes it only when it names that copy, leaves another copy's alone (and says so), and a portable copy adds one on a PC only after asking (0.8.1) |
| Start hidden | off (with Start with Windows: only the tray icon until shown) |
| Show/hide hotkey | none (set in Settings; needs Ctrl, Alt or Win) |
| Show-at-pointer hotkey | none (needs Ctrl, Alt or Win, and a combination other than the show/hide one) |
| Show at pointer while held | none (0.15.0; stored as `holdAtPointerHotkey` and synced; needs Ctrl, Alt or Win, and a combination other than the show/hide and show-at-pointer ones, and the voice key other than all three) |
| Window position at the pointer | none (0.16.0, the owner's request; stored as `pointerAnchor` `{ "x": 0–100, "y": 0–100 }` beside `showAtPointerHotkey`, written only when set, and synced; anything else at load is none and the rest is read). The point of the window at the pointer, in whole percent of its width and height, that is put under the pointer, in both forms: left = pointer − width × x / 100, top = pointer − height × y / 100, in pixels, then kept inside the work area as before. None is the placement before it: centred across, the top edge 14 units above the pointer. A group opening or closing places the window again from the pointer where it opened, so the point stays where it was. Set on the *Keys* tab under the hold key's row: a picture of the window (168 × 104, the theme's colours as its preview has them) with nine dots at 0, 50 and 100 % each way and the point as a ring; a click or a drag puts it there, on a dot when within 6 % of one each way; the arrows move it by 1 %, with Ctrl to the next dot, Home to the centre; *Horizontal* and *Vertical* boxes (whole numbers 0–100, a wrong one said in red and Save waits); *Reset to default*, off while none is chosen, when a line says *Default: top centre*. Always enabled. |
| Bar size | none until set (0.19.0, the owner's request; stored as `barSize` `{ "width": 80–10000, "height": 80–10000 }` in whole WPF units, written only when set, and synced; anything else at load is none and the rest is read; a version before 0.19.0 keeps it and writes it back). The free bar's size, the same on every PC; where the bar is stays each PC's own. Written when a resize of the free bar by hand ends (its frame, or *Size* in Alt+Space's menu), one upload for it; a move changes nothing, nor does a docked bar's new thickness or a maximised bar. With none stored, the first save of 0.19.0 on a free bar writes the size it has then. Taken at start, from a loaded copy (sync, the start-up question, *Restore an earlier layout…*) and when the bar is free again (undocked, back from maximised): its top-left corner stays, it is no larger than the work area of the monitor it is on and pulled inside it, which does not change the setting. A docked or maximised bar keeps its size until then; a locked bar takes it too. A bar Windows arranged (snapped to a half or a quarter, or into a snap layout; `IsWindowArranged`, Windows 10 1903 on) is not free for this either way: its size is not stored (a Debug line says so), and a size that comes meanwhile is taken when a drag takes the bar out of the arrangement, instead of the size Windows gives back (review 64 Y1). The log says *Bar sized to …* at Info, category `Layout`, each time the bar takes it (Y2). The window at the pointer has the bar's icon area, so it follows. Not in Settings. |
| Voice hotkey, voice language and microphone | none, the bar's language (0.11.0), and Windows' default recording device (0.17.0); kept on this PC in `this-pc.json`, never in the layout, so a synced, restored or imported bar cannot set them. The microphone: §6.1, *Voice launch* |
| Usage counts | kept on this PC in `usage.json` next to the layout (0.12.0): one block per PC, item ids and UTC times only, written at most every 10 s, at exit, and when Windows signs out or shuts down (0.12.1); never synced, restored, imported or exported, and a removed item's count goes 400 days after its last use. A write that fails (the file held for a moment) is tried again at the next save and at exit; a file that cannot be read at the start is read again at the first save and its counts joined; one that is not the JSON this app writes (empty, damaged) is kept beside it as `usage.json.corrupt-<date>` and this PC counts anew (0.12.1). What this version cannot read in the file (other PCs' blocks, entries, properties) is written back as it was, and no file over 1 MB is written: the oldest uses of items gone from the bar go first. The counts stay in memory for the session when this PC's own id cannot be read, the folder cannot be written, the file is over 1 MB, or it still cannot be read at the first save |
| Keys in the bar | New shortcut Ctrl+N, New group Ctrl+G, Settings Ctrl+, , Find Ctrl+F, Undo remove Ctrl+Z, Remove (the focused icon) Delete, Properties (the focused icon) F2; each can be changed or turned off (Backspace), with Ctrl, Alt or Win unless it is an F-key, Delete or Insert, and no two actions or a system-wide hotkey may share one; menus show the current key; Escape stays fixed (0.9.0) |
| Background transparency | 0 % (opaque), stored as `opacity` (100 − the transparency) and synced. Since 0.14.0 it fades the background only. Without a backdrop the bar stays an ordinary window, not a layered one: WPF draws on a transparent surface and Windows composes it by its alpha (`DwmEnableBlurBehindWindow` with an empty region, which blurs nothing since Windows 8), on Windows 10 as on 11. A click on the background still reaches the bar, which is hit by its rectangle, not by its pixels. While the background is see-through, text is smoothed in grey instead of ClearType, and the names under the icons, the captions of labels and row lines, the empty bar's line and a group's heading have a thin soft edge in the tone that stands out from their colour (near-black under light text, white under dark; review 37 T1), so they can be read over a light or a dark desktop. So do text and symbol icons in the theme's text colour without a tile colour (the Voice and Send to PC glyphs among them), a gauge's text in the theme's colour, and a value in the neutral grey, as the clock's time is without a timer (review 38 T2); a gauge's edge is as wide on the bar as the names'. A tile with a colour of its own, a picture, and values in green, orange or red have none. The separators' lines, in the theme's faint line colour on a solid background, are drawn in the text colour at full strength with the same edge, and the grip, ✕, ▸ and what Enter opens beside the type-to-find box have the edge too (review 39 T3); the notice row and the type-to-find box stand on the theme's hover fill and are drawn as before. If Windows refuses, the background is opaque and the log says so |
| Close button hides to tray | on |
| Keep the bar off the taskbar and out of Alt+Tab | off (0.17.0, the owner's request; stored as `hideFromTaskbar` beside `closeToTray`, written only when on, and synced; under *Window* right under *Always on top*, with a hint that the tray icon and the show/hide hotkey still bring the bar up). Off, the bar has a taskbar button and an Alt+Tab entry; on, neither, as before 0.17.0 |
| Language | same as Windows (English, 繁體中文 or 简体中文; applies at the next start) |
| Font | Windows' own (0.13.0): the list offers it first, then the families installed on this PC by the name they have in the UI's language, drawn in the dialog's font. Stored as `uiFont` (a family's name; one with `,` `#` `/` `\` `:` or over 100 characters is not taken: a layout from elsewhere never makes the app load a font from a file); it syncs as `chineseFont` does. A PC without the family draws Windows' own, says so once in the log, and lists it as "… (not on this PC)", which Save keeps. Since 0.14.0 it is the bar's (*Bar text*): the bar window, its group popups and the bar at the pointer. Its chain is that font, then the Chinese font when it is used, then Windows' own; code and log text keep Consolas first |
| Dialog and menu font | the bar's (0.14.0): *Dialog and menu text* ▸ *Font* offers *Same as the bar* first, then *Windows default (…)*, then the families of the bar's list. It is the font of every other window (Settings, Properties and the rest, the folder stack too), the menus (the bar's context menus and the tray menu) and the tooltips (those over the bar too). Stored as `dialogFont`: nothing for the bar's, an empty string for Windows' own while the bar has a font, else a family's name, taken by the bar font's rules (one that is not a family's name is Windows' own); it syncs. A PC without the family draws Windows' own, says so once in the log, and lists it as "… (not on this PC)", which Save keeps. *Same as the bar* takes the bar's font as it is found on this PC |
| Chinese text | Taipei Sans TC Light when this PC has it, for every UI language but Simplified Chinese, where it is the Windows font (0.12.0); stored as `chineseFont` with the appearance settings, so it syncs, and a PC without the font draws Chinese as before whatever it says |
| Text size | 100 % (0.13.0; 90, 110, 125 or 150 %): stored as `textScale` in percent (nothing for 100; a value outside 90–150 is taken to its end), and it syncs. Since 0.14.0 it is the bar's (*Bar text*). On the bar the names under the icons, separators' captions and the empty bar's line follow, with the name line's height and, when names are shown, the cell's width (never narrower than at 100 %); icons, gauges' numbers and symbol and text icons keep their sizes. The sample under it (*Shortcut 123*) shows the chosen font and size at once; the bar follows at Save |
| Dialog and menu text size | the bar's (0.14.0): *Same as the bar* first, then 90 to 150 %. Stored as `dialogTextScale`: nothing for the bar's, else the percent, 100 too (it says 100 % whatever the bar has); a value outside 90–150 is taken to its end; it syncs. A dialog is scaled whole as it opens, its set sizes with it, so what fits at 100 % fits in proportion; one taller than the screen keeps to the work area and its body scrolls, as before. Menus, tooltips and the tray menu take the size through Windows' menu, status and message font sizes. The sample under it (*Settings 123*) shows the dialogs' font and size, the bar's while they take it, live; a dialog takes a new size when it is next opened, and the folder stack keeps Windows' size, as in 0.13.0 |

**Sharp text (0.15.0, the owner's request: text looked soft).** In every window, the bar's and the dialogs', and in every
menu and tooltip, text is laid out on whole pixels (WPF's *Display* mode) with layout rounding, and smoothed with
ClearType on an opaque background. Before, only the bar and the window at the pointer were laid out that way. Where the
desktop shows through the bar or the window at the pointer without a backdrop, text is smoothed in grey (0.14.0); with
Mica or Acrylic, WPF chooses. Text drawn 20 units high or more (about 15 pt: big text and symbol icons, a gauge's or
the clock's text at large icon sizes) is laid out as drawn (*Ideal*), and so is text under a scale: a dialog at a text
size other than 100 % and the two samples in Settings, since whole pixels at the unscaled size are not whole pixels once
scaled. Text over a picture is drawn as outlines, and text under the see-through look's edge is smoothed in grey by WPF,
whatever is asked. The fonts are unchanged.

Settings live in the same JSON file as the layout and apply immediately on *Save*.

The dialog (0.11.0) has seven tabs: *Appearance* (theme, background, bar background, background transparency, icon
size, spacing, labels, Chinese text, then *Bar text* and *Dialog and menu text*, each with a font, a text size and a
sample, since 0.14.0), *Window* (open with, the window check boxes, start with
Windows, dock to an edge), *Keys* (the show/hide and show-at-pointer hotkeys, the keys in the bar), *Voice* (the voice
hotkey and language, since 0.17.0 the microphone under them and the button to the names table under that, the box filling the field column, a long name cut with an
ellipsis in the closed box and whole in its list; one hint), *General* (language), *Send to PC / Sync* (*Send to PC* until 0.17.1; this PC's name, receiving, the receive folder and
sync, since 0.14.0; under the receive folder the Transfers window's box since 0.20.0) and *Portable* (the data location: on *General* in 0.13.0, a tab of its own, the last, since
0.14.0). Save and Cancel stay under every tab. A tab with a value that cannot be saved shows ⚠ before
its name, and the line beside Save names the first such tab. Ctrl+Tab and Ctrl+Shift+Tab change the tab and put the
focus on its first control; Enter saves and Esc cancels. The page area is as tall as the tallest page, at most 560,
and each page scrolls on a screen too short for it.

A copy loaded while Settings is open (0.19.0 plan 46 WP1; from the Sync window opened over it, or from the tray's) never
has its settings overwritten by the window. When the Sync window over it closes after a load, every tab shows the loaded
bar's settings, what had been typed there for the bar is dropped, and a line under the tabs says *A copy was loaded:
these are its settings now.*; this PC's own parts keep what was typed (the voice keys, language and microphone; this
PC's name, receiving, the receive folder, the Neighbors and direct switches and the STUN box; the data location). And
whatever the window shows, *Save* after a replace puts only the settings changed in the window onto the bar there now
(`LauncherSettings.ApplyChanges`, every stored property, never the unknown JSON); with none changed nothing is saved and
nothing is uploaded. The item windows (Properties, a new shortcut, group or special icon, a label's or row line's text,
*Text look…*, *Repair…*, *Add apps…*, *Import…*, a new workspace's name) do not apply their change when the bar was
replaced while they were open, and a notice says so: it was made on the bar before.

## 8. Persistence

- File: `%LocalAppData%\DesktopIconGrid\layout.json`, written atomically
  (temp file + rename) after every change and on exit.
- Layout history (0.9.0): before a save overwrites `layout.json`, the file as it was is kept in `history\`
  next to it, at most once every ten minutes (a session of rearranging is one entry), the newest 20. *Restore
  an earlier layout…* (options and tray menus) lists them with when each was saved and how many shortcuts and
  groups it holds; restoring keeps the current bar there first, keeps this PC's window placement, and counts
  as a change, so a linked copy uploads it. The history stays on this PC and is never synced.
- Portable mode (0.8.0): with a file called `portable.txt` next to `DesktopIconGrid.exe`, `layout.json`,
  `sync.json`, the logs and the caches live in the program's folder instead, so a tools drive carries
  the bar from PC to PC. `%APPDRIVE%` is the program's drive (`E:`): new shortcuts to files on that
  drive are stored as `%APPDRIVE%\…`, so they keep working when the drive gets another letter, and any
  location may use it, except on Windows' own drive, whose paths are written as they are (0.8.1). A
  `portable.txt` in a folder that cannot be written (Program Files without elevation, read-only media) is
  set aside: the data goes to `%LocalAppData%`, and the app says so once at start (0.8.1). The Google
  sign-in and client secret are encrypted for the Windows user, so each PC keeps its own on the drive (the
  client secret in `sync.json` under the PC's key, the sign-in in `google-token-<PC>.bin`): on a PC new to
  the drive Google asks for a sign-in, and the client secret, once, and PCs that share the drive no longer
  sign each other out (0.8.1); a sync folder needs none. The sync settings on the drive
  belong to the PC that used them last: on each change of PC the bar takes a new sync device id and that
  PC's name (A, then B, then A again makes three ids, and a name typed by hand is not carried along).
  Nothing is lost by it: the copy it last synced is known by its revision, so it is not mistaken for
  another PC's newer one.
- Where the data lives (0.13.0): `portable.txt` holds the data folder on its first line with text in it (only
  the first 4 KB are read). Empty or `.` is the program's folder, as before. A name without a drive is under the
  program's folder (`data`, `..\DIG-data`), `\DIG-data` is on the program's drive, a full name is used as it is,
  and environment variables are expanded, `%APPDRIVE%` too; one pair of quotes around it is taken off. The folder
  is made when it is missing. A line that names no folder (a variable not set here, a character Windows refuses,
  `E:data`, a stream's name, a full name over 248 characters, a line over 1,024 characters or with a NUL) or a
  folder that cannot be made or written sends the data to `%LocalAppData%`, as a read-only one did, and the notice
  at start names that folder. Before 0.13.0 any text meant the program's folder, and copies have notes in the file:
  when the folder the line names has no bar (or the line names none) while the program's folder has one, the program's
  folder stays in use, nothing is made, and the start says so once, in a notice and in the log, with the way to move
  the data (Settings ▸ Portable ▸ *Data location*). Whatever the folder, a copy with `portable.txt` is a portable copy: it asks before it
  adds a Run entry, does not add itself to *Send to* (also when its folder could not be used), keeps a Google
  sign-in per PC, and writes the paths on its own drive with `%APPDRIVE%`.
  - Settings ▸ Portable ▸ *Data location*: *This PC* (`%LocalAppData%\DesktopIconGrid`) or *Portable: folder* with
    the folder as `portable.txt` is to say it (Browse writes one under the program's folder as it is from there,
    `.` or `data`, any other in full); *Now:* is the folder in use, with *Open folder*. A changed folder is checked
    at Save: a name that is no folder's holds Save back, with ⚠ on the tab; one that cannot be made or written is
    said under the choice and nothing is written. Then, when there is a bar to copy and the folder is another, one
    question: *Copy* (the bar, its workspaces, its usage counts and the icons and recordings it uses), *Don't copy*
    (the default: only the place changes, and a folder without a bar gets an empty one) or *Cancel* (the dialog stays
    open). It also says what stays behind: sync is set up again there, and commands approved again. Once the dialog closes, what waits is written, the copy is made,
    `portable.txt` is written (or taken away for *This PC*), and *Restart now* or *Later* is offered; until a
    restart the bar keeps its old folder. When `portable.txt` cannot be changed (the program under Program Files)
    or the copy fails, that is said and the place is not changed.
  - Bringing this PC's bar into a portable copy copies `layout.json` (written by the layout's own save, with the
    paths on the program's drive as `%APPDRIVE%`: the shared locations, start folders and icons, and of the locations
    kept per PC only this PC's), `workspaces.json`, `usage.json`, and the folders `icons\` (pictures from the web, the
    bar's paths to them made the target's) and `sounds\` (recordings, named after their icons). Not copied: the
    command and health check approvals (`command-trust.json`), the Google sign-in, `sync.json` (its link to an
    account or a folder, and its device id: two copies must not be one device), `this-pc.json`, the logs, the
    layout's history and the Drive cache. A file already there is first renamed `<name>.before-import-<date>`;
    nothing is written over. It is asked once at the
    start of a portable copy that has no bar of its own while `%LocalAppData%` has one (*Import* or *Start empty*,
    the default, which saves the empty bar so the question does not come again), and from *Import this PC's data…*
    in Settings ▸ Portable, shown in a portable copy whose data is not `%LocalAppData%`'s when this PC has a bar
    there: that one restarts the bar, which brings it in before it reads its bar.
- A start is clean when `layout.json` can be read, no earlier question is open and no bar is saved beside it; then the backup
  is not even opened. JSON with neither `version` nor `items` is no layout and counts as unreadable. A start with no layout file at all, in a
  folder that can be looked at, is a first start. At every other start one rule holds (0.21.0):
  - *Which bar is shown:* `.chosen` if it can be read, as the user said *Yes* to it, else `layout.json`, else the later written of `.bak` and `.meanwhile`,
    else an empty one. The message says which it is.
  - *Nothing is lost:* before anything is written, every one of these files that can be read is in the history, listed under
    *Restore an earlier layout…* with a line that says which file it was; while the bar is held none of these entries goes,
    afterwards the newest 20 stay. Every one that cannot be read is moved to `<name>.corrupt-<timestamp>`, and the message
    names it, at later starts too, also after the folder was moved. Files that held the same are one entry that says both. The
    message lists at most five files and says how many more there are. One that can be neither copied nor moved is left and not written to in that run.
  - *The bar is held:* it is not uploaded by itself and no background picture is deleted until the user says it is right:
    *Yes* to the question at the start, which defaults to *No* and comes again at each start (`layout.json.unconfirmed` stands
    for it, and is written before any file is moved), an earlier layout restored, or a copy loaded or saved by hand in the
    Sync window. While it is held no save renews `layout.json.bak`. The hold ends once the bar is saved as `layout.json` and
    the backup has been read.
  - *Saved beside:* while `layout.json` has to be left alone, the bar is saved as `layout.json.meanwhile`. After *Yes* the file
    is put aside as `layout.json.replaced-<timestamp>`, and is in the history if it can be read, and the bar takes its place; what is
    put aside after the answer is told of once, then or at the next start; while that is not possible the bar is
    `layout.json.chosen`, and if the program ends before it is, the question comes again. Every path the app shows, and the
    history, go by where the bar is saved now.
  - A copy of the data to another folder takes the bar that runs, and its hold with it: the files put aside and the bars found
    at its starts too. An import is prepared in a folder of its own in the target first; when a step fails, the target's files
    get their names back and nothing is copied.
  - Someone who answers *No* at every start and goes on working has one more entry in the history for each such start.
  - A portable copy whose named folder cannot be reached starts with this PC's folder instead and says so, as since 0.13.0;
    the question about a folder out of reach is for one that goes away after that look, and for this PC's own.
- A file another program holds (a sharing or lock violation), or a folder that cannot be reached (a stick that is not in, a
  share that does not answer), is asked about when that file could be the better bar: tried for two seconds, then *Try again*,
  *Start without it*, which says with what, or *Close the program*. Any other trouble (a bad sector, rights) is a file that
  cannot be read (0.21.0).
- When another program takes hold of `layout.json` only after a good start, a save fails: a notice says so, and the change is
  in the running bar alone until a later save succeeds. Nothing is saved beside the file then. A held backup alone does not
  stop a save.
- A member of `settings` or `window` that cannot be read has its default (a shortcut key none) and a line in the log;
  *Start with Windows* and *Start hidden* then say what Windows' own list says, which stays as it is. `version`, `items` and
  `settings` themselves of a wrong kind still make the layout unreadable (0.21.0).
- An item that cannot be read costs itself only (0.21.0): it is a placeholder, like one of a newer version, and is saved
  as it was; with a group, its items are inside it. Of two settings of one icon whose names differ only in capitals the
  later one counts. Such an item goes with the bar into the synced copy; a PC with a version before 0.21.0 cannot load
  that copy.
- Shape (abridged):

```json
{
  "version": 1,
  "settings": { "iconSize": 32, "cellPadding": 10, "showLabels": false,
                "doubleClickToLaunch": false, "alwaysOnTop": false,
                "theme": "classic", "backgroundColor": "#73806E" },
  "window": { "left": 100, "top": 100, "width": 520, "height": 180 },
  "items": [
    { "$type": "shortcut", "id": "…", "name": "WinSCP", "location": "U:\\E\\WinSCP\\WinSCP.exe",
      "parameters": "", "iconPath": null, "multiLaunch": true },
    { "$type": "group", "id": "…", "name": "Tools", "iconPath": null,
      "items": [ { "$type": "shortcut", "…": "…" } ] }
  ]
}
```

## 9. Sync across PCs (Google Drive or a synced folder)

Keeps named copies of the settings and icons where several PCs can share them: on Google Drive, or
(0.8.0) in any folder that OneDrive, Dropbox, Google Drive for desktop or a network share keeps in step.

- **Copies**: one JSON file per copy (`Work.json`, `Home.json`, …) containing the settings and items,
  plus who saved it and when — in a `DesktopIconGrid` folder in My Drive, or in the chosen folder.
  The window position stays on the device; since 0.19.0 the free bar's size travels with the settings (`barSize`, in
  the settings table). Any number of copies, each with its own name.
- **A synced folder** (0.8.0): *Where the copies are kept → A folder…* needs no Google project and no
  sign-in. Copies are written like `layout.json` (a temporary file, flushed, then moved over the old
  one). A copy's time is the file's last-write time, which the sync programs carry between PCs, and the
  device that saved it is read from the copy, so the linked copy works as on Drive. Which copy is newer is
  decided by each save's random *revision*, not by the times: this PC remembers the revision it last wrote
  or loaded, and another PC's save with another revision is a conflict however its time compares (a
  sync program carries the writer's own time, a save made offline arrives late, and a clock can be wrong).
  Copies from before 0.8.0 have no revision and are compared by time, as before. On Google Drive, whose
  times are Drive's own, a later time counts as well: a PC still on 0.7.0 names only the properties it
  knows when it updates a copy, and Drive keeps the revision of the save before it. A linked copy that cannot
  be read (still arriving) postpones the upload by a minute instead of being overwritten.
  A copy's name that Windows does not allow in a file name is kept inside the copy (`Home: desk` is
  saved as `Home_ desk.json` and listed as *Home: desk*). The copies OneDrive or Dropbox make after a
  conflict (`Work-LAPTOP.json`, `Work (1).json`) are listed under their own file names with their device
  and time, so they can be loaded or deleted (from 0.11.0 each copy records the file it was written to as
  `"file"`, so a copy found in any other file is known to be a conflict copy; that is believed only of a file
  named after the copy's name, with or without a number, and a name is listed once, by its unnumbered file first;
  copies without it, saved by 0.8.0 to 0.10.0, are judged by file name and number, and those versions ignore the new property); a file that cannot be read yet (still arriving) is listed
  without a device and is never overwritten as this PC's own copy. Loading such a copy applies it but keeps
  the PC linked to the copy it was made from, the file every PC uploads to; the next upload then asks before
  it replaces another PC's save there (0.8.1). The start-up question and the "not uploaded" message name
  the linked copy's conflict copies. Choosing another place unlinks the device (after asking) and moves
  nothing; it waits for an upload that is running, and every sync operation uses the place it started
  with (0.8.1). The Google account stays available for Google Drive Buckets.
- **The word** (0.19.0): in Chinese a copy is a 設定備份 (zh-Hant) or 设置备份 (zh-Hans): the heading 設定備份, the place
  設定備份存放位置, the counters 有 {0} 個設定備份。, the titles 載入設定備份 / 取代設定備份 / 刪除設定備份; before 0.19.0 it was
  副本. 副本 stays only where it means something else: a portable copy of the program (可攜式複本, zh-Hans 便携副本) and the
  copy of a layout file a newer version wrote. English says copy; keys, file names and the JSON did not change.
- **Device name**: each PC has a name (defaults to the computer name) shown to other devices
  as the one that saved a copy.
- **Dialog** (options menu ▸ *Sync across PCs…*, called *Sync with Google Drive…* before 0.8.0):
  where the copies are kept, connect/disconnect the Google account, enter the device name, list the
  copies with their save time and device, *Save as* a new copy, *Overwrite* or *Load* the selected
  copy, *Delete* a copy. The Google account's group has a short heading and says what the account is for in a line
  under it, and a problem is said once at the bottom of the dialog, in the fuller of its two lines (0.12.2).
  Since 0.16.1 (the owner's request) it shows only what belongs to the place chosen for the copies. With Google Drive:
  the two choices, and the account's group directly under them as before; the folder's row and its hint are not shown.
  With a folder: the two choices, the folder's row and hint, and the Google account only when something needs it (an
  account is connected, a sign-in is under way, or a Google Drive Buckets icon is on the bar or in a group; the layout
  holds no other place for one), then as the dialog's last section under the copies: one line, closed at first, *Google
  account for buckets* (投遞箱用的 Google 帳戶) with the account's state at its right (*Connected as …* or *Not
  connected*), 8 units before the line's arrow; opened, it holds the same group (what the account is for, *Connect*, *Cancel* or *Disconnect*, the Google
  API credentials). It opens by itself while a sign-in runs and when one fails, and is closed each time it comes back.
  Switching place changes what is shown at once and the window's height follows; the two choices stay at the top, and
  *This device*, the copies and the status lines stay. What is not shown is collapsed (out of the Tab order and of UI
  Automation), not disabled, and nothing in it is forgotten: the account's part is one panel moved between the two
  places, so a secret typed and not yet saved stays. The first choice reads *Google Drive (needs a Google sign-in)*.
  Choosing Google Drive still takes the folder out of the settings (that is the choice); while the dialog is open the
  folder picker opens at that folder again.
- **Linked copy**: saving or loading links the device to that copy. Changes are then uploaded
  automatically a few seconds after they happen, and at startup the app offers to load the
  copy when another device saved a newer version. Auto-upload never overwrites a newer copy
  from another device; it reports the conflict instead so the user chooses in the dialog.
  Since 0.17.0 (the owner's request) the list marks it: in the *Name* cell of its row, at the column's right end, a tag
  *Linked* (已連結, 已链接) in a thin frame (border 1, corner radius 3, no fill), frame and text in the row's own text
  colour so a selected row, a disabled list and High Contrast stay readable, in the list's font. The name takes the rest
  of the cell and ends with an ellipsis at least 8 units before the tag, which is never cut; every row keeps the tag's
  height, so the tag makes no row higher. The columns keep their widths. Which row: the copy whose file is the linked
  file, else the first copy of the linked name that is not a sync program's conflict copy (any case) — one rule
  (`SyncService.LinkedCopy`) that the uploads and the start-up check use too, so the mark is always on the copy the
  uploads go to; the list's first selection is that copy as well. A conflict copy of it (`Work-LAPTOP`) is not marked,
  and loading one keeps the mark on the copy it was made from, as the link stays there. The mark follows the link at
  once after *Save*, *Overwrite*, *Load*, *Unlink*, a change of place and *Refresh*; no row has it while the device is not
  linked or the linked copy is not in the list (another PC deleted it). A screen reader reads each row by its copy's
  name, the linked one's as *Work, linked* (工作，已連結; 工作，已链接); typing a name's first letters in the list finds
  it. The line under the buttons is unchanged. Since 0.17.1 the list is four rows high, measured on a row as the look
  draws it, and the *Name* column takes the width the other two leave with the vertical scroll bar's width kept free,
  so no horizontal scroll bar comes and nothing moves when a fifth copy arrives.
- **Account access**: Google's OAuth flow for installed apps (browser sign-in, loopback
  redirect, PKCE) with the `drive.file` scope. Tokens are stored encrypted (DPAPI) and renewed
  automatically; the user signs in again only if Google revokes the refresh token.
- **Credentials**: Google requires an OAuth client per app, which the user creates in Google
  Cloud Console (project → enable Drive API → consent screen → Desktop app credential). The
  dialog accepts the client ID/secret or the downloaded `client_secret.json`. Publishing the
  consent screen avoids the 7-day token expiry of "Testing" status.
- Local state in `%LocalAppData%\DesktopIconGrid\sync.json` (device name, credentials, the sync
  folder if one is used, linked copy, last sync time) and `google-token.bin` (encrypted token). When
  another program holds `sync.json` at start (a virus scan at logon, a sync program), the session runs
  with blank sync settings kept in memory only, never written over the file, and the sync dialog says
  so; the next start reads them again (0.8.0).

## 10. Icon extraction

What a tile shows, the first that applies (0.12.0 adds symbols to the second):

1. An image chosen in Properties (*Change icon…*, *From a web address…*).
2. A text icon or symbol; for Send to PC and Voice without one (or with the emoji an older version gave them),
   their symbol.
3. A special icon's live drawing (gauges, the clock, the volume).
4. The icon of the Location, extracted as below.

Order of attempts for that icon, with an in-memory cache keyed by path and size. The size asked is in device pixels:
since 0.15.0 the first of 16, 20, 24, 32, 40, 48, 64, 72, 80, 96, 128 and 256 at or above the icon size times the
highest display scale of the monitors (so the bar and the window at the pointer draw from enough pixels on any of them),
and 256 above that; the cell scales it down with high quality, and a smaller image is never stretched up below 256
pixels. A change of monitors or of a scale that asks for another size loads the icons again. Before, the bar asked for
twice the icon size whatever the screen.

1. Explicit image file (`.png`, `.jpg`, `.bmp`, `.gif`, `.ico` — largest matching frame).
2. `path,index` icon resources via `SHDefExtractIcon` (any size up to 256 px).
3. `IShellItemImageFactory` for files, folders, `.lnk` and CLSID parsing names — gives
   the same high-resolution icon Explorer shows. Since 0.13.0, a file's picture that comes back as a small icon in
   the middle of a larger bitmap, as the shell gives for a file with no image as large as asked, is replaced. It is
   known by the shell's frame around it: the outermost rings of the bitmap drawn on nearly all of each side, at
   most 4 % of the side wide, with an empty ring inside; then any centred icon inside it counts (PCMan's 48 px icon
   in 64, 96 and 128). Without a frame, an icon drawn on less than 70 % of the width and of the height, centred within
   a tenth of the side, counts. It is replaced by the file's own icon at the size asked (`SHDefExtractIcon`, which scales
   the best image the file has; for a `.lnk`, the icon it names, else its target when that holds icons), else by the
   drawn part cut out as a square, which the cell scales up. Any other picture is the shell's, pixel for pixel;
   folders and shell names are as before.
4. System image list (`SHGetFileInfo` + `SHGetImageList`) by extension for paths that
   do not exist yet, and a browser icon for `http(s):` links.
5. A built-in placeholder glyph.

## 11. Project layout

```
DesktopIconGrid.slnx
src/DesktopIconGrid.Core/      models, ordering/grouping logic, JSON storage, launch info, Google OAuth + Drive client, sync — no WPF, testable on any OS
src/DesktopIconGrid/           WPF app: window, grid control, dialogs, shell interop, view models
src/DesktopIconGrid/Resources/ Styles.xaml and the UI text: Strings.resx (English) with Strings.zh-Hant.resx and Strings.zh-Hans.resx
src/DesktopIconGrid.Core/Resources/  CoreStrings.resx: names of the ready-made Windows items, in the same three languages
src/DesktopIconGrid.Plugin.Abstractions/  the contract a plugin is compiled against (§2.8); needs nothing but the framework
samples/ClockWords/            a sample plugin
tests/DesktopIconGrid.Core.Tests/   xunit tests for the core library
tests/DesktopIconGrid.TestPlugin/   a plugin that misbehaves on request, for the host's tests
```

Adding a string: add the key to `Strings.resx` and to both translations, add the matching property to
`Strings.Designer.cs` (Visual Studio does this on save; without it, copy a neighbouring property), then
use `{x:Static r:Strings.Key}` in XAML or `Strings.Key` in code. `StringsTests` fails the build's tests
when a translation or a `{0}` placeholder is missing.

## 12. Delivery phases

**Phase 1 — usable launcher** *(done)*
Borderless bar (grip, close, resize, options arrow), flowing icon grid, shortcuts with
the full properties dialog, icon extraction, click to launch, drag to reorder, drop
from Explorer, context menus, settings dialog, JSON persistence, window placement.

**Phase 2 — groups, Windows items, multi launch** *(done)*
Group items with popup grid and drag in/out, *Add Windows item* catalog,
Multi Launch membership and launch-all.

**Phase 3 — Google Drive sync** *(done)*
Named settings copies on Drive, device name, save/load/delete, linked copy with
automatic upload and startup check, OAuth with automatic token renewal.

**Phase 4 — special icons** *(done: framework, CPU and disk gauges, Google Drive Bucket with viewer)*
Special icon item kind and handler registry; CPU and disk usage gauges; Google Drive Bucket
(click to open the folder, drop files to upload, Ctrl+click to browse and download) as
specified in [docs/SPECIAL_ICONS.md](docs/SPECIAL_ICONS.md).

**Phase 5 — desktop integration** *(done)*
Global show/hide hotkey; tray icon with show/hide, reset position and the common commands
(close hides to tray); start with Windows and docking to a screen edge with auto-hide (0.4.0).

The releases after 0.6.0 follow the plan in [docs/ROADMAP.md](docs/ROADMAP.md), which has the full
description and the "done when" of every item:

**0.7.0 "Get there faster"** *(done)* — unknown JSON properties kept through load and save (the
prerequisite for everything after it); click a running item to switch to it; the launch options every
`.lnk` has; type to find, and open the grid at the pointer; launch feedback; separators; colour tags. The
voice spike's first answer (§6.1): no, for want of the zh-TW speech pack; it runs again once the pack is
installed.

**0.8.0 "One bar, every PC"** *(done, released early)* — sync through any folder (OneDrive, Dropbox, NAS);
shortcuts that survive other PCs (missing targets, repair, per-device locations, portable mode); *Add
app…*. It came early to carry the fixes from the review of 0.6.0 and 0.7.0, so the rest of its plan
moved to 0.9.0.

**0.8.1** *(done, released 2026-11-06)* — the fixes the review of 0.8.0 placed after the release: loading a sync
program's conflict copy, switching where the copies are kept while an upload runs, an offline network
share, portable mode on the system drive and on read-only media, the Run entry of several copies,
*Repair…* for a folder, and the placeholder checks for ssh and WSL that 0.8.0 left for later.

**0.9.0 "The bar tells you things"** *(done, released 2026-11-10)* — what moved from 0.8.0: the import dialog,
layout history, command line and Send To; keys of the bar's window in Settings; the command tile, with
commands from elsewhere paused until approved on each PC; a health light on a shortcut, approved the
same way.

**0.10.0 "Bigger moves"** *(done, released 2026-11-11)* — what was planned for 0.9.0 and was not in it: more
gauges (memory, battery, network) with a sparkline, the clock and timer tile, folder stacks, paste to a
bucket, the microphone tile. Then workspaces (Multi Launch that puts windows back) and sending a file to
another PC through a sync folder.

**0.11.0** *(done, released 2026-11-18)* — the fixes the review of 0.10.0 placed after the release (0.10.1 was
not released on its own), a volume tile, dropping a file onto a program inside a folder stack, Send to PC
through Google Drive, and voice launch.

**0.12.0 "Find it, see it"** *(done, released 2026-11-18)* — notices with a kind and a click that leads somewhere
(the Windows toast with actions stays for 1.0.0), a two-line Parameters hint with the rules behind *More*, symbol
icons with a tile colour, usage columns in the names table, and Chinese text in Taipei Sans TC Light, installed on a
click (§13 item 3).

**0.12.1** *(done, released 2026-11-19)* — what the review of 0.12.0 found after the release: English texts that are cut, the
font install, usage counts at sign-out and after a damaged file, sync problems that lead to the Sync window, and
the notes of 0.12.0.

**0.12.2** *(done, released 2026-11-20)* — what the release check of 0.12.1 found: the Chinese font found past a damaged copy, a
minimise that counted as a use, the Sync window's Google heading and its problem said twice, and a usage save that
could fail without trying again.

**0.13.0 "Where it lives, how it reads"** *(done, released 2026-11-21)* — the owner's requests after 0.12.2:
`portable.txt` holds the data folder, with a *Data location* block in Settings and this PC's bar brought into a
portable copy; icons that came out smaller than the others; hint text in the dialogs' text colour; *Send to PC*
added before sync is set up; a font and a text size for the interface; and what the release check found (a note in
`portable.txt`, the shell's frame at every size, names at larger text, icons and recordings in the import).

**0.14.0 "Rows, looks and places"** *(done, released 2026-11-21)* — the owner's requests after 0.13.0: separators that
start a new row (a line across the bar, with a caption if wanted, and a line at a row's start); the transparency slider
fades only the bar's background; the data location on a tab of its own; a Send to PC tab with this PC's name and the
receive folder; text or symbols drawn over an icon's picture; the program's icon set; dialogs and menus with their own
font and text size; and what the release check found (names, glyphs, gauge text, lines and the bar's own marks that
read over a light desktop while the background is see-through).

**0.15.0 "Locked and at hand"** *(done, released 2026-11-22)* — the owner's requests after 0.14.0: the window at the
pointer as the bar's twin; a key held to show the bar at the pointer; a lock on the grid; for the custom theme a colour
picker, hover and focus colours, and a background picture with its position and zoom that travels with sync; the text
icon window for captions and widgets, with an offset; more icon sizes; sharp text in every window; and what the review
found (the new rows in Settings' label column, a stronger edge over a picture, a tooltip that goes with the focus, a
picked file over 50 MB refused before it is read).

**0.16.0 "Where the pointer is"** *(done, released 2026-11-24)* — the owner's requests after 0.15.0: the window shown
while a key is held without the search box; where the window at the pointer sits relative to the pointer; the custom
theme's settings shown only for the custom theme, as one block; a text look for a widget's name; and what the release
check found (the caption inside a widget's tile taking the name look field by field, the name part's label).

**0.16.1** *(done, released 2026-11-27)* — the owner's requests after 0.16.0: the lock on the grid keeps the bar's size
too; the sync window shows only what belongs to the place chosen for the copies; and what the release check found (the
account line's state kept clear of its arrow).

**0.17.0 "On the taskbar"** *(done, released 2026-12-04)* — the owner's requests after 0.16.1: the bar on the taskbar and in Alt+Tab
unless Settings keeps it off them; the tray icon working when the program runs as administrator. Then three more (plan
40): the microphone voice launch listens with, chosen under Settings ▸ Voice; the copy this device is linked to marked
*Linked* in the sync window's list; and each window's round buttons kept to that window (the owner's report of 設定 →
可攜 without 這台電腦 checked waits for its cause). Then (plan 41) the names table opened from Settings ▸ Voice; and what
the release check found (the voice window saying why a chosen microphone could not be used).

**0.17.1** *(done, released 2026-12-04)* — the owner's requests after 0.17.0 (plan 43) and three small items from the 0.17.0 checks
(plan 42 WP4): the Settings tab *Send to PC / Sync*; a shortcut missing on this PC drawn grey; the sync window's list
of copies four rows high without a horizontal scroll bar, the log viewer's rows in the Windows 11 look, and the voice
window's choices named for screen readers; and what the review found (a missing folder stack's tooltip without "click
to look for it").

**0.18.0 "Neighbors"** *(done, released 2026-12-05)* — plan 42: each PC's network addresses in the sync place (WP1), the
Neighbors map under Settings ▸ Send to PC / Sync (WP2), and the Computer icon (WP3); nothing is sent to an address, no
socket is opened, no package is added. With what the reviews found: the watcher off the bar's thread and made again, a
card's addresses under this PC's own rule, gateway first (review 56); the away line's words, the caption following a
renamed PC, a missing sync folder as a failed look, removals of another PC only, the map's rows as the copies' (review 57).

**0.19.0 "Direct"** *(done, released 2026-12-10)* — plan 44: a direct WebRTC connection between the owner's PCs, set up
through the sync place, with a STUN server for the internet and no relay (WP1: the engine, SIPSorcery, behind one door,
its licences next to the program; WP2: the signalling; WP3: *Online*; WP4: sending files to a Computer icon over it,
else through the sync place; WP5: the setting; WP6: what is seen). Plan 46: Settings keeps a copy loaded under it, and
the bar's size is the same on every PC (`barSize`). Plan 47: the connection's story in the log, *Check connection*,
*Retry now* and *Connection log…*. Plan 48: *This PC's name*. Plan 50: 設定備份 / 设置备份 for the sync copies. With what
the reviews found: the third signal message (`ready`), sessions never taken twice, a binary message over 16 KB closing
the connection, SHA-2 fingerprints of their full length only, the desk under one lock (review 59); the wait counted
from a failure, the ready again after that PC's wait (review 60); a bar Windows snapped keeping Windows' size and the
log's *Bar sized to …* (review 64); *Retry now* at most once a PC in 10 s and the check taking other PCs' ids only
(review 65); 可攜式複本 / 便携副本 for a portable copy (reviews 65 and 66).

**0.20.0 "Transfers"** *(done, released 2026-12-31)* — plan 45, with review 64's decisions, in the order WP4, WP2, WP1, WP3. WP4: grey
for a path that cannot be reached (a letter without a drive at once; a network, removable or optical drive and a share
by a look at its root, 2 s, off the bar's thread). WP2: a Send to PC icon goes directly while its PC is online, with
the Computer icon's dot, *Online* / *Offline* line and notices, only while the direct connection is on and that PC has a
card. WP1: a folder to a Computer or Send to PC icon goes directly as one folder, all or nothing, to a PC with 0.20.0 or
later (5,000 files, 16 levels, 20 GB), pipelined with SHA-256 in `done`. WP3: the Transfers window, both ways, at
once, with the measured rate and the time left at it, a ✕ for each row, and a setting (on by default) under the receive
folder. Plan 51: a file refused because the PC does not receive is offered on that PC's bar, and its card says so. Plan 52:
*Drive mapping*, this PC's drive letters for folders and shares, with the bar's own memory of passwords, and a grey tile that
offers its drive. Plan 53: the same drives for programs run as administrator, made by a small native helper that a scheduled task
starts, off by default. With what the reviews found: a late answer taken and a late failure read (review 67); no `.part` left by a
late cancel (review 68); OneDrive's folders sent as what they are, the log's lines for each transfer, the window and the folder stack in the
dialogs' colours (review 70); a row for a new drive and another try when the network changes (review 72); the box always
clears, and a floor for the .NET runtime that is shipped (review 74); saving stores and only *Connect* connects (review 76);
only the user's own connection forgets a refused password (review 77).

**0.20.1** *(in progress)* — the owner's request after 0.20.0 (plan 54): a widget's name typed in *文字外觀… / Text look…*.

**0.21.0 "One bar, many PCs"** *(next)* — plan 49, read only so far.

**1.0.0 "Ship it"** — the existing backlog: installer (MSIX/winget), code signing, and the Windows toast with
actions.

Not yet placed in a release: the accent theme, spring-loaded groups and the Windows menu (Shift+right-click).

## 13. Reliability and polish backlog

Three independent review rounds (of commits 85a52e9, 1ce4e3c and b150bbe) have been worked
through; 0.2.0 is the result (see CHANGELOG.md). Done from them: single instance with
show-on-relaunch and foreground handover, no window-less process after a startup error, unknown
item kinds and newer layout versions preserved (the version number too), durable saves with
`layout.json.bak`, sync conflicts decided by Drive's clock and a per-install device id with the
linked file id used for every overwrite, one `DesktopIconGrid` folder even when two devices
connect at once, Mark-of-the-Web with source URLs on downloads and no direct launch of
executables, timeouts on every HTTP phase, resumable uploads that honour `Range` on 308, probe
the session, back off with jitter and honour `Retry-After`, one folder listing per upload run,
revoked-token recovery, complete run logs, Windows argument quoting, hotkey registration that
keeps the old key on failure, per-instance MCI alias, the pending upload flushed on exit
(including one already in flight), icon lookups on one message-pumping STA worker with a 20 s
deadline, stale results dropped, one shell call per path, the properties preview and the
Windows-item menu icons off the UI thread, running badge by executable path (never the shell or
an app-execution alias), a release workflow with checksums and embedded symbols, and a Windows-only
test project for the WPF side (icon worker, path matching, frozen icons, sync flush, uploader
listings, properties debounce). A hung icon lookup retires the worker and a fresh one takes over
the queue, local lookups go before network ones, and settings copies are listed from every app
folder on Drive.

Still open, in the order they should be taken:

1. **Drive cache freshness** — done in 0.6.0 (a `.stamp` next to each cached copy with size, modified
   time and MD5; reserved device names get a suffix in `FileNames.Safe`).
2. **Multi-monitor** — done in 0.6.0: the placement is saved in device pixels with the monitor's device
   name and restored there with `SetWindowPos`; the any-scale check against the real monitors remains the
   fallback for older files and for a monitor that is gone.
3. **Localisation** — done in 0.5.0 (`.resx` tables with zh-Hant/zh-Hans, a Language setting, the
   text-icon default font by UI language). By design the log and the error texts from Google and
   Windows stay in English. Since 0.12.0 the app's Chinese text can be Taipei Sans TC Light (台北黑體,
   JT Foundry, SIL Open Font License 1.1): every window's font is its Latin font as before (Segoe UI), then that
   font from its file for what the Latin font lacks (Chinese, full-width punctuation, bopomofo, kana), so Latin
   letters and digits and all sizes stay as they were. The bar, its popups, the pointer and stack windows, every
   dialog of the app's own (classic or Fluent), menus, tooltips and the tray menu take it, and Consolas text (the
   logs, an approval's details) takes it after Consolas (0.12.1); text icons, gauges' numbers and symbol icons keep
   their own fonts, and Windows' own message boxes, which the app does not draw, keep Windows' font. The font is
   found in `Fonts\` next to the program, then among the fonts installed for this user, then for every user, and
   always used by its file, so another weight of the family installed on the PC is not picked; a file of that name
   that holds no font that can be read (empty, damaged) is not taken as found (0.12.1): the next place is looked at,
   and that file is said once per run in the log (0.12.2). Only the Light face is there: where the app asks for bold, WPF draws it Light,
   without a fake bold, while the Latin of that text stays bold.
   It is never shipped with the app. Settings ▸ Appearance ▸ *Chinese text* offers it when the PC has it, and
   otherwise a button that, after asking, downloads `TaipeiSansTCBeta-Light.ttf` (20,279,264 bytes) from the locked
   mirror at GitHub (`vp-tw/taipei-sans-tc`, commit 24ca88e), checks its length and SHA-256, and installs it for this
   user without an administrator: into `%LOCALAPPDATA%\Microsoft\Windows\Fonts`, listed under the user's fonts in
   the registry, announced to the running programs, and drawn by the bar at once, whatever Save or Cancel does
   then (0.12.1). Anything else (another length or digest, no connection, a folder or registry that cannot be
   written, a different file of that name already there or one that cannot be read, the font's name already listed
   for another file) installs nothing, is said in the row, and offers the author's page to install it by hand. The
   button never runs by itself, and nothing uninstalls the font: Windows Settings ▸ Fonts does.
4. **Non-modal errors** — done in 0.4.0 (tray notifications with the log viewer one click away;
   Undo for Remove). Since 0.12.0 a notice has a kind and a target: information (a file received, a timer's
   phase, files sent) shows the information icon and is not shown at all during Windows' quiet time (it is
   only in the log then), a warning shows the warning icon at once; files received from one PC in one look make
   one notice that lists them; a click on the balloon goes where the notice is about (the received file, or the
   first of several, selected in its folder; the Sync window for a problem of sync, of Google Drive or of
   receiving, sync's own since 0.12.1; the bar for a timer; the log for another failure; nowhere for a notice of
   something that went well, with nothing to show) and only for the last notice, once. A text too long for the balloon (255 characters) is cut after a
   whole line when there is one in its last 80 characters. Still open: a toast with actions instead of the
   classic balloon (planned for 1.0.0: it needs the app registered with Windows, which the installer does and a
   portable copy must not).
5. **Table stakes** — installer (MSIX/winget), signed releases (planned for 1.0.0); versioning from the
   tag is done by the release workflow, start with Windows and dock/auto-hide are done (0.4.0).
6. **Engineering** — done in 0.6.0: the tray icon is a `Shell_NotifyIcon` on a hidden window of its own
   (WinForms is no longer referenced), and app-execution aliases are resolved through their reparse data
   (any process from the package folder lights the badge). Still open: CI builds `main` and `claude/**`
   branches;
   restrict it to `main` plus pull requests once development moves there.

## 14. Out of scope (for now)

Left out of the 0.7.0–1.0 plan on purpose:

- **Nested groups.** Two levels of popups on a small bar get fiddly; folder stacks cover deep trees.
- **Web search, calculator or file search in the find box.** PowerToys Run and Command Palette do that
  better; the bar's search finds only the bar's items.
- **Gmail or Calendar tiles.** Restricted and sensitive Google scopes and their verification, on top of
  the hardest setup in the app.
- **A DLL plugin system.** Code loaded into the bar is a security and support burden; the command tile
  covers the need out of process.
- **A URL protocol that can launch items.** Any web page could fire it. If a protocol is ever added, it
  may only show or hide the bar.
- **Several bars at once.** Every placement, dock, auto-hide and full-screen path stabilised in 0.4–0.6
  would double. If users ask, start with profiles (switch the whole item set from the tray).
- **Low-level keyboard or mouse hooks** (hold-to-talk, hot corners). They slow all input when the app
  hangs and antivirus products flag them; `RegisterHotKey` and the AppBar edge are enough.

Still out of scope from the first plan: per-item hotkeys, themes or skins beyond the theme palette (an
accent theme is on the roadmap), and dragging the bar's own icons out to Explorer.
