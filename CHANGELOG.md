# Changelog

All notable changes to Desktop Icon Grid. The format follows [Keep a Changelog](https://keepachangelog.com/);
version numbers follow [Semantic Versioning](https://semver.org/).

## [0.21.0] – in progress

### Added

- **Plugins**: tiles that somebody else's program fills, on this PC. *Add special icon* ▸ *Manage plugins…* opens the new window *Plugins*, which installs a
  `.digplugin` file, updates, turns off, exports and removes one, and runs one you are writing straight from its build folder. A plugin is a program with all
  your rights: nothing of it runs before you approved exactly that file on this PC, and every other file is asked about again. Each runs in a process
  of its own, so one that hangs or crashes does not take the bar with it. Writing one: `docs/PLUGINS.md`, with a sample in `samples/ClockWords`.
- **Plugins on your other PCs**: the window lists plugin files from folders you name (network folders too), from the sync place, and those another PC sent.
  *Sync the files of installed plugins*, off until you tick it on a PC, puts the files of this PC's approved plugins into `plugins` in the sync
  folder or on Google Drive. *Send to PC* sends one over the direct connection, where it waits apart from your received files. Nothing is installed by itself: each PC approves
  for itself. A newer version shows *Update* at the installed plugin, and a tile whose plugin is missing says so and offers its file when there is one.

### Changed

- In the Windows 11 look the buttons of the dialogs (Save, Cancel and the like) have that look too, and the default one is filled with the accent
  colour. Their sizes and places are the same; the classic look and High Contrast are unchanged.
- The text of a command tile may no longer hold characters that do not show: invisible tag characters, letters that are
  drawn as blanks and variation selectors that change nothing count as such now. A tile with one stops until its text is edited. The flags made of tag characters
  (England, Scotland, Wales) are refused with them.

### Fixed

- One setting of a special icon, one place of a shortcut or one window key that is a number, a tick or something else in
  the layout file no longer makes the whole layout unreadable: a number or a tick is taken as its text, anything else is
  left out, and the rest is read. The same holds for a settings copy from sync and for an import.
- Two settings of one special icon whose names differ only in capitals no longer keep the bar from starting: the later
  one counts.
- An item of the layout file that cannot be read (a number where a name should be, half a character) no longer makes the
  whole layout unreadable, or ends the program at the next save: it is a placeholder on the bar, can be moved or removed,
  and stays in the file as it is. A group that cannot be read keeps its items inside it.
- When the layout file cannot be read at the start, the bar comes up from the newest other copy there is, or empty, and says
  which it is. That bar no longer goes up over the synced copy by itself, and the background picture is no longer deleted,
  until you say that the bar is right: in the question at the start (asked again at the next one), by restoring an earlier
  layout, or by loading or saving a copy in the Sync window.
- No save after such a start can cost you a layout any more: every copy found is under *Restore an earlier layout…*, with a
  line that says which it was, and every file that cannot be read is put aside and named in the message. The backup is not
  renewed until you have answered.
- A layout file that another program holds at the start is tried again for two seconds, then the bar asks: try again, start
  without the file, or close the program. Started without it, the file is left as it is and the bar is saved beside it.
  Before, the bar started from the older backup, which the next save put in the file's place.
- A data folder that cannot be reached at the start (a stick that is not in, a share that does not answer) is asked about in
  the same way. Before, it counted as a first start with an empty bar, which was saved over the good one once the folder was back.
- Moving the data to another folder while that question is open keeps it open there, and takes the bar that is on the screen.
- An import of the bar's data, or a move of it, that fails half way leaves the target folder as it was. Before, the folder
  could be left without a bar.
- A layout file that holds JSON but no layout (`{}`) is an unreadable file now. Before, it was an empty bar, which replaced
  the good backup and the synced copy.
- The Sync window shows an error again while the bar waits for that answer.
- A setting of the wrong kind in the layout file (a text where a number should be) no longer makes the whole layout
  unreadable: that setting has its default, a shortcut key none, and the log names it.

## [0.20.1] – unreleased

### Added

- A widget's name can be typed in its *Text look…*, under *Name*, for the clock, the monitors, the command tile and
  *This PC's name*: OK saves it with the two looks and Cancel leaves it. From the widget's own window it goes to that
  window's name box and is saved with that window's OK. Under *Time* / *Value* the text stays what the widget shows now.

### Fixed

- The name inside a clock's, a command tile's or *This PC's name*'s tile, and in the clock's notices, follows a rename at
  once; before, it stayed the old one until the bar started again.
- A tile whose program came back, and which a click had just started, could turn grey again when an older check of its
  target ended after the click. The newest check counts now.

## [0.20.0] – 2026-12-31

"Transfers": grey for a path that cannot be reached; a Send to PC icon goes directly while its PC is online; folders over
the direct connection; a small window of what goes and comes (plan 45); a refused file offered on the receiving bar
(plan 51); and *Drive mapping* (plan 52), also for programs run as administrator (plan 53).

### Added

- A small window at the lower right of the screen shows the files and folders going to or coming from your other PCs
  directly, at once when one begins (one that ends at once is seen for 3 seconds): its name, the PC, how far (a line over a faint track; one that stopped shows
  the track alone), and the speed measured so far with the time left at it. Each row has ✕ to stop that one; the window's own ✕ hides it while they go on. It never takes the focus. It
  can be turned off under the receive folder in Settings ▸ Send to PC / Sync (on by default, this PC's own).

- A folder dropped on a Computer icon, or on a Send to PC icon whose PC is online, goes over the direct connection as
  one folder with its subfolders (files only; links and junctions inside are not followed, and the notice says how
  many were left out; OneDrive's files and folders are sent as what they are). Up to 5,000 files, 16 levels and
  20 GB; the other PC needs 0.20.0 or later. It arrives whole or not at all, with one notice naming the folder and its
  file count. A folder with only links inside is not sent, and an empty one is sent with a notice that says it was
  empty. While the PC is not online a folder waits for that, and the notice says so.

- A Send to PC icon sends dropped or pasted files over the direct connection while its PC is online, else through the
  sync place as before; the notice says which way. It has the Computer icon's green dot and its tooltip's *Online* /
  *Offline* line and sending progress. All this only while this PC's direct connection is on and that PC has a card
  in Neighbors; otherwise the icon works as in 0.19.0.

- A shortcut or folder stack on a network, removable or optical drive, or on a share (`\\server\share\…`), is grey
  when its drive or share does not answer within 2 s (*… cannot be reached now.*), or when it answers and the target
  is not there. The drive or share is looked at off the bar's thread, one look at a time, at most once a minute, 5 s
  after the network changed, and at a click; a look that hangs holds nothing up, and when it answers later that the
  drive or share is there (a disk waking from sleep), its tiles turn back at once. A click on such a tile asks again
  and starts it when the drive or share answers.

- The log tells every file and folder sent or received directly: when it started and ended, its bytes, how long it took
  and the mean rate; a folder's full path on the sending PC, its links left out, and each of its files (past 50 files
  at Debug, with a line every 100). Each line names the other PC, so *Connection log…* shows them. Files sent through
  the sync place have a line each too.

- When another PC's file or folder is refused because this PC does not receive files, the bar says so in a row above
  its icons, with the sender's name: a click there turns *Receive files from my other PCs* on and says to send again
  from the other PC; ✕ takes it away. At most once for each PC in ten minutes; nothing is turned on without the click,
  and nothing is offered without a sync place.

- A PC's card in Neighbors says whether it receives files now. One that does not has a *Not receiving* tag on the
  Neighbors map, and a line saying what to do on that PC in its Computer icon's tooltip and window and in a Send to PC
  icon's tooltip. Cards from 0.18.0 and 0.19.0 say nothing and show nothing; those versions read the new cards as
  before.

- Drive mapping, a special icon (plan 52): a window with this PC's own list of drive letters for local folders (virtual
  drives) and network paths, made by Windows' own calls and never synced. Drives are made when the program starts, with a
  notice when one fails; a server that was not reached then is tried again when the network changes. Passwords for network drives are remembered by the bar itself when asked to, protected for this
  Windows user on this PC, not in Windows' credential store. A click on a tile that is grey because its drive is not
  connected offers to connect it and then starts the tile. *Add* and *Save* only store an entry; *Connect* makes its drive. A
  remembered password that the server refuses is forgotten when you asked for the connection, and you are told; at the
  program's start it is kept.

- The mapped drives can also be made for programs run as administrator, which Windows gives drive letters of their own (plan 53). A box
  in the drive mapping window, off by default. Turning it on asks for an administrator's consent once, puts a small program in
  Program Files and registers a task in Task Scheduler; clearing it removes all of it. It needs an administrator's account.

### Changed

- When a file sent directly is refused because that PC does not receive files, the notice says to click the notice on
  that PC's bar or tick *Receive files from my other PCs* there and send again, without "give it a minute", which is
  the sync place's delay.

### Fixed

- A file received with the name of a folder already in the receive folder is saved as "name (2)" instead of failing at
  its last step.

- A shortcut on a drive letter this PC does not have (a stick that is not plugged in) says *Drive E: is not
  connected.* in its tooltip and at a click, instead of opening *Repair…* to rewrite a path that is not wrong.

- The transfers window and a folder stack take the dialogs' colours (light, dark, classic or High Contrast, as Windows
  has them) instead of the bar's theme, so a custom theme with light text on a pale background no longer makes them
  hard to read. The transfers window's progress line is in Windows' accent colour.

## [0.19.0] – 2026-12-10

"Direct": a direct connection between your PCs, *Online*, and sending to a Computer icon (plan 44); the connection's
story in the log, *Check connection* and *Retry now* (plan 47); the bar's size on every PC, and Settings that keeps a
copy loaded under it (plan 46); *This PC's name* (plan 48); and the Chinese word for the sync copies (plan 50).

### Added

- The program's second package, the WebRTC library SIPSorcery 10.0.21, for the direct connection between your PCs; only
  its data connection is used. Its licence and those of the eight packages it brings are in `THIRD-PARTY-NOTICES.md`,
  which goes into both zips next to the program and opens from *About* (*Third-party notices*).
- The connection is set up through the sync place: one offer and one answer, each a small file in
  `signal\<to id>\` (sync folder or Drive) that its addressee reads under strict rules and then deletes. The answering
  PC says it is there with a third small file, so a PC started after the other one's offer went unanswered connects
  within seconds instead of waiting for the next try.
- *Online*: two PCs with the direct connection on keep one connection while both run; each says hello first, a
  keep-alive goes every 20 s, and 60 s of silence close it. Off by default on each PC; a PC without a card in
  Neighbors is not connected to.
- Files dropped on a Computer icon go to that PC: directly while it is online, checked by their SHA-256 and taken by
  the same rules as through the sync place (receiving on, 2 GB at most, room on the disk, the receive folder, the mark
  of a downloaded file); else through the sync place while that PC takes files there; else the notice says it is not
  reachable now. The notice says which way. While files go directly, the icon's tooltip and window show how far, and
  the window can cancel.
- Settings ▸ Send to PC ▸ Neighbors: *Connect directly to my other PCs* (off unless turned on, this PC's alone, needs
  the share switch) and the *STUN server* it asks for this PC's address on the internet (empty: only PCs on the same
  network connect).
- What is seen of it: on the Neighbors map each PC's row says *Online* or *Offline* with a dot; a Computer icon whose
  PC is online has a green dot at its lower right and a line in its tooltip; the icon's window says which, and has
  *Send files…*.
- The connection's story in the log (category `Direct`): the settings it runs with, each try by its number, how long
  the sync place took to carry each message, the engine's steps with their seconds (gathering, the address pairs,
  connected on the same network or across the internet), why it went offline and after how long online, and the next
  try. Each line names the other PC by its name and the start of its id; an idle minute writes nothing.
- Settings ▸ Send to PC ▸ Neighbors: *Check connection* (the sync place, the cards, the STUN server and the
  connection, step by step in the log, with what to do about the first that failed), *Retry now*, and
  *Connection log…*, under the map and in a row's menu; a row's *Offline* tells the next try in its tooltip. A Computer
  icon's window has *Connection log…* for its PC.
- The bar's size is the same on every PC (`barSize`, synced): a resize by hand of the free bar is saved for all of them
  and uploaded once; each PC keeps where its bar is. A loaded copy's size is taken at once, fitted to a smaller screen
  without changing the setting; a docked or maximised bar takes it when it is free again. A bar Windows snapped keeps Windows' size, which is not saved.
- *This PC's name*, a special icon after the clock: the tile shows the name of the PC it is on (Settings ▸ Send to PC),
  so one synced bar tells which PC this is; every PC draws its own, and a rename shows at once. The name is fitted to
  the tile, on two lines when it is long; *Text look…* sets its font, size, colour and tile colour. A click opens
  Settings on the name; its menu has *Copy name*. Its tooltip has the name, the start of the PC's id, its addresses and
  how many PCs are online. A version before 0.19.0 shows it as a PC symbol that needs a newer version, and keeps it.

### Changed

- The small zip is about 8.4 MB instead of 1.6 MB: the connection's encryption library comes with it.
- In Chinese the sync copies are called 設定備份 (zh-Hant) and 设置备份 (zh-Hans) instead of 副本, in the Sync window, its
  questions and messages, and Settings' note after a copy was loaded. English keeps "copy".

### Fixed

- Settings' *Save* no longer puts the old settings back over a copy loaded while the window was open (and no longer
  uploads that mix): the window shows the loaded copy's settings, and only what was changed in it is saved. The item
  windows (Properties and the others) no longer bring an item's old content back over a loaded copy.

## [0.18.0] – 2026-12-05

"Neighbors": each PC's card in the sync place (plan 42). Nothing is sent to an address, no socket is opened, no package
is added.

### Added

- Each PC puts a small card in the sync place (`neighbors\<device id>.json` in the sync folder, or `neighbors` in the
  app's folder on Google Drive) with its name and its network addresses: from interfaces that are up, not loopback and
  not tunnels; IPv4 first without 169.254, IPv6 global and unique-local without link-local and temporary ones;
  interfaces with a gateway before virtual adapters; at most eight, read from Windows only. The card is written at start once sync is set up, when the place or the PC's name
  changes, and 5 s after the network's addresses change, and only when the name or the addresses differ. The other
  PCs' cards are read once a minute and, on a sync folder, 2 s after it says one changed. A card over 16 KB or one whose
  id is not its file name is passed over and logged once, and an address this PC would not give for itself is dropped; nothing of another PC's is
  deleted.
- Settings ▸ Send to PC / Sync ▸ *Neighbors*: *Show this PC and its network addresses to my other PCs*, on by default,
  this PC's own (`shareNeighbors` in `sync.json`, never synced). Turned off, this PC's card is deleted and not written
  again; it still sees the others.
- The Neighbors map above that switch: this PC at the left, a line to each other PC whose card is in the sync place,
  each a row with its name, its first address and when its card was updated (every address in its tooltip). Four rows
  in view, then it scrolls. ↻ reads the cards again. A row's menu copies its address or removes the PC from Neighbors
  (asked first; it comes back when the program runs on it again). Before sync is set up, a hint and the Sync button.
- The Computer icon, added from a row's menu on the Neighbors map (*Add to the bar as a Computer icon*): one of your
  other PCs on the bar, with the PC glyph, its name and its addresses in the tooltip, and a click that shows them with a
  Copy button. It follows the PC's card (a new name, its caption too unless you renamed the icon, new addresses) and is
  drawn faded once the PC is no longer in Neighbors. Files dropped on it are refused for now with a notice; use a Send to PC icon.

## [0.17.1] – 2026-12-04

### Changed

- The Settings tab *Send to PC* is called *Send to PC / Sync* (傳送到電腦/同步, 发送到电脑/同步).
- A shortcut missing on this PC is drawn grey: its picture in grey at half strength, a text icon in the hint colour, its
  name fainter, the "?" at full strength (in High Contrast, grey text without fading). The bar looks again for every tile
  of a layout that arrives, when it is activated or comes out of auto-hide (at most once a minute), after a repair or an
  edit, and when a drive comes or goes. A folder stack whose folder is not on this PC is marked the same way; a click
  says so, its tooltip says only that it is not found on this PC, and it has no *Repair…*.
- The sync window's list of copies shows four copies, not two and a half, and its *Name* column takes the width the
  other two leave, so no horizontal scroll bar lies over the last row when the vertical one comes.

### Fixed

- The log viewer's rows have the Windows 11 look's own row again, under the colours of their levels.
- In the voice window's *Which one?*, a screen reader reads each choice by its name and what it is, not by the program's
  internal name for it.

## [0.17.0] – 2026-12-04

"On the taskbar": the owner's requests after 0.16.1.

Upgrading: The bar now has a taskbar button and an Alt+Tab entry; to keep it off both as before, tick 不在工作列與 Alt+Tab
中顯示工具列 in 設定 → 視窗. 0.17.0 reads and writes the same layout format as 0.16.1 (version 1): the new setting is written
only when it is ticked, and a version before 0.17.0 keeps it untouched without using it, so there the bar has no button,
as before.

### Added

- *Keep the bar off the taskbar and out of Alt+Tab* under Settings ▸ Window, right under *Always on top*, for the bar as
  it was before 0.17.0; the tray icon and the show/hide hotkey still bring it up. It applies when Settings is saved,
  both ways, without a restart, and syncs with the other settings.
- *Microphone* under Settings ▸ Voice: which recording device voice launch listens with, Windows' default (as before)
  or any recording device of this PC by the name Windows gives it. The list is read when the tab is shown and again
  when the box opens, so a headset plugged in meanwhile is there. It is this PC's setting, like the voice hotkey and
  language, and is not synced. While the chosen device is not connected, voice launch listens with Windows' default and
  says so in Settings and in the voice window, which now also names the microphone it listens with. When the chosen one
  cannot be used, the voice window says why in the program's language: Windows' privacy switch for desktop apps,
  another program using it on its own, a microphone that is gone or does not answer. The device is opened only while
  the bar listens, as before.
- *Voice phrases* under Settings ▸ Voice: *Edit names and phrases…* opens the names table over Settings, at the first
  row's *Also say (voice)* cell. The table's *Save* applies at once and its *Cancel* changes nothing; Settings' own *Save*
  or *Cancel* afterwards keeps what the table saved. Voice launch uses the new phrases at its next listening.

### Changed

- The bar has a taskbar button and an Alt+Tab entry, like any program's window. A click on the button brings the bar
  to the front, a click while it is in front minimises it, and the next restores it; the show/hide hotkey, the tray
  icon and a second start bring a minimised bar back too. A floating bar with *Lock grid* on keeps a minimise box for
  this, and still cannot be resized. A bar docked to a screen edge is not minimised: its button only brings it forward.
- An auto-hidden bar comes out whenever it is activated: from its taskbar button, and when a dialog of its own closes.
- Sync across PCs: the copy this device is linked to is marked *Linked* in the list of copies, at the right of its name,
  so it is found without reading the line under the buttons. The mark moves at once with a save, an overwrite, a load
  and an unlink, and shows the copy the uploads go to (a sync program's conflict copy of it is not marked). A screen
  reader reads each row by its copy's name, with ", linked" on that one, rather than as the copy's internal record.

### Fixed

- Run as administrator (for example started from an elevated terminal), the tray icon works: a click on it or its menu
  did nothing, and it did not come back after Explorer restarted. A docked bar gets the shell's notifications then too.
  Files still cannot be dropped on the bar from Explorer while it runs as administrator (Windows does not allow it), and
  programs started from it run as administrator; the log says both at start.

## [0.16.1] – 2026-11-27

The owner's requests after 0.16.0.

Upgrading: 0.16.1 reads and writes the same layout format as 0.16.0 (version 1) and stores nothing new, so PCs on
either share a settings copy as before.

### Changed

- *Lock grid* also keeps the bar's size. While it is on, no edge or corner of the bar can be dragged and none shows a
  resize cursor: a press there moves the bar, as a press on its empty part does; a docked bar's inner edge is fixed too.
  The bar's system menu has *Size*, *Maximize* and *Minimize* greyed, and Windows snaps it to no half or whole screen.
  Moving it, docking it, ▸ and the bar's own changes of size (icon size, spacing, text size, names shown) work as
  before, and so does every edge once the lock is off. The lock's menu items have a tooltip that says so, and the
  notice at the first refused drag says it too.
- A press on the bar's bare background (its frame line and the margins around the icons, the grip and the buttons) moves
  the bar, as a press on the empty part of the grid already did.
- *Sync across PCs* shows only what belongs to the place chosen for the copies. With Google Drive, the Google account's
  group follows the choice and the folder's note is gone. With a folder, the Google account appears only when something
  needs it (an account already connected, a sign-in under way, or a Google Drive Buckets icon on the bar), and then as
  the window's last line, closed, with the account's state at its right; open it for the same group as before. It opens
  by itself while a sign-in runs and when one fails. Nothing typed in it is lost by switching, and the folder picker
  opens at the folder used before Google Drive was chosen in between. The first choice now reads *Google Drive (needs a
  Google sign-in)*.

## [0.16.0] – 2026-11-24

"Where the pointer is": the owner's requests after 0.15.0.

Upgrading: 0.16.0 reads and writes the same layout format as 0.15.0 (version 1), so PCs on either can share a settings
copy. A version before 0.16.0 keeps the window's position at the pointer and a widget's name look untouched when it loads,
saves and syncs them, without using them: there the window at the pointer opens where it did before and the name is drawn
as before. 0.15.0 keeps them also when a widget is changed in its own window or in *Text look…*.

### Added

- *Window position at the pointer* under Settings ▸ Keys: which point of the window at the pointer goes under the
  pointer, for both the show-at-pointer key and the key held to show it. Click or drag in the small picture of the
  window (it snaps to the nine dots: corners, edges' middles and centre), use the arrow keys, or type the point in
  percent across and down. The window still stays inside the screen's work area, and when a group opens in it the
  point stays where it was. *Reset to default* goes back to the placement before: centred, the top edge just above the
  pointer. It syncs with the other settings.
- A widget's name has a *Text look…* of its own: the clock, the monitors and the command tile have a second part,
  *Name*, beside *Time* or *Value* in that window, with the same font, size, bold, colour, plate and up or down. The
  name under the tile takes it, made smaller to fit its cell rather than wider; the caption inside the tile takes its
  font, colour and bold. Both parts are kept while you switch between them and saved together on OK. It syncs with the
  widget.

### Changed

- The window shown while the *Show at pointer while held* combination is held has no search box. It is shorter by the
  box's row, its icons (or an open group's header with the way back) sit directly at the top, and the icon area has
  the keyboard focus: an arrow key steps into the icons and Enter opens the one that has the focus; typing starts no
  search. A search left from the bar is cleared when it shows. The window the show-at-pointer key opens keeps its box.
- Settings ▸ Appearance shows the custom theme's settings (background colour, hover and focus colours, background
  picture and their strengths) only while *Custom* is the theme, as one block titled *Custom theme* right under the
  theme box; with another theme the tab is shorter. Choosing *Custom* brings the block into view. What is in it is kept
  while another theme is chosen. Before, the rows were always there, greyed for the other themes.

## [0.15.0] – 2026-11-22

"Locked and at hand": the owner's requests after 0.14.0.

Upgrading: 0.15.0 reads and writes the same layout format as 0.14.0 (version 1), so PCs on either can share a settings
copy. A version before 0.15.0 keeps what is new when it loads and saves, without using it (the lock, the key held to
show the bar, the custom theme's hover and focus colours and its picture, a caption's or a widget's look, a text icon
moved up or down); a text icon changed there in its text icon window loses its up or down. Two things to know:

- Icon sizes: a version before 0.15.0 shows a size it does not list as the nearest of its five (16, 24, 32, 48 and
  64 px; 72 as 64, 40 as 32) and writes that back at its next save, which then syncs. Update every PC that shares a
  copy before choosing one of the new sizes.
- The background picture: the file itself now travels with sync, beside the copies as `background-<name>` in the sync
  folder or the program's Google Drive folder (Google Drive asks for no new permission). A PC shows the theme's colour
  until the picture is there, and keeps a received picture only after checking it; a picture over 20 MB stays on its
  PC. A version before 0.15.0 leaves the file alone and shows the theme's colour.

### Added

- A colour picker for the custom theme's colour, under Settings ▸ Appearance: a saturation and brightness square, a
  hue strip, the colour code and its red, green and blue, the old and new colour side by side, and the swatches. The
  theme's preview follows it while it is open. The text icon window's colour and tile colour have it too.
- The custom theme can have a background picture, from a file or a web address, drawn over its colour in the bar and
  the window at the pointer with a strength of your choice. *Adjust position…* chooses the part the bar shows and how
  far it is zoomed, with a preview of the bar. The program stores its own copy of the picture; the text is chosen to
  read over it. The picture travels to your other PCs with sync, through Google Drive or a folder; a PC shows the colour
  until it is there, and keeps a received picture only after checking it.
- The custom theme can have its own hover colour, with its strength, and its own keyboard focus border colour, each
  automatic (derived from the background, as before) until unticked. They show under the pointer, on focus, on the
  selected match and on the drop marker, in the bar, its groups and the window at the pointer. The theme's preview in
  Settings shows both, and a focus colour too close to the background is warned about.
- *Lock grid* in the menu of the bar's empty area and in its ▸ menu: while it is ticked nothing on the grid moves by
  dragging (icons, groups, special icons, separators), in the bar, its groups and the window at the pointer. Files
  dropped from elsewhere are still added or opened, and the bar itself still moves. The first drag it stops says how
  to unlock it. It syncs with the other settings.
- A row line's caption and a widget's own text (the clock, the monitors, the command tile) have a look of their own:
  font, size, bold, colour, a plate and up or down, set in the text icon window, which shows only what each needs. A
  widget's is under *Text look…* in its menu and its own window; warning and alarm colours still win over a chosen one.
- A text or symbol icon can be moved up or down a little: *Up or down* in the text icon window, −20 % to +20 % of the
  tile with *Reset*, alone on a tile and over the picture in every position.
- *Show at pointer while held* under Settings ▸ Keys: while that combination is held, the bar shows at the mouse
  pointer, and letting go of any of its keys hides it. While it is held a click there is a plain click, whatever
  modifiers the combination has; a menu or a drag open at the moment you let go keeps the window until it ends. It
  syncs with the other settings.

### Changed

- Sharper text: every window, menu and tooltip lays small text out on whole pixels, with ClearType on an opaque
  background. The bar and the window at the pointer did already; the dialogs, menus and tooltips did not. Large text
  (20 px and up, such as big text icons and gauges at large icon sizes) and dialogs at a text size other than 100 % keep
  the smoother layout, and a see-through bar keeps its grey smoothing.
- More icon sizes under Settings ▸ Appearance: 16, 20, 24, 28, 32, 40, 48, 56, 64, 72, 80, 96 and 128 px, and the box
  takes any whole number from 16 to 256 typed into it. Icons are taken from their source at the first usual size that
  covers the pixels they are drawn at on your screens, then scaled down, so large icons stay sharp.
- A tooltip of the bar goes away when the bar loses the focus to one of its dialogs or another program; before, one could
  stay in front of Settings for as long as the pointer rested where it was.
- The window the show-at-pointer key opens is the bar's twin. Its icons have the bar's room, so they fall into the same
  rows and columns, with the same row lines and lines at a row's start, and scroll where the bar's do; the search box
  is above them, and a group's header under the box while a group is open. Its background is the bar's: the colour,
  the background transparency, Mica or Acrylic, the border and the see-through look with its edges. It has no grip, ✕
  or ▸, and it is not resized or docked. On a smaller screen it keeps to the work area and its icons flow again. Before,
  it was a small opaque window of three to six columns and at most five rows.

## [0.14.0] – 2026-11-21

"Rows, looks and places": the owner's requests after 0.13.0.

### Added

- Two separators that start a new row. *Line, new row* ends its row where it is and lies across the bar, and the
  next item starts the row under it. It can carry a caption (*Text…* on its menu, `F2` or a double-click): the text
  sits at its left in the caption style and the line goes on to the right edge. *Line at row start* ends its row too,
  and stands upright at the start of the next one, with the items after it following it in that row. At a row's
  start neither makes an empty row. In a bar one icon wide both lie across the column as a line does. *Add
  separator ▸* and the separator's own menu offer them in the order *Line*, *Line at row start*, *Line, new row*,
  *Gap*, *Label…*. A label turned into a row line keeps its text, and so does the reverse; a double-click on a label
  edits its text too, as `F2` does. A drop just before either goes at the end of the row above, and the drop marker
  shows it there. Versions before 0.14.0 draw both as a line and keep them.
- Settings ▸ *Send to PC*, a tab for this PC alone: its name, *Receive files from my other PCs*, the folder received
  files go to, and how sync is set up (with the button to the Sync window). The folder is Downloads unless another is
  chosen; it must be a full name, not in the bar's data folder or the sync folder, and be there or be made and take a
  file. One that fails at Save is refused with the reason beside it; one that fails when files arrive (a stick pulled
  out) sends them to Downloads with one warning, and the setting stays. The notices name the folder.
- This PC's name is the one name everywhere: the Send to PC lists and captions on the other PCs, the notices for the
  files it sent (a PC that only sends leaves a card with its name beside them), the copies it saved, and the log. A
  renamed PC is renamed on the others' Send to PC icons, and their captions follow unless typed by hand. Two PCs with
  one name are told apart in the list by the start of their ids: NOTEBOOK (3fa9).
- A text or symbol icon can keep the item's picture and be drawn over it, in the middle or a corner (*Keep the icon
  picture; draw the text on top* in *Text or symbol icon…*). Without a tile colour the text has a thin outline; with one,
  the colour is a small plate behind the text. Versions before 0.14.0 draw the text tile alone.
- The program's own icon set: the program in Explorer, on the taskbar, in Alt+Tab and on every window shows it, the tray
  takes the frame drawn for its size, and Explorer's *Send to* entry shows the icon with a plus (an entry made by an
  older version gets it at the next start). The README starts with its header picture.
- Dialogs and menus can have their own font and text size. Settings ▸ Appearance has two groups under the Chinese text
  row: *Bar text* (the font and size of the bar's names, as before) and *Dialog and menu text* (Settings, Properties and
  the other windows, the menus and the tooltips), each with a sample. The dialogs' font and size start as *Same as the
  bar*, so nothing changes until they are chosen; *Windows default* keeps them in Windows' font whatever the bar has.
  Both sync. Versions before 0.14.0 draw everything with the bar's and keep the dialogs' choice.

### Changed

- *Transparency* is now *Background transparency* and fades only the bar's background, with a solid colour as with
  Mica or Acrylic: icons, names, captions, lines, gauges, tiles and the notice row stay solid, on the bar and in a
  group's popup. Before, without a backdrop, the whole bar faded with it. The bar stays an ordinary window, so a click
  on its background still reaches it. While the background is see-through, text is smoothed in grey instead of with
  ClearType, and names, captions, the empty bar's line, the Voice and Send to PC glyphs (and any text or symbol icon in
  the theme's colour without a tile colour), a gauge's text and the clock's grey time have a thin edge in the
  contrasting tone, so they can be read over a light desktop too. The separators' lines are drawn in the text colour
  with that edge then, and the grip, ✕ and ▸ have it as well. Under Windows High Contrast the background stays opaque. The value is stored and synced as before.
- The data location has a Settings tab of its own, *Portable*, the last; *General* keeps the language. Nothing in the
  block changed, and the notice that sends you there names the new tab.
- *Background transparency* sits under *Bar background* on the Appearance tab, with the other background settings.

## [0.13.0] – 2026-11-21

"Where it lives, how it reads": the owner's requests after 0.12.2.

### Added

- `portable.txt` now says where the data is: its first line names the folder (`.` or nothing for the program's
  folder, as before; `data` or `..\DIG-data` from the program's folder; `\DIG-data` on the program's drive; a full
  name; environment variables and `%APPDRIVE%` work). The folder is made when missing; one that cannot be used
  leaves the data in `%LocalAppData%`, and the notice at start names it. A note written in the file before (any text
  meant the program's folder) does not empty the bar: while the folder it names has no bar and the program's folder
  has one, the program's folder stays in use, and the start says so once.
- Settings ▸ General ▸ *Data location*: this PC's folder or a portable folder, with *Browse…*, where the data is now
  and *Open folder*. Save checks the folder, asks once whether to copy the bar's data there (and says that sync is
  set up again there, and commands approved again), writes or removes `portable.txt`, and offers to restart; the bar
  keeps its folder until then.
- Settings ▸ Appearance: *Font* (Windows' own, or any font on the PC) and *Text size* (90 to 150 %), with a sample.
  The font comes first in every window, menu and tooltip, the Chinese font after it; the size scales dialogs whole
  and the names on the bar, whose cells widen with them, while icons keep their size. Both sync with the other appearance settings; a PC without
  the font uses Windows' own.
- A portable copy that starts without a bar of its own, on a PC whose `%LocalAppData%` has one, asks once whether to
  use it (*Import* or *Start empty*); Settings ▸ General has *Import this PC's data…* too. The bar, its workspaces,
  its usage counts, and the icons from the web and recordings it uses are copied; approvals, the Google sign-in, sync
  settings, logs and history are not, and a file already there is kept as `….before-import-<date>`.

### Changed

- Hints under a field, and the other lines in dialogs that explain something, are in the dialog's text colour
  instead of grey, in the classic and the Windows 11 look, light or dark: Send to PC's status line, a command
  tile's interval and approval lines, the approval window's line about scrolling, a monitor design's description,
  the voice window's details. A hint is still told apart by its place under what it explains; one in a disabled
  row is still faded with it, and warnings and errors keep their colours.
- *Send to PC* can be added before Sync across PCs is set up (adding it added nothing). It goes on the bar without a
  PC, and a notice, whose click opens the Sync window, says to set up sync and then choose the PC in its properties.
  Nothing is announced and this PC does not receive until then; once sync is set up, the properties start with
  *This PC also receives files* ticked, as for a new icon. An icon without a PC that came from another PC still starts
  with the box empty.

### Fixed

- An icon that came out smaller than the others now fills its place, at every bar size. Windows answers for a program
  with no image as large as the bar asks for (PCMan) with its small icon in the middle of a larger picture, inside a
  thin frame; the bar knows that frame by its shape, and takes the program's own icon at the bar's size instead (for
  a shortcut, the icon it names or its target's), or, for a file without icons of its own, cuts the drawn part out and
  scales it. Without such a frame, only an icon on less than 70 % of its picture counts. An icon that fills its
  picture, or is small by design in a corner or with margins of less than 30 %, is drawn as before, pixel for pixel.
  The names table, Properties' preview and folder stacks show the same.

## [0.12.2] – 2026-11-20

What the release check of 0.12.1 found (review 29).

### Fixed

- Usage counts: a save that failed in a way other than a file held for a moment left the counts unwritten until the
  next use; they are written at the next save, and the failure is a warning in the log.
- Usage counts: a click that minimised a program's window, which was in front, counted as a use; only a start or a
  window brought forward counts.
- Sync window: the Google account's heading was cut at the window's edge in Chinese; it is short now, and what the
  account is for is a line under it that wraps. A problem was said twice at the bottom (the status line, then
  "Startup check failed:" with the same sentence); it is said once, in the fuller line.
- The Chinese font: a damaged copy beside the program hid a good one installed for your account, so Settings said the
  PC had no font; the next place is looked at. A file of that name that holds no font is said once in the log, not at
  each start and each opening of Settings.

## [0.12.1] – 2026-11-19

What the review of 0.12.0 found after the release (review 28). The notes of 0.12.0 below are corrected where they
said more, or other, than 0.12.0 does.

### Changed

- A sync problem's notice (an upload that failed or has to wait, a newer copy not loaded, the check at start) opens
  the Sync window when clicked; it opened the log.

### Fixed

- The Text icon window is called *Text or symbol icon*, like the button that opens it, and its hint on the tile
  colour says the text is white or near-black (it said the symbol, white or black).
- Chinese wording: 工具列 / 工具栏 in the Settings line about the Chinese font, and 电脑 in a placeholder rule
  (Simplified Chinese).
- English texts that were cut: *Edit names* opens 1,230 wide and shows *Kind* ("Memory usage") and *Colour tag*
  whole; the three buttons of Properties' Icon row wrap beside the preview; the *Install* button of Settings'
  *Chinese text* row goes under the list when the row is too narrow for both.
- *Edit names* shows every date in Windows' regional format: *Modified* followed the interface language, so an
  English bar on a zh-TW Windows showed two formats side by side.
- The Chinese font's install:
  - a font file of that name already there but held open or unreadable left the Settings row on "Downloading…
    0.0 / 20.3 MB" with a Cancel that did nothing; it is said as a failure now;
  - a file of that name that holds no font (empty, damaged) counted as the font found, so Settings showed it chosen
    and no *Install* button while Windows' font was drawn;
  - after an install, Cancel in Settings kept Windows' font until the next start; the bar takes the font at once;
  - a font of that name already listed for another file is no longer written over: nothing is installed, and the
    row says why;
  - the logs and an approval's details box (Consolas) draw Chinese with the font too.
- Usage counts:
  - signing out or shutting down Windows while the bar was in the tray lost the uses of the last seconds and a
    write that waited, and a layout upload that was still pending; they are written first now;
  - a `usage.json` that was not the JSON this app writes (empty, NUL bytes after a power cut, one bad value) meant
    no counts written again; it is kept as `usage.json.corrupt-<date>` and this PC counts anew, and a bad value in
    another PC's block harms nothing;
  - the clock set back (or by more than 49 days) could stop the writes for the session;
  - entries and properties this version does not read are written back as they were; the file is never written
    over 1 MB; two copies on one portable folder no longer write over each other's block.

## [0.12.0] – 2026-11-18

"Find it, see it": notices that say what they are and lead somewhere, a Parameters hint you can read, symbol icons,
and how often each shortcut is used.

### Added

- **Symbol icons**: *Text or symbol icon…* in Properties has a *Symbol* side with 197 symbols of Windows' own icon
  font (Segoe Fluent Icons, or Segoe MDL2 Assets on Windows 10) in nine groups, with a search by their English
  names (Down chooses the first one found; Enter takes it when it is the only one). A symbol is scaled to its tile,
  so it grows with the icon size, and stands on the bar without a frame. A symbol the PC's fonts lack (an old
  Windows 10) is drawn as the placeholder icon.
- **Tile colour** for text and symbol icons: one of the Appearance swatches, any `#RRGGBB`, or none; without a text
  colour of its own the text is white or near-black, whichever has the higher contrast with it.
- **Usage in *Edit names***: how often each shortcut was used on this PC and when last, in two columns that sort,
  and *Not used in 90 days* in *Show*. Counted only on this PC, in `usage.json`, which is never synced.
- **Chinese text in Taipei Sans TC Light** (台北黑體, SIL Open Font License 1.1) when the PC has it: Latin letters,
  digits and sizes stay as they were. Settings ▸ Appearance ▸ *Chinese text* chooses it or the Windows font. On a PC
  without it, a button asks first, then downloads the one font file, `TaipeiSansTCBeta-Light.ttf` (20.3 MB), from
  a mirror of the font on GitHub (`vp-tw/taipei-sans-tc`; the author publishes it on its own site), checks its
  SHA-256, and installs it for your Windows account only. The font is not part of the download of the app. In text the app draws bold, the Latin stays bold and the Chinese is Light,
  the one weight installed.

### Changed

- Notices: a notice that reports no problem (a file received, a timer's phase, files sent, a health light up
  again) shows the information icon instead of the warning icon, and is not shown while Windows holds
  notifications back (quiet time; it is in the log); a warning shows at once as before. A click on a notice goes
  where it is about: a received file is selected in its folder; a problem of a bucket icon, of Send to PC without
  a sync folder or of files that wait for disk space opens the Sync window; a timer's phase shows the bar; another
  failure opens the log; a notice of something that went well, with nothing to show, leads nowhere (in 0.11.0
  every balloon opened the log). Only the last notice shown answers a click, once. A notice too long for the
  balloon is cut after a whole line when one ends in its last 80 characters, else at the limit, with "…". Files
  received from one PC in one look make one notice that lists them, not one notice each; files that wait for disk
  space make one warning per PC, with how many more wait, after the notice of the files received.
- *Edit names* opens 1,160 wide (or as wide as the work area, less 16) and can then be sized and maximised freely.
  Its columns start narrower, to make room for the two of usage; each keeps a width it can be read at, and a
  narrow window scrolls sideways instead of squeezing one.
- Properties: the hint under *Parameters* is one sentence on what the placeholders do; the rules for placeholder
  values are behind *More*, as a list, and open by themselves while the parameters are refused.
- Send to PC shows a one-colour Send symbol instead of the outbox emoji, and Voice the Microphone symbol (a new
  Voice icon had the microphone emoji, and one without a picture showed the placeholder); both grow with the icon
  size. Icons that still have the emoji of 0.11.0 are drawn with the
  symbol; their layout is not changed.
- With labels shown, a number tile shows the number alone: the label under it names the tile, which the caption
  inside it said a second time.

### Fixed

- A screen reader read the details box of a health check's approval as the command tile's question; it now reads
  the health check's own.

## [0.11.0] – 2026-11-18

What 0.10.0 left out (a volume tile, dropping a file onto a program inside a folder stack, sending files through
Google Drive, voice launch), and the fixes the review of 0.10.0 placed after the release.
0.10.1 was not released on its own: its fixes are the "Fixed" list below.

### Added

- **Voice launch**: hold the voice hotkey (Settings) and say the name of an icon or a workspace to start it;
  letting the hotkey go ends the listening (a short tap listens until a name was said). A click on a *Voice*
  icon or `DesktopIconGrid.exe --voice` listens too; "Show bar" and "Hide bar" work too. The bar listens for
  one name each time, never all the time, on this PC only (Windows' own speech recogniser, no online service),
  and only for the names on the bar. A name heard clearly starts; one heard less clearly is offered with the
  other candidates; anything less starts nothing. *Edit names* has a new column, *Also say*, for other phrases
  (several separated by `;`): a Chinese recogniser hears English product names badly, and the reverse.
  *Voice language* in Settings picks among the recognisers the PC has (Windows adds one with a language's speech
  pack) and follows the bar's language by default. Voice launch uses Microsoft's `System.Speech`, the app's first
  package.
- **Volume** tile: shows the speakers' volume; the mouse wheel over it turns the volume up and down in steps
  of 2, a click mutes or unmutes (red while muted). A touchpad turns it by whole notches, and a scroll of the
  bar that brings the tile under the pointer goes on scrolling the bar.
- Folder stacks: drop a file onto a program or shortcut inside a stack to open the file with it (not onto a
  shortcut to a folder).
- Send to PC through Google Drive: PCs signed in to the same Google account (Sync across PCs) can send each
  other files without a sync folder. The rules are the same: receiving is off until you tick *This PC also
  receives files* in a Send to PC icon on that PC or tick *Receive files from my other PCs*; files land in
  Downloads, marked as downloaded. A look that fails waits 1, 2, 5, then 15 minutes before the next.

### Changed

- Send to PC: the properties open at once and look for your other PCs in the background, with ↻ to look again,
  instead of freezing the bar for up to 20 seconds. Whether this PC receives is the box *This PC also receives
  files*, ticked for a new icon: an icon that came with a synced bar turns receiving on only when you tick it. A PC
  tells the others its name only while it receives, and takes it back when receiving is turned off, so nothing is
  sent to a PC that does not take it; files already waiting for it stay. The icon shows an outbox tray.
- Settings has tabs: Appearance, Window, Keys, Voice and General. A tab with something to fix is marked, and the
  line beside Save says which one. (The voice settings were drawn on top of the keys of the bar's window.)

### Fixed

- The network, disk and microphone tiles read their values off the UI thread, so a slow adapter list, a sleeping
  network drive or an odd audio driver no longer makes the bar stutter every two seconds. A click on the
  microphone tile mutes off the UI thread too; when Windows' audio does not answer within 10 seconds the tile
  says it cannot be reached until it answers, and a reading taken during a click no longer shows the old state
  again. The network tile's rate is measured between its readings, not between screen updates.
- Send to PC: receiving stops before the Downloads drive runs low (it keeps 1 GB free) and takes at most 4 GB
  per look; the tooltip and the "sent" notice show the other PC's current name, not one stored with the icon.
  A file that has to wait for disk space is announced once, with its size, the free space and what to do; the
  reasons a file was not sent (the other PC is not receiving, a folder, over 2 GB) are said in your language.
- Send to PC: a received file that Explorer would read and follow just by showing the Downloads folder (an
  Internet shortcut `.url`, a `.lnk`, `.scf`, `.library-ms` and the like) arrives with `.received` added to
  its name, so it is only shown. Remove the ending to use it.
- A folder stack on a network share or mapped drive no longer freezes the bar while the share wakes up, and a
  folder that cannot be read says so instead of "This folder is empty".
- A clock tile on "this PC's time" follows a change of Windows' time zone without a restart, as does one whose
  zone this PC does not know.
- Workspaces: a window's place and its maximised state are set in one step, so a window maximised on one
  monitor moves to the monitor it was remembered on; a window remembered on a monitor that is gone is put on
  one that is there; a member that is closed when positions are remembered keeps the place it had.
- A folder stack does not refresh while the pointer is over it, so a finished download no longer moves the
  rows under a click. A batch file opened from a stack starts in the stack's folder.
- A number tile's name under the number shows its start, cut with `…`, instead of its middle, and is left out
  below 48 px icons, where it was too small to read (the tooltip names the tile).
- Sync folder: a copy that says it was written to its own file is believed only when the file is named after the
  copy; a name is listed once, and a second copy of it under its file name, so the start-up check names it.
- A number tile shrinks a short value to fit instead of cutting it ("100%" and "523K" showed as "10…" and "52…", also
  in 0.10.0), and cuts a line of ten or more characters with "…" at full size.
- Screen readers name each icon of the bar by its name; they read "DesktopIconGrid.ViewModels.ItemViewModel" for
  every one.
- The voice window's choices are all as wide as the window, not each as wide as its own text.
- app.log: a notice that reports no failure (a file received, a timer's phase, window positions remembered, a check
  that is up again) is written as information, not as a warning.
- Smaller: the microphone tile shows `ON` instead of repeating `MIC`; a battery whose state Windows does not
  report shows its charge without claiming it is plugged in; a clock tile's time zone that this PC does not
  know, or knows without listing it (an IANA id such as `Asia/Tokyo`), is kept when its properties are saved here; a click on a *Send to PC* icon gives a hint, not an error.
- Placeholders with `scp`: a filled value (`{clipboard}`, `{ask:…}`, a dropped file) that stands where a local
  path is expected is refused when it holds a colon that would make scp read it as `host:path` or a `scp://`
  address on another computer (a drive letter's colon is fine). A placeholder in the host part of a `scp://` or
  `sftp://` address is checked as a host name.
- Sync folder: each copy now records which file it was written to, so a sync program's conflict copy is told
  from the original for certain, whatever numbers the file names carry. Copies saved by older versions are
  judged by their file names as before, and older versions read the new copies unchanged.
- Command line: more than 256 files sent at once (Explorer's *Send to* with a large selection) are taken, up to
  4096; `\\server\pipe\…` is not accepted as a share; `--launch` matches names the same way `--group` does;
  what is wrong with a command line is said in your language, also on the error stream, and a caller without a
  desktop (a scheduled task) is no longer left waiting on a message box. Commands that arrive while a dialog is
  open wait until it is closed, so a file added during *Restore an earlier layout* is not lost.
- Keys in the bar: Ctrl+N, Ctrl+G and Ctrl+, work again while the search box has the focus; Shift+Delete removes
  an icon again; a key in the settings file that cannot be read leaves the action on its default key; a key two
  actions share is shown in one menu only.
- A portable copy no longer adds itself to another PC's *Send to* menu. When Windows' machine id cannot be read,
  approvals of command tiles and health checks last until the program ends, since they could not be tied to the
  PC.
- Placeholders with scp: the check that keeps a filled value from turning a local path into `host:path` no longer
  replaces the check of the program that reads the line, so `wsl.exe scp {clipboard} host:/tmp/`, `cmd /c scp …` and
  `ssh host scp …` refuse what WSL, cmd.exe or the remote shell would act on again. A placeholder beside a host the
  shortcut writes (`{ask:User}@server2:/tmp/`, `scp://server2:{ask:Port}/x`) may only complete the name; an scp line
  that copies from this PC to this PC is checked as cmd.exe reads it.
- Command line: at most 200 commands wait while a dialog of the bar is open (more are refused, and the start that
  sent them ends with code 3); a start that waited more than 30 s is dropped, and of show, hide and toggle only the
  last counts. `\\server\pipe/…` is refused as `\\server\pipe\…` is; a broken language in the layout file no longer
  stops a start's error message; the pipe listens again after at most 10 s.
- Voice launch: the voice hotkey and language are kept on this PC and never travel with a synced, restored or
  imported bar; a portable copy keeps them for each PC it is used on. Phrases are compared without spaces too, so
  "Hide-bar" is "Hide bar". A phrase under *Also say* starts its item at once only when it was typed here or picked here once;
  one that came with the bar is offered first, marked as coming from another PC. A clearly heard name close to
  another one (Word and WordPad) is offered instead of started. The choice window says what each button starts, and
  starts nothing when the bar changed while it waited. "Starting …" is said only after something started; Cancel
  says nothing; a second press of the hotkey stops a listening.
- Workspaces: two members on one program (two documents, two servers) get a window each instead of both moving
  the same one; a member that was just started takes a window that opened for it, never the user's other window
  of that program; a splash screen is no longer resized in place of the main window. A window snapped to half the
  screen or into a snap layout is remembered where it is, not where it was before the snap; a window that cannot be
  resized is only moved; the second placement comes 2 seconds after each window's own, and leaves alone a window
  minimised or maximised meanwhile; a guess between two windows of one program is no longer made when remembering.
- The microphone and volume tiles tell "no device" apart from "Windows' audio could not be reached" (and log
  the reason once). The Sound Replayer reads `REC` over `SOUND` instead of `REC` twice. A folder stack lists
  files whose names start with a dot, as Explorer does, so its "N more" matches the folder.

## [0.10.0] – 2026-11-11

"Bigger moves": what 0.9.0 planned and did not have (more gauges, folder stacks, a microphone tile, a clock and
timer, paste to a bucket), then workspaces and sending a file to another PC.

Upgrading: 0.10.0 reads and writes the same layout format as 0.8.x and 0.9.0 (version 1). Older versions show
the new tiles as unknown items and keep, without using, a shortcut's stack and workspace settings; the Multi
Launch group works on every version. Window positions of workspaces and files sent between PCs are per PC
and are not part of a synced copy. Sending files needs 0.10.0 and the same sync folder on both PCs, and the
receiving PC must have a *Send to PC* icon added there or *Receive files from my other PCs* ticked: it is off
after an update.

Not in this release: sending files through Google Drive, voice launch, a volume tile, and dropping a file onto
a program inside a folder stack.

### Added

- Three more gauges in *Add special icon*: **Memory usage** (physical memory in use; click opens Task Manager),
  **Battery** (charge, with amber from 20 % and red from 10 % while on battery; click opens the battery
  settings) and **Network** (the download rate on the tile, down and up in the tooltip; click opens the
  network settings). All draw as ring, bar or number like the CPU and disk gauges.
- Paste to a Google Drive Bucket: with the bucket's icon focused, `Ctrl+V` (or *Paste* in its menu) uploads
  the files on the clipboard, or a copied picture as `Screenshot <date> <time>.png`, or copied text as a
  `.txt`. Text is shown and asked about first.
- Folder stacks: *Properties → Advanced → Open a folder as a stack* makes a click on a folder shortcut list the
  folder's contents by the pointer (by name or newest first, up to 100). A click opens an entry, a drag takes
  the file out, *Open folder* shows it in File Explorer, and the list follows changes in the folder.
- **Microphone** tile: a click mutes or unmutes the default microphone for every program; red while muted,
  and it follows mutes made elsewhere.
- Workspaces: named sets of shortcuts (*Workspaces ▸* in a shortcut's menu) that start together from the
  options or tray menu, or with `--workspace <name>`. *Remember window positions* records where each member's
  window is, and starting the workspace puts the windows back there on this PC.
- Send a file to another PC: a **Send to PC** icon (*Add special icon*) takes dropped or pasted files and
  sends them through the sync folder to the PC you chose; that PC puts them in its Downloads folder, marked
  as downloaded, and tells you. Needs a sync folder on both PCs; not through Google Drive yet. A PC receives
  only when a *Send to PC* icon was added on that PC itself or *Receive files from my other PCs* is ticked in
  its options menu; updating, or an icon arriving through sync, changes nothing by itself.
- Every gauge's tooltip ends with a line of its last 60 samples (`▁▂▃▅▇█`).
- **Clock** tile: the time on this PC or in another time zone. A click can start a countdown, or a Pomodoro
  (work, break, repeat, 25 and 5 minutes unless you set others), with a notification at the end of each
  phase; another click stops it.

### Changed

- *Launch Multi Launch group* no longer starts a member that already shows a window; it is now the built-in
  workspace and puts remembered windows back too. A member without a window is started as before.

## [0.9.0] – 2026-11-10

"The bar tells you things": what moved from 0.8.0 (the import dialog, layout history, a command line and
*Send to*), keys of the bar's window you can change, the command tile and a health light on a shortcut.
Folder stacks, more gauges, the microphone tile, the clock and timer and paste to a bucket move to the next
release.

Upgrading: 0.9.0 reads and writes the same layout format as 0.8.x (version 1), so PCs on either can share a
settings copy. A command tile shows as an unknown item on 0.8.x and a health check is kept but not shown
there. On each PC with 0.9.0, a command tile or health check that came from another PC stays paused until it
is approved on that PC (from a click on the tile, or *Approve health check…* in the icon's menu).

### Added

- *Import…* in the icon and empty-space menus: the taskbar's pinned shortcuts, the desktop's shortcuts and
  links, Windows Terminal profiles, WinSCP and PuTTY sessions, and the hosts of your SSH config, grouped by
  source, with what is on the bar already marked. Ticked items go after the clicked icon or at the end, or on
  the bar itself into a group per source. A name that could not stay one argument on the command line (a
  quote, a line break, a leading `-` or `/`, a `%`, a `;` for Windows Terminal) is left out.
- The keys of the bar's window can be changed in *Settings → Keys in the bar*: new shortcut, new group,
  Settings, find, undo remove, and remove and Properties for the focused icon. A key can be turned off, needs
  Ctrl, Alt or Win unless it is an F-key, Delete or Insert (a letter alone starts the search), and may not be one
  another action or a system-wide hotkey has. The menus show the keys as set.
- Layout history: before a save overwrites the layout, the bar as it was is kept in `history\`, at most once
  every ten minutes, the newest 20. *Restore an earlier layout…* (options and tray menus) brings one back,
  keeping the current bar in the history first, so a restore can be undone too. It stays on this PC.
- A command line: `--add <path>… [--group <name>]`, `--launch <name>`, `--show`, `--hide`, `--toggle`. A second
  start hands the commands to the running bar over a pipe only this Windows user can open. Anything that is not a
  full path or a known option is refused with a message, and nothing is done.
- *In Explorer's Send To menu* (options and tray menus): adds or removes a *Desktop Icon Grid* entry in Explorer's
  *Send to*, which adds the selected files and folders to the end of the bar.
- The command tile (*Add special icon ▸ Command tile*): runs a program on a timer or a click without a
  window and shows the first line of its output, or a number from it as a ring, bar or number; the exit
  code sets the colour. A tile runs only once its command is approved on this PC: saving its properties
  here approves it, and one that arrives through sync, a restore or an import stays paused until you
  approve it on that PC.
- A health light on a shortcut (*Properties → Advanced → Health check*): `ping host`, `tcp host:port` or a web
  address that must answer 2xx/3xx, every 30 s to 10 min; green, red or grey in the icon's top-left corner,
  with latency and the last change in the tooltip, the log, and an optional notification. A check that comes
  with the bar from another PC (sync, a restore, an import) contacts nothing until it is approved on this PC
  from the icon's menu; one typed or changed here is approved by saving.

## [0.8.1] – 2026-11-06

The fixes the review of 0.8.0 placed after the release: folder sync with conflict copies and storage
switches, portable mode and *Repair…* on more kinds of PC, the placeholder checks, and the smaller items.

Upgrading: 0.8.1 reads and writes the same layout format as 0.8.0 (version 1), so PCs on either can share a
settings copy. Update every PC all the same: 0.8.0 lacks the placeholder fixes listed under Security.

### Security

- ssh's destination, login name (`-l`) and jump host (`-J`) are now checked too: only what `user@host`,
  `[v6]:port` and an `ssh://` address need passes (letters, digits and `. - _ @ : [ ] /`, no `-` to start the
  name or one of its parts, right after `@`, `/`, `[` or `:`). OpenSSH before 9.6 could pass other characters in a host or user name on to a
  `ProxyCommand` (CVE-2023-51385), and a name that starts with `-` reaches ssh or the proxy program as an
  option.
- ssh's `-o` takes a line of its settings, with a space or `=` after the setting's name, and some settings run
  a program on this PC (`ProxyCommand calc`). A placeholder that starts `-o`'s value, or stands in the
  setting's name (quotes in the name are taken off, as ssh does), is therefore refused, and so is one after a
  setting that runs or loads something (`ProxyCommand`, `LocalCommand`, `PermitLocalCommand`,
  `KnownHostsCommand`, `PKCS11Provider`, `SmartcardDevice`, `SecurityKeyProvider`, `Include`, `XAuthLocation`,
  `Match`), an empty value included. So is the value of ssh's `-I` (a library to load) and `-F` (a config file).
  After another name written in the template, the value is checked as the command ssh sends
  (`-o ConnectTimeout={ask:Seconds}`), or as a host (`HostName`, `User`, `ProxyJump`). A placeholder among an
  option's letters (`-v{clipboard}`) is refused too: its value would add options. OpenSSH reads options after
  the host as well, unless `--` came first, and so does the check; a `--` in a prompt does not count. scp and
  sftp are read the same way, and their `-S` (a program run instead of ssh), sftp's `-D` and `-b` (a batch
  whose `!` lines run here) are refused. In a word written `host:path`, a placeholder before the colon is
  checked as a host, and one after it as the remote shell reads it, unless `-s` asks scp for SFTP (scp's old
  protocol, the default before OpenSSH 9.0, which Windows 10 has, hands the path to the remote shell); sftp's
  `-s` may be the command the server runs. A placeholder that makes up a whole operand is checked as a local
  path, not as a host: write `host:` in the template for the host to be checked.
- A value that held `{file}` got a dropped file's path put inside it, after the value had been checked: with
  `{clipboard}` for a batch file and `x{file}` on the clipboard, a file called `Invoice&calc&.pdf` reached
  cmd.exe with its `&` outside every quote. An answer that held `{clipboard}` got the clipboard the same way.
  All placeholders now go in with one pass over the template, and nothing put in is read again. Dropped files
  are judged where the template puts them, before a value with spaces can move the words they follow
  (`wsl -u {clipboard} cat {file}` with `root --exec`); `{files}` is judged as two `{file}`, its second path a
  word of its own (`scp {files} host:/dir/` takes local paths), and files added at the end are judged for
  quotes too. Older than 0.8.1.
- A placeholder inside quotes with other text (`"--in={file}"`, `git commit -m "WIP {clipboard}"`) had its
  value's own quotes end the template's, so the value stood outside every quote: a dropped `a&calc&.txt` ran
  calc through a batch file. A placeholder is now filled only where every program that reads the line sees it
  alike: the C runtime (the UCRT, for which `""` inside quotes is a quote character), CommandLineToArgvW
  (Chromium, Electron and Windows Terminal, for which that `""` ends the quotes), cmd.exe for a value it reads
  (a backslash does not escape a quote there), and WSL's shell, whose `'…'` quotes too. A placeholder whose
  value would touch a quote (`"https://www.bing.com/search?q="{clipboard}`, `{ask:A}{clipboard}`) counts as
  inside quotes. Such a placement is refused before anything starts, with a note under the parameters in
  *Properties*, which judges them as a launch does. A placeholder written alone in quotes (`"{file}"`) is fine,
  and so is one inside a quoted command for ssh's remote shell or PowerShell (`ssh host "tail -n 50
  {ask:File}"`, `powershell -Command "Get-Content {file}"`), which check a value as bare words anyway: it goes
  in as it is. A backslash written right before a placeholder (`%USERPROFILE%\{ask:File}`) is doubled, so the
  value's quote stays a quote. Older than 0.8.1.
- `cmd.exe /c {file}`: when the command after `/c`, `/k` or `/r` starts with a quote, cmd takes off its first
  and last quote, so a dropped `a&calc&.txt` lost its quotes and ran calc. The command now gets one more pair,
  as Windows gives a batch file's, and a pair written around the whole command (`/c ""…" "{file}""`) keeps
  working. cmd's switches written together (`/d/c`, `/V:ON/C`) are read as cmd reads them, and a value before
  the command switch is refused, since cmd looks for its switches in it. Older than 0.8.1.
- Windows Terminal, conhost, Windows' sudo and gsudo hand their arguments on quoted only when they hold a
  space, and escape nothing. After them, a placeholder that cmd.exe or WSL's shell reads is refused
  (`wt cmd /c type {file}`, a batch file one of them starts, anything gsudo starts, which it hands to cmd.exe
  unless it is a program). Elsewhere a value with a quote or a tab, or a backslash at the end of one with a
  space, is refused, since it would split into other arguments (`wt git clone {clipboard}` with
  `x" --upload-pack=calc "y`), and what only the next program reads keeps working (`wt -d {file}` with
  `C:\Program Files (x86)`). A batch file that a relay (`wt`, conhost, runas, sudo, gsudo) starts, named so or
  found on PATH, is read as cmd.exe reads it. The PATH lookup skips shares and slow drives, which could hold up
  the launch, and a name found nowhere else counts as a batch file. `WindowsTerminal.exe` counts as `wt`. Older
  than 0.8.1.
- A value that starts with `-` where an argument starts is refused unless a `--` before it ends the options of
  the program that reads it (0.8.0). A wrapper's own `--` counted for the program after it: `wsl.exe -- python3
  {clipboard}` let `-c…` through to python3, and so did `wt -- python …`, `npx -- tool …` and `dotnet run --`.
  A `--` now belongs to the nearest program named before it, or the shortcut's program; a wrapper's (wsl,
  Windows Terminal, conhost, sudo, gsudo, runas, npx, pnpx, bunx) counts only when nothing stands between it and the
  placeholder, and dotnet's never, since what follows it is the app's. A value that starts with `/` is refused
  where one that starts with `-` would be, except for a shell: Chromium and Electron programs (Edge, Chrome,
  VS Code, Teams) read `/name` as a switch, and Windows Script Host reads `//` options after the script.
- A dropped file's name holding `!` is refused where cmd.exe reads it, as `%` was: with delayed expansion on
  (`cmd /V:ON`, a batch file's `setlocal EnableDelayedExpansion`), cmd expands `!NAME!` inside quotes too.
- A drop wrote the filled parameters to `app.log`, and *Keep a log* writes them at the top of the shortcut's
  log: a password typed for `pscp -pw {ask:Password} {file}` landed in both. Both now write the parameters as
  written. Older than 0.8.1.
- plink, PuTTY's command-line ssh, is checked the same way; its `-proxycmd` (a command run here) and `-m` (a file
  sent as the command) are refused. PuTTY reads plink's options anywhere and has no remote command, so after
  its host the options are read as plink's and a bare word is the port. After an option of plink's that this
  version does not know, a value is checked as the command. Covered by tests of the rules.

### Fixed

- Starting a portable copy with *Start with Windows* off removed the installed bar's autostart: every copy
  shares one Run entry, and it was removed whatever program it named. A copy now removes or rewrites the
  entry only when it names that copy. An entry for another copy that is still there is left alone, and
  turning the option on says so; one for a program that is gone, a drive letter this PC does not have
  included (a stick that was pulled out), is taken over, as before. A portable copy adds or takes over an
  entry on a PC only after asking (*No* turns the option off again), so a stick no longer leaves entries
  behind on every PC it visits, and it counts its own entry made under another drive letter as its own.
  *Settings* also says that an entry turned off under *Startup apps* keeps the bar from starting. Covered by
  tests against a stand-in for the registry, one of them on a real unused drive letter.
- Portable mode wrote some paths with their drive letter: a program chosen in *Repair…*, an icon picked or
  downloaded in *Properties*, which lands in the portable folder itself, and a location or *Start in* typed or
  pasted there. They broke when the drive got another letter. They are now written with `%APPDRIVE%`, as other
  paths are.
- A portable copy run from the system drive (`C:\Tools`) wrote every C: path with `%APPDRIVE%`,
  `C:\Windows\System32\cmd.exe` too, so a copy on a stick that loaded them looked for them on the stick.
  Paths on Windows' own drive are now written as they are. For such a path that 0.8.0 wrote in Windows' own
  folders (Windows, Program Files, ProgramData, Users), a PC where it is missing on the drive `%APPDRIVE%` points
  to, and there on Windows' drive, gets a location of its own on Windows' drive. Each PC decides for itself, at
  every load, the one at start-up included: the shared location, *Start in* and the icon stay as they are, so a
  copy's own programs on a second disk (`D:\Program Files (x86)\Steam`) keep working on the PC that has them, a
  location the PC already has of its own is replaced only when it is not there either, and the layout's format
  stays the one 0.8.0 reads. A layout of version 2, which only test builds of 0.8.1 wrote, reads as version 1.
- A copy run from a share kept the `%APPDRIVE%` it inherited when a stick's bar started it, and expanded paths
  as the stick. It now clears it.
- *Repair…* could not fix a shortcut to a missing folder: it looked for files only, and *Browse* picked a file.
  It now looks for a file or a folder of that name, whichever is there, other versions of a folder included
  (`node-v20.11.0-win-x64` finds `node-v22.1.0-win-x64`), and *Browse* offers *File…* and *Folder…*.
- `portable.txt` next to a program whose folder cannot be written (under Program Files without elevation, on a
  read-only drive) stopped the app with "Startup failed". It now keeps its files in `%LocalAppData%`, as without
  `portable.txt`, and says so once at start.
- A repaired shortcut could still fail to start on its old *Start in* folder. A *Start in* that was only the
  program's folder (as Windows shortcuts set it) now moves with the program, and a *Start in* that is not on
  this PC (another PC's project folder, on a drive letter this PC may not have) gives way to the program's own
  folder instead of stopping the start.
- *Repair… → On every PC that shares this bar* said it applied everywhere, but a PC with a location of its
  own kept it. That is the right thing (its path differs), so the choice now says so.
- *Edit names…* checked every shortcut's target on the window's thread when it opened. It now uses the bar's
  own check on the icon worker, as the icons do.
- Google in portable mode: the client secret and the sign-in are encrypted for one PC and user, and the copy
  on the drive held only one of each. Another PC could not read them, so its next save erased the first PC's
  secret, and each sign-in replaced the other PC's, so two PCs kept signing each other out. Each PC now keeps
  its own: the secret in `sync.json` under the PC's key (a secret saved by 0.8.0 is kept for its PC), the
  sign-in in a file of its own, which the shared sign-in of 0.8.0 becomes only on the PC that wrote it, so a
  *Disconnect* stays done. A PC new to the drive asks once. Covered by tests with a protector per PC.
- A divider at the end of a full row had no width, so it could not be seen, right-clicked or dragged, though
  Tab still landed on it. It now takes a sliver of room at the row's end, over the last icon's padding, inside
  the view. Covered by a test that clicks it on the real control.
- A click on a shortcut whose parameters take dropped files (`notepad++.exe {files}`) passed `{files}` to the
  program as a word, and such a shortcut started another copy instead of switching to the running one. A
  click now leaves `{file}` and `{files}` out, and they no longer count as parameters for switching.
- *Properties* could grow taller than the screen, with *Advanced* open in Chinese most of all. It now scrolls
  with Save and Cancel always in sight, like *Settings*, and moves back up when opening *Advanced* makes it
  reach past the bottom of the screen. Covered by tests on the real dialog.
- Each placeholder is now checked where it stands. In `ssh {ask:Host} tail {clipboard}`, the host takes
  `admin@server2`, and the words after it are still checked as the remote shell reads them; 0.8.0 checked
  both values as the command, so `admin@server2` was refused. The values of wsl's own options (`-d`, `-u`,
  `--cd`) are wsl's, and `wsl --shell-type none` runs the program without a shell, as `-e` does.

- Loading a copy that a sync program kept after a conflict (OneDrive's `Work-LAPTOP.json`, Dropbox's
  conflicted copy) linked the PC to that file while the other PCs stayed on `Work.json`. Each then uploaded
  to its own file, and both said "up to date". The copy is now loaded, the PC stays linked to `Work`, and
  the next upload asks before it replaces another PC's save there. The start-up question and the "not
  uploaded" message name such copies, which nothing did before. *Overwrite* on such a copy says that the PC
  then stays with it and leaves `Work`.
- Moving the copies to a folder or back to Google Drive, or unlinking, while an automatic upload ran could
  write that upload into the new place, over a copy there and without the conflict check, and then link
  the PC again. These now wait for the upload, and each sync operation uses the place it started with.
- With the copies on a network share that was off, choosing a folder froze the bar for up to a minute.
  Such a share is no longer looked at on the window's thread, the folder picker opens on a local folder
  rather than on that share, and the folder is made on a worker.
- A copy whose name Windows does not allow in a file name, numbered because another copy's name became the
  same file name ("Home? desk" in `Home_ desk (2).json`), was listed under the file's name, and an upload
  renamed it to that. So did a copy whose file name another file held (another program's `config.json`):
  listed as a sync program's copy, it got a third file when another PC loaded it. Saves now keep the copy's
  own name, such a copy is listed under its own name (it is the original while no copy of that name holds its
  file), a PC that loads a sync program's copy of it links to it, and a save from the dialog refuses a copy that
  cannot be read just then; an upload waits and tries again. *Saved* and *Uploaded* name it by its own name.
- While a copy's own file could not be read (a new PC still downloading it), a sync program's numbered copy of
  it (`Work (2).json`) was listed as the copy itself, and saves went into it; two numbered files of one name were
  both listed as it, and the PCs on them split. Now the copy is its own file, readable or not, and only without
  one the lowest-numbered file of its name; any other is listed as a sync program's copy, which the start-up
  check names. A PC that loads a copy from a listing made while it could not be read is linked under the name
  in the copy, and a sync program's copy is no longer linked to an unreadable file that may be another name's.
- Another program's `.json` in the folder that does not parse (settings with comments, an empty file) was
  listed as a copy that could not be read, and a save under its name said to delete it. It is no longer
  listed, and that message no longer says to delete anything.
- An upload that found the copy held open by a sync program just as it replaced it failed with no retry. It now
  waits and tries again, as for a copy that cannot be read, and an upload still waiting gets one more try when
  the app closes.
- A load whose `sync.json` could not be saved (held by a scan, a full or pulled stick) left the PC linked to the
  loaded copy in memory with the old bar, which the next upload then wrote into it. The link now moves only
  once it is saved.
- An automatic upload that came due while a copy loaded (its timer runs on under the sync dialog) wrote the
  bar the load replaced into the copy just loaded, and every other PC on it was offered that bar. Loading the
  linked copy again to undo a change went the same way. Such an upload now writes nothing; a change made
  after the load uploads as usual.
- A shortcut on a drive letter this PC does not have at all (another PC's `D:`, a stick that is not plugged
  in) counted as on slow storage and was never marked missing. Windows says such a letter is not there
  without touching any drive, so it is marked now.

## [0.8.0] – 2026-11-06

"One bar, every PC", released early because it carries the fixes from the review of 0.6.0 and 0.7.0,
among them a security fix: sync through any folder, shortcuts that survive other PCs, and *Add app…*.
The rest of the plan for this release (the import dialog, layout history, a command line and *Send to*)
moves to 0.9.0.

Upgrading: update every PC that shares a settings copy. When 0.6.0 saves a linked copy it removes what
0.7.0 and 0.8.0 added (the launch options, colour tags, *When it is running*, the *Show at pointer*
hotkey, the per-PC locations); 0.7.0 and later keep it. Meanwhile a PC still on 0.7.0 can share a copy on
Google Drive with 0.8.0: its saves are told by Drive's time, as before, so they are offered, never
overwritten.

Note for whoever tests this build: the owner's screen pass of 0.7.0 confirmed four of the bugs fixed here.
What is new in this release has been seen on no screen yet, nor have the fixes that need real input: the
hotkey swap, auto-hide while typing, Settings at 1080p in Chinese, a minimised Calculator. The voice
spike has its first answer: no, for want of the zh-TW speech pack (FEATURES §6.1).

### Security

- `{clipboard}` and `{ask:…}` values could run commands when the shortcut's program reads its command line
  through cmd.exe, as PowerShell script text, through a Linux shell in WSL, or as the command ssh sends.
  The quoting that keeps a value one argument for other programs does not hold there. Copied text such as `x" & calc & "` could start a program through cmd.exe,
  elevated with *Run as administrator*, and PowerShell takes the quotes off before it reads the words, so
  `(calc)` ran too. Such values are now refused before anything starts, with a notification naming the
  character:
  - cmd.exe reads the command line of a batch file, of `cmd.exe` itself, and of a command without an
    extension that Windows finds as a batch file (npm, npx, code and many more) or that is not found
    here. For these, `" % ! ^ & | < >` are refused.
  - PowerShell reads it as script text for `powershell.exe` without `-File` and for `pwsh -Command`.
    For these, only letters, digits, spaces and `. _ - \ / :` pass, and no word may start with `-`,
    which PowerShell would take as a parameter (`x -Recurse`).
  - A Linux shell reads it for `wsl.exe`, unless `-e`/`--exec` runs the program itself, and for the old WSL
    launcher, `bash.exe` in System32. It keeps the quotes, but expands `$(…)` and `` `…` `` inside them
    (`wsl echo "$(…)"` ran the command), so `$` and `` ` `` are refused as well as what cmd.exe refuses.
  - ssh sends the words after its destination to the other computer's shell as a command, without their
    quotes. A value there is checked as PowerShell script text is; the destination and ssh's own options
    are not.
  - A program that hands its command line on to cmd.exe, PowerShell, WSL or ssh (`wt cmd /c …`, `runas`,
    `conhost`) is treated like them. Windows Terminal itself starts another command at every `;`, even
    inside quotes, so a `;` is refused wherever `wt` reads the command line.
  - For every program, a value of more than one line is refused, and so is the fullwidth quotation mark
    `＂`, which Windows can turn into `"` for older programs. The clipboard text is trimmed first.
  - For every program, a value that begins with `-` where an argument starts is refused unless `--`
    comes before it, because most programs would take it as an option (`python "-c…"` runs code).

  A file dropped on such a shortcut is refused when its name holds `%` (cmd.exe expands `%NAME%` even
  inside quotes), for WSL also `$` or `` ` ``, for Windows Terminal `;`, and for PowerShell script text or
  an ssh command anything but the characters above. A placeholder written inside code for another
  program (`python -c "…{clipboard}…"`, `node -e`, `bash -c`) puts the value into that code: that is the
  shortcut's choice, and the Parameters hint says to avoid it. Affects 0.7.0. Covered by tests for each
  refused character and each kind of program, and on Windows by running the real powershell.exe and pwsh
  with the command lines the app builds; WSL, ssh and Windows Terminal by tests of the rules only.

### Added

- Sync through any folder: the sync dialog (now *Sync across PCs…*) can keep the settings copies in a
  folder that OneDrive, Dropbox, Google Drive for desktop or a network share keeps in step, instead of on
  Google Drive. No Google project, no sign-in. Device names, the linked copy, automatic upload and the
  rule that never overwrites a newer copy from another PC work as before. Which copy is newer is told by a
  random revision in each save, not by the clocks: a sync program carries the writer's own file time, so
  a save made offline, or on a PC whose clock is fast, could otherwise overwrite another PC's newer one. On
  Google Drive, whose times are Drive's own, a later time counts as well. A
  linked copy that cannot be read yet postpones the upload instead of being overwritten. Copies the sync programs make after a conflict (`Work (1).json`, `Work-LAPTOP.json`) appear
  under their own names, with their device and time, so they can be loaded or deleted. The Google account
  stays for Google Drive Buckets. The folder backend is covered by tests on real files, including two PCs
  sharing one folder; it has not yet been tried with OneDrive or Dropbox themselves.
- Shortcuts that survive other PCs: a shortcut whose program is not on this PC is drawn faded with a "?".
  A click on it, or right-click → *Repair…*, looks for the program — a folder that differs only by its
  version (`app-1.0.9172` → `app-1.0.9203`), its registration with Windows (App Paths), the folders for
  installed programs — or lets you browse for it. The fix is for *this PC only* by default: it is stored
  in the shortcut per PC, so it travels with sync copies and every PC finds its own path. "This PC" means
  the PC and Windows user, not the data folder, so it holds for a portable copy on a stick and for data
  copied to another PC; settings copied to another PC get a sync identity of their own there. *Properties*
  has the same *Only on this PC* choice, and *Edit names…* can show the shortcuts missing on this PC.
  Only local fixed drives are checked, never network or removable ones. Each folder for installed
  programs is searched with a limit of its own, a folder of the same name first; a match on the file name
  alone is offered but never chosen for you. The search is covered by tests on real folders and the
  per-PC location by model and view-model tests; not yet seen on a screen.
- *Add app…* in the icon and empty-space menus: every installed app the Start menu lists, Microsoft Store
  apps included, with icons, filtered as you type; tick several and they are added at once. Store apps
  no longer need a desktop shortcut first. Desktop programs are stored by their real path, so the
  running badge and switching work for them; that includes the ones the Start menu lists under an id of
  their own (Chrome, Edge, Firefox, Office), when their shortcut starts the program without arguments.
  The mapping from the Start menu's entries is covered by tests, and reading the list and Edge's entry by
  tests on Windows; the dialog itself has not been seen on a screen.
- Portable mode: put an empty `portable.txt` next to `DesktopIconGrid.exe` and the bar keeps its files in
  that folder instead of `%LocalAppData%`. `%APPDRIVE%` stands for the program's drive, and new shortcuts
  to files on that drive use it, so a USB drive that gets another letter keeps working. Covered by
  tests of the rules; not yet run from a USB drive.

### Changed

- A program shortcut with parameters (`mstsc /v:server2`, `putty -load prod`, `code C:\proj2`) now starts
  another copy when clicked, instead of bringing forward a copy of the same program that may have been
  started with other parameters, as 0.7.0 did. If you want the 0.7.0 behaviour for one shortcut, set
  *Properties → Advanced → When it is running → Switch to it*; it then switches only to copies that this
  shortcut itself started.

### Fixed

- When another program had `sync.json` open at start (a virus scan at logon, a sync program), the sync
  settings started blank for that session, and saving any change in the sync dialog replaced the real
  ones: the link, the sync folder, the Google client. They are now kept in memory only and never written
  over the file, the sync dialog says so, and the next start reads the file again. Covered by tests that
  hold the file open.
- *Run as administrator* together with *Keep a log* started the program without elevation and without a
  word (the log needs the program started directly, which cannot ask for elevation). It now starts
  elevated and unlogged, and *Keep a log* is greyed out while *Run as administrator* is ticked, with the
  reason underneath.
- Alt+F4 on the *Show at pointer* window closed it for good: every later press of its hotkey showed an
  "unexpected error" until the app was restarted. Alt+F4 now hides it, like Esc. Covered by a test that
  builds the real window, sends it what Alt+F4 sends and shows it again.
- Swapping the show/hide and *Show at pointer* hotkeys in one save failed for both, with two "already used
  by another program" messages about the app's own keys; the keys kept their old jobs while Settings
  showed the new ones, and every later save showed both messages again. Setting a hotkey back after a
  refused change failed the same way. Both work now. A refused combination is reported once (it is tried
  again on later saves), and the message says whether the previous hotkey still works or the action has
  none, which the old message got wrong at start-up. Covered by tests against a stand-in for Windows.
- A bar docked with *Auto-hide* shrank back to its strip a second after the hotkey brought it out, even
  while you typed in its search box; Enter then opened a match nobody could see. It now stays out while
  it has the keyboard or its search box is open, and tucks away once you work in another window.
  Checked in code only.
- A line after the last icon of a full row moved to the start of the next row, where it divided nothing
  and pushed that row nine units in, so its last icon wrapped and every later row was out of line (on the
  bar, in group popups and in *Show at pointer*). It now stays at the end of its row in whatever room is
  left there, perhaps none. Covered by layout tests.
- The *Show at pointer* window was sized once, by counting the top-level items. A group opened in it lost
  its last row to the group's header, behind a scroll bar that also took an icon from every row; lines
  counted as whole cells, and captions wider than a cell needed rows nobody had made room for. The window
  is now measured from what it shows, header, lines and captions included, and resized when a group
  opens or a search goes back to the top level. Its search box no longer shows a tooltip over the first
  row each time it opens (the key help is still there for screen readers). Covered by tests on the real
  window.
- Lines and gaps that went through a 0.6.0 PC (by sync) came back named "Group": 0.6.0 gives that name to
  every nameless item from a newer version and saves it, and *Line → Label…* then offered "Group" as the
  text. Lines and gaps are now saved with a name of their own ("Divider", "Gap") that 0.6.0 leaves alone;
  this version ignores a line's or gap's name when loading, and turning one into a label offers no text.
  Items from a newer version now keep their name as it was (0.7.0 also called nameless ones "Group").
  Covered by tests that put a saved bar through 0.6.0's rules.
- A click on a Store app that had been minimised for a few seconds (Calculator, Notepad, Paint on
  Windows 11, or an app added with *Add app…*) started a second copy instead of bringing it back: Windows
  suspends the app, and its frame then holds no window of the app's process to recognise it by. The frame
  is now also recognised by the app ID it keeps. The matching is covered by tests and reading the ID by a
  test on a real window; the owner's screen pass found the bug and checked that the ID is still there.
- The Settings dialog could be taller than the screen. In Chinese it was 1,089 pixels high, so on a 1080p
  screen, or a laptop at 125 %, Save and Cancel were below the edge; some options were also cut off at
  the right. The settings now scroll with Save and Cancel always in sight, the dialog is never taller
  than the screen's work area and moves back onto it, and long options wrap. The Sync dialog does the
  same. Covered by tests on the real dialogs.

## [0.7.0] – 2026-11-05

"Get there faster", the first release of the plan in [docs/ROADMAP.md](docs/ROADMAP.md): a click on a
running program goes to its window, the options of a Windows shortcut, type to find and a hotkey that
opens the icons at the mouse, launch feedback, separators and colour tags.

Note for whoever tests this build: all of it is new code covered by tests (the Windows-only parts on
Windows CI), and none of it has been seen on a screen yet. To make room for separators the grid's layout
panel was replaced; a bar without separators should look and wrap exactly as before, so that is the first
thing to look at. The voice spike could not be run here (no Windows, no microphone): its probe is in
`tools/VoiceProbe`, and FEATURES §6.1 says how to run it and what is known so far. Nothing is built for
voice until it answers.

### Added

- Clicking a program that is already running switches to it, as the taskbar does, instead of starting a
  second copy: its window comes forward (restored if minimised), a second click while it is in front
  minimises it, and with several windows each click goes to the next one. Store apps are found through
  the frame Windows draws them in, and the inbox programs that Windows 11 replaced with Store apps
  (Calculator, Notepad, Paint) are recognised by their package. Shift+click or a middle click starts
  another instance; Ctrl+Shift+click starts one as administrator. *Properties → Advanced → When it is
  running* changes this per shortcut; documents, folders and links start again by default. Checked in
  code and with tests against simulated window lists; not yet seen on a screen.
- The options every Windows `.lnk` has, under *Properties → Advanced*: *Start in* (the working folder),
  *Run* normal, minimised or maximised, *Run as administrator* (an ordinary UAC prompt), and for web links
  a browser profile of Edge or Chrome, optionally as an app window without tabs or address bar.
- Two placeholders next to `{file}`/`{files}` in *Parameters*: `{clipboard}` passes the clipboard text and
  `{ask:Question}` asks for a value when the shortcut starts; both are quoted as one argument, and Cancel
  cancels the launch. Checked in code and with tests; not yet seen on a screen.
- Type to find: while the bar has the focus, typing opens a search box at its bottom (`Ctrl+F` does too).
  The icons that match, inside groups as well, stay lit, together with the groups that hold them; the
  rest fade. A match is found by its name on the bar, the name it was created with, its file name, or
  its initials (`vsc` finds Visual Studio Code); case and full-width letters do not matter, and Chinese
  is typed straight into the box through the IME. Enter opens the framed match (its name shows beside
  the box), the arrow keys move the frame, Esc clears the text and then closes the box.
- *Show at pointer*, a second hotkey in Settings (off until a combination is set): the bar's icons open in
  a small window under the mouse with the search box ready, on whichever monitor the pointer is, also
  while the bar is hidden in the tray or tucked away at a screen edge. Groups open in place (Backspace or
  ← goes back), and the window goes away after a launch, on Esc and when another window is clicked.
  Search and the window's size and placement are covered by tests; the window, the keys and typing
  through a Chinese IME have not been seen on a screen. With an IME in Chinese mode, the first key that
  opens the bar's box may not reach the IME; the Show-at-pointer box is focused from the start.
- Launch feedback: the icon just started (or the group it sits in) is framed and pulses until the bar
  loses the foreground, normally when the program's window appears, or for five seconds at most. With
  Windows animations turned off it is only framed.
- Separators: *Add separator ▸ Line / Gap / Label…* on an icon or on empty space. A line is a thin divider
  between icons, a gap an empty cell, a label a small caption as wide as its text; in a bar one icon wide
  they lie across it. They can be dragged, switched to another kind and removed from their own menu, and
  sit in groups too. Versions before 0.7.0 keep them as items from a newer version, but 0.6.0 names lines
  and gaps "Group" (fixed in 0.8.0).
- Colour tags: right-click → *Colour tag ▸* (seven colours or none), drawn as a corner on the icon. The
  names table has a *Colour tag* column and *Show:* narrows it to one colour or to the untagged items.
  Launch feedback, separators and tags are covered by tests of the layout and the view models; none of
  them has been seen on a screen yet.

### Fixed

- Settings and icon properties written by a newer version are kept when this version saves, at every
  level of `layout.json` and of the sync copies (the document, the settings, every kind of item, items
  inside groups, text icons). Before, an older PC that loaded a linked copy and saved it again dropped
  them, and the copy carried the loss to every other PC: the newer PC's language, dock edge or log
  setting was reset without a word. From this version on, every newer field passes through untouched.
- The Settings dialog changes only what it shows; before, saving it reset settings it does not show.

## [0.6.0] – 2026-11-05

Drive copies that stay current, the bar back on its own monitor, the running badge for Store apps, and
a tray icon without Windows Forms. Note for whoever tests this build: the tray icon is new code. How it
is drawn and how the shell's callbacks are decoded are tested on Windows CI, but the icon in the
notification area, its menu and its balloons have not been seen on a screen yet; neither has the bar
returning to a second monitor at another display scale.

### Changed

- The Bucket Viewer's local cache reuses a downloaded copy only while it is still the file on Drive:
  the same MD5 checksum, or the same size and modification time, recorded in a `.stamp` file next to
  the copy. Before, a copy of the same size was reused even after the file had changed.
- Names from Drive that Windows reserves for devices (`CON`, `NUL`, `COM1`, also with an extension) get
  a trailing underscore when they are downloaded, and the characters Windows forbids are replaced the
  same way wherever the code runs.
- The bar's position is saved in device pixels together with the device name of the monitor it is on,
  and restored there in pixels when that monitor is present, so display scales no longer come into it
  (a bar on a 150 % monitor next to a 100 % one came back in the wrong place or size). The WPF-unit
  values are still written for older versions and used when the monitor is gone, with the check against
  the real monitors as before. A bar that would stick out after a change of resolution is pulled inside.
- Shortcuts to Store apps and other programs reached through an app-execution alias (`wt`, `winget`,
  Python from the Store) show the running badge: the alias's reparse data names the executable in the
  package, and any process from that package folder counts, so Windows Terminal (`wt.exe` starts
  `WindowsTerminal.exe`) is covered. Before, only a program started from the bar itself was tracked.
- The tray icon talks to the shell directly (`Shell_NotifyIcon` with version-4 callbacks on a hidden
  window of its own) instead of through Windows Forms' `NotifyIcon`, so the app no longer loads Windows
  Forms or System.Drawing: a smaller self-contained build and one DPI story (the WPF manifest). Behaviour
  is unchanged: left click shows or hides the bar, right click or Shift+F10 opens the menu, a balloon
  click opens the log viewer, and the icon comes back when Explorer restarts.

### Fixed

- A docked bar that is hidden to the tray (with the hotkey, the tray menu or the close button) or started
  hidden gives its screen strip back, so maximised windows use the whole screen again; it is claimed again
  when the bar is shown. Before, windows stopped at an empty strip. A full-screen program still hides the
  bar without releasing the edge.

## [0.5.0] – 2026-11-05

The user interface speaks Traditional and Simplified Chinese as well as English. The language
follows the Windows display language unless *Settings → Language* picks one; a change applies at the
next start. Note for whoever tests this build: the translations were written without a screen, so
long Chinese labels in the fixed-width dialogs (Settings, Sync) are the first thing to check.

### Added

- *Settings → Language*: *Same as Windows*, English, 繁體中文 or 简体中文. The text lives in
  `Resources/Strings.resx` (English) with `zh-Hant` and `zh-Hans` translations, so Hong Kong and
  Macao get Traditional Chinese and Singapore gets Simplified; every other Windows language gets
  English.
- The ready-made Windows items (*This PC*, *Control Panel*, …), the special icons, the tray and
  context menus, every dialog, tooltip, status line and notification are translated. New items are
  named in the language in use when they are created; existing names are kept as they are.
- Text icons without a font of their own use 新細明體 (PMingLiU) first under a Traditional Chinese
  UI and 宋體 (SimSun) otherwise, as before. Pick a font in the *Text icon* dialog to pin one.

### Changed

- Sync status lines carry their own severity instead of being classified by their English wording,
  so warnings and failures reach the tray in every language.

### Fixed

- The tray icon's right-click menu did not open (since 0.3.0): its WPF menu was anchored in a window
  that was never shown, and WPF waits for such an anchor forever. The anchor is now a zero-size window
  moved under the pointer, which also gives the menu that monitor's DPI. If it still fails, `app.log`
  says why.
- The show/hide hotkey and a click on the tray icon bring a bar that is visible but covered by other
  windows, or collapsed as an auto-hide strip, to the front instead of hiding it; only a bar that is in
  front is hidden. Before, the first press seemed to do nothing and the second brought the bar back.
  The tray menu's *Hide bar* / *Show bar* entry does exactly what it says.
- Bringing the bar forward from a second instance no longer detaches *Always on top* from its setting.

### Not translated

- The application log (`logs\app.log` and the log viewer's entries) stays in English, as do the
  error texts Google and Windows return, so a log reads the same whatever the UI language.

## [0.4.0] – 2026-11-04

The bar can start with Windows and live at a screen edge, and removing an icon no longer asks.
Note for whoever tests this build: docking, auto-hide and the hand-off to full-screen programs talk
to the shell through `SHAppBarMessage` and have been checked in code and unit tests only, not yet on
a screen. The defaults (free window, message boxes for questions) are unchanged.

### Added

- *Settings → Window → Start with Windows* registers the app in the current user's Run key, and
  *Start hidden* keeps the bar in the tray until it is shown from the tray icon or with the hotkey.
  The entry is repaired at startup when the program was moved and removed when the setting is
  turned off. Starting the executable with `--hidden` has the same effect once.
- Failures that need no decision (a shortcut that does not start, a file that cannot be opened with
  a program, a bucket or sync upload that fails, a layout that cannot be saved) appear as tray
  notifications instead of message boxes; clicking one opens the log viewer. Questions (removing a
  group, loading a newer copy, an unreadable layout) still use a message box.
- *Remove* no longer asks. A banner under the icons offers *Undo* for ten seconds (also `Ctrl+Z`)
  and puts the icon back where it was. Removing a group still asks and cannot be undone.
- *Settings → Dock to edge* turns the bar into a desktop toolbar at the top, bottom, left or right
  edge of its screen, like the taskbar: maximised windows stop at it, it stays on top, the grip is
  hidden, and its thickness is the current height or width (drag the inner edge to change it). A
  full-screen program hides it until it is gone. *Auto-hide* collapses the bar to a two-pixel strip a
  second after the pointer leaves and brings it back when the pointer touches the edge, the hotkey is
  pressed or the bar is shown from the tray. Undocking returns the bar to where it was.

## [0.3.0] – 2026-11-04

The first release that changes what you see. Each change is a setting, and the defaults keep the
bar itself looking as it did in 0.2.0. Note for whoever tests this build: the dialogs have fixed
widths and the Fluent controls are taller than the classic ones; their layouts have been checked in
code only, not yet on a screen in light and dark mode.

### Added

- Dialogs use the Windows 11 (Fluent) look and follow the system light/dark mode; *Settings → Window*
  turns this off and brings the classic dialogs back. Hint and warning text recolour for dark surfaces.
- *Settings → Bar background*: **Mica** or **Acrylic** (Windows 11 22H2 or later) lets the desktop
  show through the bar with a blur, tinted with the theme colour; the transparency slider then sets how
  much of the blur shows while the icons stay sharp. The group popup gets the same treatment. Older
  Windows keeps the solid colour with whole-window transparency.
- Windows High Contrast: the bar switches to the system colours (and a solid background) while it is
  on, and back to the theme when it is turned off.
- Screen readers get a name for every icon (its caption, with the location and state as help text)
  and for the grip, close and options buttons; Tab now leaves the grid and reaches the close and
  options buttons.
- The Google client secret is stored encrypted for the Windows user (DPAPI) in `sync.json`; a value
  saved in clear by an earlier version is encrypted the first time 0.3.0 runs. The Sync dialog shows
  it as a password field.

### Changed

- The tray icon is rendered at the notification area's size for the screen's DPI instead of being
  scaled down from 32 px.
- Keyboard and mouse activation are told apart by the input device, not by a 150 ms timing window.
- The tray menu is a WPF menu that takes the dialogs' look (light or dark) and the screen's DPI; the
  tray icon is re-rendered when the bar moves to a screen with another scale.
- Whether a saved bar position is still on a screen is checked against the real monitors instead of
  the virtual screen's bounding box, so a bar lost in the dead corner of an L-shaped layout comes back.
  On layouts that mix display scales the check errs on the side of leaving the bar where it is.
- Errors from the sync feature that are programming mistakes are no longer hidden behind a status line.

## [0.2.0] – 2026-11-04

Reliability release after three independent code-review rounds. No new icons or dialogs; everything
that could lose data, hang the bar or mislead the user was fixed. Two things to know when upgrading
from 0.1.0:

- `layout.json` now has a sibling `layout.json.bak` (the previous save) and, when the file was
  written by a newer version, a one-time copy `layout.json.v<N>.json`.
- Items a version does not understand are kept as placeholders instead of being dropped, and the
  file keeps the newer version number, so you can go back and forth between versions safely.
- If 0.1.0 created two `DesktopIconGrid` folders in your Google Drive (it could, when two devices
  connected for the first time at the same moment), copies from both are still listed; new saves go to
  the folder that was created first, and the log notes that two folders exist.

### Changed

- Layout saves are durable: written through a temporary file with write-through and `File.Replace`,
  an unreadable file is quarantined as `layout.json.corrupt-<timestamp>` and the backup is loaded.
- Sync conflicts are decided by Google Drive's modification time plus a per-install device id, and
  copies are replaced by file id, so two copies with the same name can never be swapped.
- The running badge matches the program's full path instead of its name; File Explorer and
  Command Prompt no longer light up because the shell is running.
- Special icons always react to a single click, even when shortcuts are set to double-click.
- Hotkey registration keeps the previous key when the new one is taken, and reports the Windows error.
- Dropped file paths are quoted by Windows rules and environment variables are expanded only once.

### Added

- Single instance: starting the app again brings the running bar to the front.
- Timeouts on every network phase: sign-in, metadata, uploads, download headers, stalled bodies,
  icon downloads from the web (with a Cancel button).
- Resumable uploads follow Google's protocol: the `Range` on a 308 decides what is re-sent, a failed
  chunk probes the session before retrying, and retries back off with jitter and honour `Retry-After`.
- The pending sync upload, including one already running, is finished before the app exits.
- Mark-of-the-Web on files downloaded through the Bucket Viewer (SmartScreen and Protected View treat
  them as downloads, with Google Drive named as the source); executables are revealed in Explorer
  instead of being started.
- A revoked sign-in clears the stored token so *Connect…* reappears in the sync dialog.
- Icon lookups run on one dedicated message-pumping STA worker, so a slow or sleeping drive never
  stalls the bar; stale results are dropped and misses are retried later.
- The log records stack traces, the process scan and icon resolution run off the UI thread.
- Windows CI on every push, a release workflow on `v*` tags, this changelog, and a Windows-only test
  project for the WPF-side logic.

### Fixed

- A startup error no longer leaves a window-less process behind.
- A second *Exit* while the pending upload is being flushed is ignored; the bar is disabled meanwhile.
- Press-and-hold (Sound Replayer) cannot get stuck after a dialog interrupts it.
- Drop handling runs outside the OLE callback, so dialogs opened by a drop no longer hang Explorer.
- Run logs are complete: output is drained before the exit line is written.
- The log viewer's keyboard shortcuts work; the close button's tooltip says it hides to the tray;
  the bar no longer appears in the taskbar or Alt+Tab.
- Two devices connecting to Google Drive at the same moment no longer end up with two
  `DesktopIconGrid` folders.

## [0.1.0] – 2026-11-04

First version: launcher bar with grip, close and options buttons; shortcuts, groups (folders),
Windows items, Multi Launch; drag to reorder, drop from Explorer and browsers, right-drag to place,
left-drag to open files with a program (`{file}`/`{files}`); themes; text icons (宋體 default);
hover names; show/hide hotkey; transparency; run logs and running badge; CPU and disk gauges;
Google Drive sync with named copies and device names; Google Drive Bucket with uploads and the
Bucket Viewer; tray icon; name table editor; Sound Replayer; icons from web addresses; log viewer.
