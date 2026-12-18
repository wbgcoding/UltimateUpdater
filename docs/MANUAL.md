# Manual

What the app shows and what each part does.

## The table

Every row is one available update, from one source, grouped by category (Software, System &
drivers, Games, Developer tools, Store) and sortable by any column. A row shows the installed
version and the available one where both are known; some sources only ever report the available
one. Steam's row expands into the individual game updates it found pending; every other row stands on
its own.

The filter chips above the table narrow the list, for example to critical updates only. Ignored
updates are hidden by default; the matching chip shows them again. Click the new version of a row
to read its release notes.

## First start

There is no setup window. The first start checks right away with every source the app finds on this PC; a
source whose tool is not installed simply shows no rows. Single sources can be switched off under
Settings, Sources, and the check at every start can be turned off under Settings, Automatic checks.

## Rows you can install and rows you can open

- **Installable rows** have a checkbox: winget, Windows Update, Chocolatey, Scoop, pip, npm, .NET tools,
  the PowerShell Gallery, the NVIDIA driver and the other package managers. Tick them and press Update selected.
- **Open rows** have no checkbox: the Microsoft Store, Xbox, Steam and the other game launchers. The app
  can see that an update is waiting but cannot install it, and it does not invent a version number it was
  never given. The only action is "Open", which takes you to the launcher's own update page.

## Open in the launcher

"Open in ..." starts the launcher or store page and stops there. The app cannot see what happens next, so
the row is never marked installed or failed; it stays until the next check no longer finds the update. A
package manager that can only open its own confirmation window for a package is handled the same way.

## Installing

Ticked rows go into one queue. Updates that run as your user start right away. Updates that need
admin rights are collected and handed to one elevated helper, so a single UAC prompt covers the
whole batch. Before the first such batch you can create a restore point. Each row shows its own progress,
and one failed update never stops the rest.

If a program that is about to be updated is still open, a short window lists it before the batch starts
and asks once for all of them: close the programs and continue, skip those updates, or try anyway.

## Uninstalling

The Uninstall button in the toolbar (Ctrl+U) opens a window of its own that lists what is installed, in tabs:
programs and Store apps, package manager entries and, once Show system entries is on in the Filter menu, drivers
and Windows updates. Each tab shows how many entries it holds; a kind with no entry has no tab. Every row shows
the name with publisher and version, the size, the install date, when Windows last saw the program started (Last
used, only in a wide window) and a risk level. A program that opens its own window instead of running silently
carries a tag saying so. The list from the last opening shows at once and is checked again in the background;
you can tick rows right away, and the Uninstall button works once the check is done. A ticked row the check no
longer finds, or can no longer remove, is unticked, and the footer names it.

A click anywhere on a row ticks or unticks it, Shift+click ticks the range from the last click, and Space ticks
the focused row. The box in the table header (or Ctrl+A) ticks every row of the tab on show except Risky ones and
clears them all on the next click; a Risky row is ticked only by its own click. Ticks stay when you switch tabs or
reload the list, and the footer counts them across all tabs with their total size; Select none unticks
everything. Rows that cannot be removed automatically show a lock and say why on the row. They are hidden by
default; Hide entries that can't be removed in the Filter menu shows them again and the choice is kept. A search
with no match in the tab on show offers the tabs that have matches. Stop lets the removals already running finish
and starts no further one.

The search box looks through name, publisher, folder and command (Ctrl+F jumps to it, Esc clears it). The Filter
menu narrows the list by risk, by type (programs or Store apps), by installed in the last 30 days and by a
minimum size, and holds the switches for hiding entries that can't be removed, hiding games and showing system
entries. It also offers Suggested clean-ups: the same program installed twice, a program whose folder is empty
and a program unused for a long time, each of which you can tick as a group or hide. Rescan (F5) reads the list
again. The button next to it copies the list or saves it as a CSV file. The context menu of a row opens its
folder, copies its name or its uninstall command, searches the web for it and, where the program offers them,
starts its Repair or Change. Find old program leftovers looks for folders of programs that are no longer
installed; nothing is removed without your choice. The question mark in the title bar (or F1) opens the help
page with these keys.

Pressing Uninstall first shows a confirmation. It lists the programs with the reason for their rating, their size
and risk level, says how much room they free, whether a restore point comes first, and that programs without a
silent mode show their own window. A selection with Risky rows also asks you to tick that these can affect Windows
or other programs before its Uninstall button works. A progress window then shows each program's state; for a
program that failed, Details shows the tool's own words. A program that needs a restart to finish says so, and
the window offers Restart now or Later; the PC is never restarted without that click and a five-minute warning.

When the run ends, a summary line counts what was removed, what failed and how many leftovers were
removed. For every removed program the window then looks for what it left behind (its folders, registry
keys and shortcuts) and lists them under the program's name. Only an item the scan is sure belongs to
the removed program starts ticked. Remove leftovers takes the ticked ones: folders and shortcuts are
moved to a restorable quarantine and registry keys are exported there first (details below). Items in Program Files,
ProgramData or HKLM need admin rights and are removed by the elevated helper. The window cannot
start a new run while the removals or the leftover step are still working, and closing it mid-run does
not stop them.

Before the removals start, the window can create a system restore point. Settings, Install, Restore point before
uninstalling decides when: Automatic (the default) creates one when a program that needs admin
rights is among the ticked rows or a row rated Risky is, Always creates one for every run, Off never does.
At most one restore point is made per 24 hours, shared with the install restore point: a run within that
time says which point it uses instead. If Windows cannot create one, the window asks whether to uninstall
anyway; Cancel leaves everything as it was. Every removed program is also written to the history.

Leftovers you remove after an uninstall are not deleted at once: folders and shortcuts are moved into a quarantine
(per user below the local app data folder, for all users below ProgramData, readable by administrators only) and
registry keys are exported there before they are removed. In the history, the entry of the removed leftovers
has a Restore leftovers button for 14 days: it moves the items back and imports the registry exports. A place
that exists again is left alone and counted, never overwritten; restoring all-users items asks for admin
rights. Quarantine folders older than 14 days are deleted at the next removal. An item that cannot be moved
(another drive, a locked file) goes to the recycle bin as before and is not restorable from the history.

A row of the update table can be removed from its context menu too. Rows of sources that have an uninstall of their own (winget, Scoop, Chocolatey and similar) always offer it. A row found through its GitHub repository, or a game launcher itself, offers Uninstall only when it matches exactly one installed program by name (and publisher, where both are known). With two possible matches, or none, the entry is simply not there, so nothing is ever removed by a guess. Drivers, Windows updates and the games of a launcher never get it. The installed programs are read when you first open such a menu and kept until the next check finishes. The removal asks first, makes the restore point the backup setting asks for, and lands in the history like a removal from the uninstall window.

## Startup window

The Startup button in the toolbar (Ctrl+T) opens a window of its own that lists what starts with Windows, in three
tabs: apps, services and scheduled tasks. Like the uninstall window it stays open while you work in the main window.
The window reads the same places Task Manager and Windows Settings read. Apps come from the Run keys of the registry,
the two startup folders and the Store apps that ask for a startup slot. Services show their start type and whether
they are running; tasks show their triggers (sign-in, startup, time), the last run and the next run.

A row shows the name, the publisher, whether it is on or off and, for apps, how much it slows the start down. A small
dot before the name marks care: amber for a Windows or Microsoft component, a driver helper, an entry for all
users or a file that no longer exists, red for security software and what Windows depends on. Hovering the row says why. A lock means Windows
depends on the entry, so nothing can be changed from here. Windows' own entries are hidden by default and counted at the
bottom; clear Hide system entries to see them dimmed.

The right-click menu of a row does the work:

- **Apps:** switch off or on the same way Task Manager does, so both always show the same state. Start now, open the
  folder, search the web, copy the command, and Uninstall, which opens the uninstall window with the name already in its
  search box. An entry whose file is gone can be removed from here. Store apps are controlled by Windows, so their item
  opens the Windows Settings page instead.
- **Services:** start, stop, restart and change the start type (automatic, delayed, manual, disabled). Stopping, restarting
  and changing the start type ask first with a red confirmation; a service Windows depends on cannot be changed at all.
- **Tasks:** switch off or on, run now, delete (confirmed first) and open the Task Scheduler.
- **Startup folders:** the Add button creates a shortcut in your startup folder. A shortcut there can be edited, renamed or
  deleted from its menu, in your own folder and in the all users folder. A deleted shortcut goes to the recycle bin, and
  Undo in the line under the header brings it back. The all users folder needs admin rights.

**Always keep off** is for programs that switch their startup entry back on after every update. The entry is switched off at
once and again at every sign-in, a minute after it. A kept-off row carries a Kept off badge; Stop keeping off in its menu
and the list under Settings, Automation, Kept off at startup release it. Only an app entry can be kept off, matched by its
full path, never by a bare program name.

Anything outside your own account (all users entries, services, tasks) goes through the one elevated helper and shows a
single Windows prompt. Declining it changes nothing. Tasks that need admin rights even to read are counted in a line
above the table.

**Startup impact** (High, Medium, Low, None) is what Windows measured for each app at the last startups, the same
values Task Manager shows. Windows only lets administrators read them. With the background service installed the window
fills the column by itself when it opens. Without the service, for example in a portable copy, press Measure startup
impact: it asks for admin rights once and reads the values. The line beside it shows how long the last startup took. A
new installation has no measurements until Windows has seen a few restarts, and the column says so.

Toolbar button and Ctrl+T open the window; Ctrl+F searches, F5 reads the tab again and F1 opens the help page. The window
remembers the tab and the Hide system entries choice.

## Cleanup categories

The cleanup window groups its targets into seven sections. None of them touches your own folders
(Documents, Downloads, Pictures and so on); only temporary files, caches, the recycle bin and Windows'
own maintenance tools, plus the opt-in registry, driver and old Python version removal, are in scope,
and nothing runs until you press the button and confirm.

| Section | What it touches | Needs admin rights |
| --- | --- | --- |
| Temporary files | The current user's own temp folder and crash dump folder always; every other user's temp folder, the Windows temp folder and memory dump files additionally | Partly: only the all-users, Windows-owned and memory-dump entries |
| Caches | Thumbnail cache, GPU shader caches, package-manager caches, build-tool caches, and other apps' own cache folders | No |
| Windows maintenance | Windows Update's download cache, Delivery Optimization's cache, Windows' own servicing and setup logs, Disk Cleanup's categories, the component store cleanup (DISM, with an optional ResetBase that is off by default), and drive optimisation (TRIM for SSDs, defragmentation for hard drives), one row per fixed or USB drive whose type is known | Yes |
| Recycle bin | The recycle bin's contents, filtered by age (only files deleted more than 30 days ago by default; adjustable). A switch in Settings sends cleaned files to the recycle bin instead of deleting them for good | No |
| System repair | `sfc /scannow` and a DISM health scan, run as separate selectable steps, both off by default | Yes |
| Registry | Orphaned uninstall entries and other safe-to-remove registry leftovers, only ever after a registry backup is written | Yes |
| Drivers | Devices that are no longer connected but still carry a third-party driver, and third-party driver packages no device uses; never inbox drivers, every package exported to the data folder first (a copy also stays in `%ProgramData%\UltimateUpdater\driver-backups`), the backups of the last five runs are kept, all rows off by default; in the same section, older Python versions (off by default) | Yes |

### Profiles

The Profile picker above the list chooses which areas are ticked. Standard is the safe choice; Thorough adds system
repair and SSD optimisation. Save current selection stores the ticked areas under a name of your own, so you can pick
the same selection again later; the trash button beside a saved profile deletes only the saved selection, nothing on
the PC changes. A profile also gives the command line (`--cleanup <profile>`) and the cleanup schedule something to
run. The search field and the filter chips narrow the list; a hint beside the Clean button says when ticked rows are
hidden by the filter. The dots in front of the rows rate each area (safe, moderate, risky); hover a dot for the reason, or open the legend
above the list. Risky areas are off by default.

### Browsers

Every installed browser has its own group with cache, history, cookies, open tabs and sessions, and form entries. Each
row says what it does and what you will notice afterwards. Ticking cookies or sessions shows a warning under the group:
you will be logged out of websites. Bookmarks and saved passwords always stay. A browser that is open is skipped; close
it and check again.

### Your own tasks

Add task creates a cleanup for a folder of your choice, for example to archive a download folder every week. A task
names the folder (with or without subfolders), which files it takes (everything, older than, name matches, bigger than,
smaller than) and what happens to them: delete for good, move to the recycle bin, or move to another folder, optionally
zipped. The editor refuses folders that belong to Windows or hold programs or user accounts, network folders and paths
through links; the Test button counts the matching files without touching anything. A task for a folder only
administrators can change needs Run with admin rights and then cannot use the recycle bin. Tasks run only from the
Cleanup window or from their own timer in Settings, Automation; they are never part of a profile or of Select all, and
the window never starts one while the app itself runs with admin rights.

### Storage usage

The button opens a window that lists the largest files and folders of your drives, so you can look at them yourself.
Tick one or more drives (the system drive is ticked at first) and press Scan. The drives are scanned side by side, each
with its own progress bar that shows how much of the used space has been looked at, and the folder being read. The lists
fill while the scan runs. Stop ends the scan and keeps what was found so far, marked as possibly incomplete. The last
finished scan of each drive is saved and shown when you open the window again, with its age ("last scan 3 days ago").
Switch between files and folders; the filter box narrows the rows by name (small typos are tolerated), and you can limit
them to one drive or to a minimum size. A row opens its folder, copies its path, or, after a confirmation, moves to the
recycle bin or is deleted for good. Rows that belong to Windows, a program or your account settings are marked with a
lock and cannot be removed here. Folders the scan could not read are named below the list and are not counted. Files
under 1 MB that are hard links may be counted at their plain size.

## Automation

Settings, Automation lets the app act on a schedule: check for updates, install them, clean up, or run one of your own
cleanup tasks. Nothing there installs or cleans anything until you turn it on; a scheduled check only tells you what is
new.

**What runs when.** Each job has its own schedule: every few hours, daily at a time, weekly on a day, or a few minutes after
you sign in. A run that was missed because the PC was off or a condition held it back stays due and happens as soon as it
can. The jobs are: Check for updates, Install updates automatically (with its own filters: a list of programs or
everything except the ones you exclude, only critical updates, which sources, skip programs that are running), Clean up
automatically (one plan per cleanup profile) and Own cleanup tasks (a timer for a task you created in the Cleanup window).

**Ask or automatic.** Each job has a switch for what happens when it is time. Ask me first only shows a message that
the work is waiting, and a click on it opens the window. Fully automatic does the work. It never closes a program that is
running: an update whose program is open is skipped and comes back on the next run. Cleanup plans never touch red rows or
rows where you pick single entries.

**Admin rights.** Steps that need admin rights, such as machine wide updates or cleaning the system, run without
asking only through the background service (below). Without it they are skipped, and one window offers them together so one
Windows prompt covers all of them. The app itself always runs without admin rights.

**Conditions.** Scheduled runs wait while the PC is on battery (Only when plugged in), while a full screen app, a
presentation or Do not disturb is active (Wait during games and presentations), and on a metered connection. Wait after
sign-in delays the runs that start at sign-in by the minutes you pick, so Windows can settle first. A held back run waits
at most four hours.

**Background.** Run in the background lets the schedule work with the app closed. For an installed copy for all users the
app can use its own small Windows service, set up the first time something needs it after one explanatory window and
one Windows prompt; Use the background service switches it off again and removes it, and the Windows Task Scheduler
takes over. Every other copy (installed for one user, portable) uses tasks of the Windows Task Scheduler named
UltimateUpdater followed by the job, which start the exe hidden in the tray, run the one job and close again fifteen minutes
after their last message. If the app is already open, that open copy takes the job. Turning Run in the background off
removes the tasks; uninstalling the app removes the service.

**Portable copy.** The tasks point at the folder the exe is in. Turn Run in the background off before you move or delete
that folder, otherwise Windows keeps trying to start a file that is gone.

## Appearance

Settings, Appearance sets the theme (follow Windows, light, dark, or one of two coloured dark themes) and
the language. Buttons, switches and highlights use the Windows default blue on every PC. The switch "Use
Windows accent colour" hands that choice to Windows instead, so the app follows the accent colour from the
Windows settings, live. The two coloured dark themes keep their own colour, and Windows high contrast
always uses the system colours.

## Command line

The same exe also works from a terminal. It lists updates, installs them and runs a cleanup without opening a window. It uses the same sources, settings and installer logic as the window, and writes to the same install history.

```
UltimateUpdater.exe --list [updates|programs|profiles] [--json]
UltimateUpdater.exe --install <source:id> [<source:id> ...] [--force]
UltimateUpdater.exe --install all [--include-major]
UltimateUpdater.exe --cleanup <profile>
UltimateUpdater.exe --help
```

- `--list` prints the available updates (the default), the installed programs, or the cleanup profiles. With `--json` the output is a JSON array instead of text, with the same fields on every row. Updates you ignored or postponed are left out. Rows that are held back or a major version jump are listed with a mark in brackets, as are rows that need admin rights, critical updates, and rows you have to open yourself in their launcher or the Store.
- `--install` installs the named updates. An id is the key `--list` prints, written `source:id`, for example `winget:Git.Git` or `npm:typescript`. Every id is checked against a fresh check first: one id that names nothing stops the whole call before anything is installed (exit code 2), and so does an id whose source failed its check, because it cannot be checked (exit code 1). When every source fails its check, nothing is installed and the exit code is 1. Launcher and Store rows are not installed; they are reported as skipped. A program that is running and would be overwritten is skipped, never closed, and comes back on the next run. A named id that you ignored, postponed or held back is skipped too, with the reason printed, so a name never gets around your own rules; add `--force` to install such an id anyway (`--force` goes with named ids only, and never closes a running program). A named update that was skipped for any of these reasons gives exit code 4, so a script can tell it from a finished run.
- `--install all` installs every update that is not ignored, not postponed, not held back and not a major version jump. `--include-major` adds the major jumps.
- `--cleanup <profile>` runs a cleanup profile, given by its id (`standard`, `thorough`, or the id of one of your own) or by its name. Areas that need a person to look at them first are skipped and named with the reason. An area that fails, runs into its time limit or needs admin rights that were not given is printed as `failed` and gives exit code 1.
- `--list --json` is meant for scripts. In PowerShell: `.\UltimateUpdater.exe --list --json | ConvertFrom-Json`. In cmd, run it with `start /wait "" UltimateUpdater.exe --list` so the prompt waits for the output and the exit code.

Exit codes: 0 done, 1 at least one item failed (or every source failed its check), 2 wrong arguments, an unknown id or an unknown profile, 3 Ultimate Updater is already running, 4 nothing failed but a named update was left out (ignored, postponed, held back, or its program is running). A failure (1) wins over a skip (4).

The window or tray copy must be closed first: the command line refuses with exit code 3 while one is running, and two command line runs at once refuse the same way. This holds across Windows sessions of the same account, so a run from the Task Scheduler or over SSH still sees the window on your desktop. The command line also refuses with exit code 3 when the lock name is held by something that is not a copy of this user (another account's object, or one it cannot open), because it cannot tell whether a copy is running. Updates that need admin rights show one Windows prompt for the whole run, exactly like the window. A check that finds no internet connection says so on standard error and skips the sources that need it. The command line never restarts the PC (it only says "A restart is needed to finish.") and cannot uninstall programs.

## Where the data lives

Installed: `%APPDATA%\UltimateUpdater`. Portable: a `data` folder next to the executable. If that
folder cannot be written to (Program Files, a read-only share), the portable copy uses `%APPDATA%`
instead. Settings, install history and cleanup history live in that one folder. Logs, the icon cache,
saved error reports and crash dumps of an installed copy live in `%LOCALAPPDATA%\UltimateUpdater`
instead, so they do not roam with your profile; a portable copy keeps them in its `data` folder. The
first start after an update moves existing logs, caches and reports over; a file that cannot be moved
stays where it was. Uninstalling the app leaves both folders behind. You can move the data folder in
Settings, and Reset everything in Settings clears caches, history and logs and removes the local folder.

If the app crashes, it saves a small memory dump next to the logs (the newest three are kept) and the
crash window offers a button that opens that folder. Dumps stay on your PC and are never uploaded.

When the app updates itself in an installed copy, the Setup it starts writes an install log to
`%LOCALAPPDATA%\UltimateUpdater\logs\setup\setup-<date>-<time>.log` (the newest five are kept). If an
update does not arrive, that file shows why.
