# SD Photo Import

Windows Forms app (C#, .NET 10) that imports photos from a memory card. `README.md` covers building, installing and behavior.

## Versioning
`<Version>` in `Directory.Build.props` is the single source of truth (semver, `MAJOR.MINOR.PATCH`). It is shown in the title bar and becomes the exe's file and product version.

- **Every commit that changes anything under `SDPhotoImport/` must bump it in the same commit.**
  - PATCH: bug fixes and small tweaks that add nothing new
  - MINOR: new features or settings (PATCH resets to 0)
  - MAJOR: breaks existing `settings.json` or `history.txt` files, or a major redesign
  - Docs-only and tests-only commits don't bump.
- `.githooks/pre-commit` enforces this and `.githooks/post-commit` tags the commit `vX.Y.Z`. This needs `git config core.hooksPath .githooks`; `push.followTags` pushes the tags.
- Commit subjects end with the version, e.g. `Add tray icon (v1.2.0)`, as in the user's other projects.
