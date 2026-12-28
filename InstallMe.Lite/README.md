# InstallMe.Lite

InstallMe.Lite is a local GUI installer for Notepad Pro. It installs the published Notepad Pro files to a chosen folder (default C:\Apps\NotepadPro), creates Desktop and Start Menu shortcuts, and can uninstall the installation while preserving user data in %LOCALAPPDATA%\NotepadPro.

Features

- GUI-based install and uninstall
- Installer executable uses the Notepad Pro application icon
- Creates Desktop and Start Menu shortcuts using native Windows shortcuts
- Registers under Add/Remove Programs (HKCU) with a quoted uninstall command and app icon
- Safer uninstall: avoids terminating its own process, removes stale registrations, retries locked-file cleanup, and preserves user data

Usage

- Run the executable. The installer extracts the embedded Notepad Pro package zip and installs it to the selected target folder (default C:\\Apps\\NotepadPro).
- Click Install to copy files and register the app.
- Click Uninstall to remove installed files and registry keys.

Building a self-contained single EXE for testing

```powershell
# From repository root
cd InstallMe.Lite
dotnet publish -c Release -r win-x64 --self-contained true /p:PublishSingleFile=true /p:IncludeAllContentForSelfExtract=true -o ..\publish\InstallMe.Lite
```

Notes

- This project is intentionally kept local and excluded from git by default during development.
- If locked files cannot be removed immediately, the uninstaller retries cleanup after its process exits.

Portability / Retargeting

- Most app-specific installer settings are centralized in [InstallerProfile.cs](InstallerProfile.cs).
- To reuse this installer for another app, update the values in `InstallerProfile.cs` (display name, exe/process names, AppUserModelId, default path, uninstall key, shortcut names, package resource candidates).
- Project metadata and embedded package paths are also centralized in [InstallMe.Lite.csproj](InstallMe.Lite.csproj) via `InstallerTargetAppName`, `InstallerPublisher`, `InstallerVersion`, `PrimaryEmbeddedPackagePath`, and `FallbackEmbeddedPackagePath`.
- You can override those `.csproj` values without editing the project file: copy [Directory.Build.props.template](Directory.Build.props.template) to `Directory.Build.props` in `InstallMe.Lite/` and update the values.

Authorship: AnotherLaughingMan
