# ClearDrive
A Windows app that shows what fills drive C and helps you take the space back. One small exe, nothing else to install.

## Download
Get `ClearDrive.zip` from the [latest release](../../releases/latest), unzip it anywhere and open `ClearDrive.exe`.

- Needs 64-bit Windows 11. It should also run on Windows 10, but it has not been tested there.
- The exe isn't signed, so Windows may show "Windows protected your PC". Choose **More info**, then **Run anyway**.
- It asks for admin rights, which it needs to read and clear Windows' own files. If you decline, it still opens with less to offer.
- It keeps its history, scans and registry backups in a `ClearDrive data` folder next to the exe. Keep that folder when you update: just replace the exe.

## What it does
- **Overview, Cleanup:** what takes up the space, and which caches and leftovers can go.
- **Apps:** uninstall one app or several in a row, then find what they left behind.
- **Files, Disk map:** the largest files, duplicates and a map of any drive.
- **What changed:** what grew since an earlier scan.
- **Move:** put a big folder on another drive and leave a link behind, so apps still find it.
- **Startup:** choose what opens with Windows.
- **Drives:** each drive's health, and an optional warning when drive C runs low (off by default).
- **Windows space:** the page file and restore points.

It shows you what will go and asks before it deletes anything. Files you pick go to the Recycle Bin by default, but caches are deleted for good.

## For developers
- Build: `powershell -File build.ps1` makes `bin\ClearDrive.exe` (needs only the C# compiler from VS Build Tools)
- Dev build: `build.ps1 -Dev`, then `bin\dev\ClearDrive.exe` with one of:
  - `--selftest <folder> <report>`, `--uitest <folder> <report>`, `--uitest2 <folder> <report>` (Move, Startup, What changed pages)
  - `--movetest <folder on C, outside AppData> <folder on another drive> <report>`: every way a move can be cut short, plus scan comparison
  - `--starttest <report>`: turns made-up startup entries off and on
  - `--uitest3 <folder> <report>` (other drives), `--uitest4 <folder> <report>` (several uninstalls, Windows space, alerts)
  - `--newtest <folder> <report>`: health, page file, restore points, alerts, ownership, all on fakes or test names
  - `--programs <drive root> <report>`: read-only list of folders guessed to be programs, to check that guess by eye
  - `--probe <report>`: read-only report of drives, page file and restore points; run it as admin to see everything
  - `--scan <report>`, `--shot <folder> light|dark [other]`
  - Pass Windows paths with backslashes: forward slashes make some file checks fail. Don't run `--shot` beside `--newtest`; they share the test task.
- `src\Deleter.cs`: Guard and Deleter. Every deletion goes through here.
- `src\Rules.cs`: what Cleanup offers. `src\Knowledge.cs`: explanations and ownership. `src\Apps.cs`: installed apps, uninstalling, leftovers.
- `src\Mover.cs`: moving folders. The journal `moved folders.json` is written before each step, and undo and crash recovery share `RecoverCore`. The original is deleted only after a byte-by-byte compare and a working link.
- `src\Growth.cs`: saved scans (`Scans\*.scan`) and the comparison. `src\Startup.cs`: startup entries, switched the way Task Manager does it, never deleted.
- `src\Disks.cs`: volumes and health. Windows alone calls failing drives fine, so without admin rights the page says "Not checked yet", never "Healthy".
- `src\PageFile.cs`: drive C always keeps a page file, and a limit is offered only when it leaves room above the peak the apps reserved. `src\Restore.cs`: restore points, removed one by one so backup tools' shadow copies stay.
- `src\Watch.cs`: the low space task. It must keep normal rights: any user can write to the exe's folder, so a task with admin rights would be a way in.
- Rights: the manifest is `asInvoker` and the release build asks for admin itself at start. `--here` keeps the current rights, `--check <GB> <data folder>` is the scheduled check.
- `Shell.Scan` is always drive C. Files and Disk map use `Shell.View`, which can be another drive; those scans never go into the history.
