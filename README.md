# SD Photo Import

A small Windows app that opens when you insert a memory card, copies new photos into `yyyy-mm-dd` folders, then offers to clear the card.

- Shows new photos by day, and skips ones you've already imported
- Renames files to `yyyy-mm-dd 001`, `002` and so on (optional)
- Creates subfolders for edits in each date folder (optional)
- Shows files transferred, files remaining and time left
- Checks at any time that everything on the card is safely on the PC
- Resumes by itself if a transfer was interrupted
- Asks before deleting anything from the card

## Build
Needs Windows and the .NET 10 SDK. Run in this folder:

    dotnet test SDPhotoImport.Tests
    dotnet publish SDPhotoImport -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:DebugType=none -o publish

## Install
Build first, then run:

    powershell -ExecutionPolicy Bypass -File .\install.ps1

Then choose **Import photos (SD Photo Import)** in both of these places. Which one Windows uses depends on the card and reader.

- **Settings > Bluetooth & devices > AutoPlay**, under **Memory card**
- **Control Panel > AutoPlay**, under **Pictures** (click **Save** afterwards)

If it isn't listed, run the installer again with `-AllUsers` in an administrator terminal.

To remove the app, run `uninstall.ps1` the same way.

## Verify
Choose **Verify** after an import, or whenever a card that you've imported from is in. It re-reads your PC copies and compares them with fingerprints taken from the card during the import, so it's quick. Photos imported some other way are compared with the card directly.

It lists anything missing, edited, stored online only or not yet imported, and can copy missing files again. **Delete from card** then covers every file that was confirmed, including ones from earlier transfers, and nothing else.

## Resume
If the card is pulled out, the app closes unexpectedly or the PC loses power, put the card back in or open the app again. The remaining files are copied by themselves and keep the names they were going to get.

It won't resume by itself if you cancelled or closed the import, changed where or how files are saved, or if the folder is missing or the drive is full. In those cases it shows the usual summary with the files that are left. Only the latest unfinished import is remembered.

## Good to know
- Photos are dated from EXIF. Videos, and photos without EXIF, use the file's own time.
- A second transfer on the same day goes in the same folder and continues the numbering, even if you've deleted some of the earlier photos.
- Every copy is read back and compared with the card. Only files that match can be deleted from the card.
- Photos protected in the camera are never deleted.
- Uninstalling another photo app can clear the **Pictures** choice in AutoPlay. Set it again if the app stops opening.
- Settings and the list of imported photos are in `%APPDATA%\SDPhotoImport`. Delete `history.txt` there to have old photos offered again.

## Versioning
SD Photo Import uses [semantic versioning](https://semver.org/), `MAJOR.MINOR.PATCH`, kept in one place: `<Version>` in `Directory.Build.props`. The app shows it in its title bar, and it is in the exe's file properties.

- **PATCH** (1.1.0 → 1.1.1): bug fixes and small tweaks that add nothing new
- **MINOR** (1.1.1 → 1.2.0): new features or settings; PATCH goes back to 0
- **MAJOR** (1.2.0 → 2.0.0): changes that break existing settings or import history files, or a major redesign

Every commit that changes app code (anything under `SDPhotoImport/`) bumps the version, and each new version is tagged `vX.Y.Z`. Two git hooks in `.githooks/` do the checking and tagging; turn them on once per clone:

```bash
git config core.hooksPath .githooks   # pre-commit: refuse code changes without a version bump
git config push.followTags true       # post-commit tags vX.Y.Z; this pushes the tags too
```

Docs-only and test-only commits don't need a bump.

## License
[MIT](LICENSE)
