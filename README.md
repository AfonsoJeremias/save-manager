<div align="center">
   
# <img src="src/SaveManager/icon.png" height="55" align="center">&nbsp;Playnite Save Manager

[![GitHub release date](https://img.shields.io/github/release-date/AfonsoJeremias/save-manager)](https://github.com/AfonsoJeremias/save-manager/releases)
[![GitHub release (latest by date)](https://img.shields.io/github/v/release/AfonsoJeremias/save-manager)](https://github.com/AfonsoJeremias/save-manager/releases)
[![GitHub download](https://img.shields.io/github/downloads/AfonsoJeremias/save-manager/total)](https://github-release-stats.ghostbyte.dev/AfonsoJeremias/save-manager)
</div>
<br>

</div>

> [!NOTE]
> **This repository is a fork** of the original **Save Manager** by [Jurangren](https://github.com/Jurangren/save-manager). All original features and credits belong to the original author.
> - Official extension (Playnite add-on store): [https://playnite.link/addons.html#SaveManager](https://playnite.link/addons.html#SaveManager)
> - Original repository: [Jurangren/save-manager](https://github.com/Jurangren/save-manager)
>
> This fork is currently at version **2.0.4** and adds the features listed in [What's added in this fork](#-whats-added-in-this-fork-204). The add-on store installs the **official** version only; to get the fork, install the `.pext` from this repository's [Releases](../../releases).

&emsp;&emsp;A **save manager plugin** designed for the Playnite game library. Easily backup, restore, and manage your PC game saves, and never worry about losing or corrupting your saves again!

## ✨ Core Features

- **☁️ Cloud Sync**: Support syncing multiple saves to the cloud for cross-device backup.
- **⚡ Smart Path Detection**: Automatically recognizes save paths and adapts if the game directory moves.
- **📦 One-Click Backup**: Supports quick backups with optional notes (e.g., "Before Boss", "Route A Clear").
- **↩️ Safe Restore**: Restore saves to any previous state at any time.
- **🚫 Restore Exclusions**: Exclude specific files during restore (e.g., global settings, read text history, graphics settings).
- **📂 Portable Design**: Backup files support moving with the game directory; supports relative paths.
- **📤 Import/Export**: Support importing/exporting save path configurations and external ZIP backup packages.
- **🌍 Global Config**: Support exporting/importing all configurations for easy backup across machines.
- **🧹 Auto Cleanup**: Automatically cleans up residual empty folders when deleting the last backup.

## 🆕 What's added in this fork (2.0.4)

Everything from the original plugin is kept; the following was added on top of it.

### 🎮 Fullscreen mode
- Dedicated menus for Playnite **Fullscreen** mode, designed for controller use (D-pad to navigate, confirm, back) instead of the Desktop window.
- Quick backup, restore, delete backup, save locations, per-game options, game matching and global settings, all inside the Fullscreen UI.
- Two-pane layout: list on the left, **details panel** on the right, and on-screen **button prompts** at the bottom.
- Controller buttons work (read directly through XInput, so Xbox-compatible pads and Steam Input work): **A** select, **B** back, **X** / **Y** context actions (for example delete or search; the prompt shows what each does) and **LB / RB** jump through long lists. D-pad and sticks navigate.
- Built-in **file and folder browser**, so the Windows file dialogs are not needed, with **quick-access shortcuts** (Desktop, Downloads, Documents, Pictures, Music, Videos, AppData\Local, AppData\LocalLow and AppData\Roaming).
- Moving between menus no longer flickers: one window is reused and only its content changes.
- **Backups**: restore, delete (X), more actions (Y): force restore, edit note, re-upload to cloud.
- **Save locations** and **Restore exclusions** can be edited in Fullscreen, as well as per-game options and per-game backup folder.
- **Game matching** lists the save configurations with the game each one is linked to (filter: matched / not matched / all, search with Playnite's virtual keyboard). The full game list only appears when you choose *Change association*.
- Not available in Fullscreen yet: cloud service setup (Rclone wizard) and global export/import. Use Desktop mode for those.
- Controller buttons are read through XInput only; pads that are not XInput-compatible need Steam Input or a wrapper.

### 🔌 Integration with themes and other extensions
- Custom element for Fullscreen themes: `<ContentControl x:Name="SaveManager_GameButton"/>`.
- URI actions: `playnite://savemanager/open/<gameId>`, `playnite://savemanager/backup/<gameId>`, `playnite://savemanager/restore/<gameId>` (restore asks for confirmation).
- Public helpers on the plugin: `HasSaveConfig`, `HasBackups`, `IsBackupRunning`.

### ⚡ Performance and safety
- Automatic backup after a game exits now runs in the **background**, so Playnite no longer freezes with large save folders.
- Manual backups show **real progress** and can be **cancelled**.
- Backups are written to a temporary file first; a failure or cancel never destroys the previous backup.
- **Free disk space** is checked before backup and restore.
- Restore refuses paths that point outside the save folder (protection against malicious ZIP files).

### 🕒 Scheduled backups
- Create **several schedules**: daily, weekly (choose the days) or monthly (choose the day), each at a chosen time (for example every Sunday at 03:00, every day at 22:00, the 1st of each month, weekends only).
- Choose which games each schedule includes (default: all games with saves) and whether the backups are uploaded to the cloud.
- Runs while Playnite is open; a run that was missed while Playnite was closed is done at the next start. Games that are running are skipped.
- Desktop: **Playnite Settings → Extensions → Save Manager → Backup schedules** (a normal editor with day checkboxes, time and game selection). Fullscreen: **Extensions → Save Manager → Backup schedules** (controller-friendly menu).

### ☁️ Cloud backups deleted while offline
- If you delete a backup while the cloud is unreachable, only the local copy is removed. The extension now **remembers it** and, when the cloud is reachable again, asks: *a backup of {game} was found in the cloud that no longer has an association or local backup — delete it or keep it?*

### 🗂️ Profiles
- Back up folders and files that do **not** belong to a game (for example emulator settings). Turn it on in the extension settings (**Enable profiles**).
- The **Profiles** entry appears right below *Game Matching* in the Extensions menu (Desktop and Fullscreen).
- A profile can have many folders and files, its own restore exclusions, ignore patterns and number of backups to keep. It opens in the same *Manage saves* window as a game.
- Backups are stored in `Backups/Profiles/{ProfileName}/`, and they sync to the cloud like game backups.
- Schedules can include **no profiles, all profiles or only chosen profiles**, and can be limited to profiles only.

### 🚫 Ignore by name
- In the extension settings, add names such as `remote`, `cache` or `*.log` once and they are skipped in every backup, instead of setting them per path. They are also kept when restoring.
- Each rule has a **scope**: all games, all profiles, all games and profiles, or one specific profile (in Desktop and Fullscreen). Rules created before this option keep applying to games and profiles.

### 🔣 More path variables
- Besides `{GameDir}` and `{EmulatorDir}`, paths now support `{PlayniteDir}`, `{PlayniteData}`, `%LOCALAPPDATA%`, `%APPDATA%`, `%PROGRAMDATA%`, `%PUBLIC%`, `%DOCUMENTS%`, `%SAVEDGAMES%`, `%LOCALLOW%`, `%DESKTOP%`, `%PROGRAMFILES%`, `%PROGRAMFILES(X86)%`, `%USERPROFILE%` and any other Windows environment variable. The most specific variable is chosen automatically when you pick a folder.

### 📣 Notifications and offline behavior
- Every scheduled run sends a Playnite notification when it **starts** and when it **ends**, with the time it took, how many backups were created, failed or skipped, and how many files were uploaded or failed.
- If the cloud is unreachable, the backup is still made locally. The extension **remembers** backups that were not uploaded and uploads them as soon as the connection is back (it checks at startup, after other uploads and every 10 minutes), with notifications.
- A cloud backup that was deleted locally while offline no longer opens a window by itself: you get a **notification**, and the delete/keep question only appears when you click it.

### 🎯 Per-game settings
In Desktop mode these are in the **Manage Saves** window, section *Game backup options* (saved with *Save configuration*). In Fullscreen they are in the game menu.
- **Auto backup**: use global setting / on / off, per game.
- **Number of auto backups to keep**, per game.
- **Ignore patterns** (`*` and `?`, e.g. `*.log`, `cache`, `shadercache`). Ignored files are also preserved when restoring.

### 🐞 Game Matching fix
- The list of games was silently limited to 100 entries; it now shows the whole library (virtualized) and has a **Refresh game list** button.
- The *matched / not matched* counters in the status line were swapped; fixed.

### 🖥️ Desktop windows
- Larger windows, a scrollbar in *Manage saves*, and light text on the extension's screens.
- **Fixed shortcuts in the file and folder dialogs** (Desktop, Downloads, Documents, Pictures, Music, Videos, AppData\Local, AppData\LocalLow, AppData\Roaming) to reach distant locations faster. They are used wherever you pick save paths, restore exclusions and backup folders.
- Every option in the extension settings now has a **tooltip**.

### 🔎 Backups found in the folders
- Backup `.zip` files that exist in a game's backup folder (the ConfigId folder or an old folder named with the game id) but were missing from the list are now **found and listed**, reading the settings stored inside each zip. This runs when Playnite starts and when you open a game's saves. They are treated as manual backups, so automatic cleanup never deletes them.

### 🏷️ Status tags (optional)
- `[SV]-Config`: the game has save paths configured.
- `[SV]-Backup`: the game has at least one backup.
- Disabled by default. Only these two tags are ever added or removed; your own tags are not touched.

### 🚀 Startup
- New option to run the startup config sync **in the background**, so Playnite opens without waiting for the cloud.

### ☁️ Cloud
- New **Dropbox** provider (through Rclone).

### 🌍 Localization
- Remaining hard-coded Chinese texts were moved to the language files, so English no longer shows Chinese strings.
- New **Brazilian Portuguese (pt_BR)** translation.
- Other bug fixes: `ShowSidebarButton` is now loaded from the saved settings, and importing the global config / deleting all data no longer leaves the cloud manager with a stale backup service.

## 📸 Screenshots

### Main Interface
![Main Interface Desktop](doc/img/Main_Interface_Desktop.png)

![Main Interface Fullscreen](doc/img/Main_Interface_Fullscreen.png)

### Context Menu
![Context Menu Desktop](doc/img/Context_Menu_Desktop.png)

### Game Matching
![Game Matching Desktop](doc/img/Game_Matching_Desktop.png)

![Game Matching Fullscrenn](doc/img/Game_Matching_Fullscreen.png)

### Backup Schedules
![Backup Schedule Desktop](doc/img/Backup_Schedules_Desktop.png)

![Backup Schedule Fullscreen](doc/img/Backup_Schedules_Fullscreen.png)

### Profiles
![Profiles Desktop](doc/img/Profiles_Desktop.png)

![Profiles Fullscreen](doc/img/Profiles_Fullscreen.png)

### Settings
![Settings Desktop](doc/img/Settings_Desktop.png)

![Settings Fullscreen](doc/img/Settings_Fullscreen.png)

## 📖 User Guide

### 1. Configure Save Path

1. Select a game, right-click **"SaveManager"** → **"Manage Saves"**.
2. Click **"📁 Add Folder"** or **"📄 Add File"**.
3. Select your game archive location (usually `Documents\GameName` or the `Save` folder under the game installation directory). The plugin will automatically detect and optimize the path:
   - `%USERPROFILE%`: User profile folder, covering `Documents`, `AppData`, etc.
   - `{GameDir}`: The installation directory of the game.
   - `{EmulatorDir}`: The installation directory of the emulator used by the game.
   - More variables are listed in [More path variables](#-more-path-variables). The file dialogs have fixed shortcuts to Desktop, Downloads, Documents, Pictures, Music, Videos and the AppData folders.

### 2. Create Backup

- **Method A**: Click the **"📦 Create Backup"** button in the Manager interface.
- **Method B**: Right-click a game in the Playnite list → **"SaveManager"** → **"Quick Backup"**.

### 3. Restore Save

1. In the Manager interface, select the backup you want to restore from the list.
2. Click the **"↩️ Restore"** button.
3. Confirm overwriting.

Or use the context menu:
- Right-click game → **"SaveManager"** → **"Restore Backup"** → Select one from the last 9 backups.

### 4. Restore Exclusions (Advanced)

If you wish to **keep** certain local settings when restoring a save (e.g., resolution, key bindings, visual novel read history):

1. Find the **"🚫 Restore Exclusions"** area below "Save Path Configuration".
2. Click **"📁 Add Folder"** or **"📄 Add File"**.
3. Select the files you want to protect (e.g., `config.ini`, `global.dat`, `system.sav`).
4. These files will remain in their current state and will not be overwritten by old files in the backup during any future restore.

### 5. Other Features

- **Edit Note**: Want to change the note after backing up? Click the **"✏️"** button in the list.
- **Import/Export Config**: Share your configuration with friends using the **"📥/📤"** buttons at the bottom of the interface.
- **Global Management**: Perform global import/export and open the plugin data directory in **Playnite Settings** → **Extensions** → **Save Manager**.

## 🛠️ Installation
### Install this fork (manual)
1. Download the latest `.pext` plugin file from this fork's [Releases](../../releases).
2. Drag and drop it into the Playnite window or go to **Add-ons** -> **Install from file**.
3. Restart Playnite.

## ☁️ Cloud Sync Guide

This plugin uses **Rclone** to implement cloud backup synchronization.

1. **Enable**: Check **"Enable Cloud Sync"** in the **"Cloud Sync"** tab of the plugin settings.
2. **Configure**: Click the cloud service provider dropdown, select the cloud service type, and then click **"Configure Cloud Service"** to start the wizard and authorize the cloud service to Rclone. It will automatically initialize cloud sync and prompt for the first push (which may take a long time).
3. **Verify Connection**: Click the **"Test Connection"** button to verify if cloud sync is configured successfully and to get the last sync time from the cloud service.
4. **Verify Cloud Backup Availability**: Cloud sync is currently experimental. Issues may occur with uploading and deleting backups. Click the **"Verify Cloud Backups"** button to check if all backup files in the current configuration are available in the cloud.

## ⚙️ Other Settings Options

Go to **Playnite Settings** → **Extensions** → **Save Manager**:

- **Auto backup when game stops**: Automatically create a backup when the game exits.
- **Max backup count**: Maximum number of backups per game (0 = unlimited).
- **Auto-backup Windows Notification**: Detailed Windows notification after background auto-backup completes.
- **Global Management**: Supports exporting/importing full ZIP packages containing configurations and backups.
- **Game Matching**: When importing from cloud backup, configure which local games the cloud game saves rely on.
- **Run startup sync in the background** *(fork)*: Playnite starts without waiting for the cloud config sync.
- **Add status tags** *(fork)*: adds `[SV]-Config` and `[SV]-Backup` tags to games.
- **Enable profiles** *(fork)*: shows the Profiles entry below Game Matching.
- **Ignore by name** *(fork)*: names of files/folders skipped in backups, with the scope where each rule applies.
- **Sync Config Before Game Start**: Will pull the SaveManager configuration from the cloud before the game starts, and check if there are newer backups in the cloud.
  - **Note**: Enabling this feature will increase game startup time. Restoring backups requires waiting for background uploads to complete, otherwise, it may unconditionally pull the latest save from the cloud or cause save conflicts.
- **Version Tracking**: When enabled, records the CRC32 checksum of each save as version information, providing a basis for automatically resolving save conflicts in the future.
  - Highly recommended if you plan to use cloud sync features.

## 🌐 Localization

The plugin supports multiple languages:
- **English** (en_US)
- **Simplified Chinese** (zh_CN)
- **Brazilian Portuguese** (pt_BR) *(added in this fork)*

The language will automatically switch based on Playnite settings.

## 📁 File Structure

```
%AppData%\Playnite\ExtensionsData\SaveManager\
├── config.json       # Configuration of save paths and backup records for all games
├── settings.json     # Global plugin settings (auto backup, etc.)
├── Tools\            # Tools directory
│   ├── rclone.exe    # rclone executable (for cloud sync)
│   └── rclone.conf   # rclone configuration file
└── Backups\          # Backup data set
    └── {ConfigId}\
        ├── Backup_YYYYMMDD_HHMMSS.zip
        └── ...
```

## 🙏 Acknowledgments

- **Jurangren**: [https://github.com/Jurangren/save-manager](https://github.com/Jurangren/save-manager) - Author of the original Save Manager, on which this fork is based.
- **Playnite**: [https://playnite.link/](https://playnite.link/) - An excellent open-source game launcher.
- **Rclone**: [https://rclone.org/](https://rclone.org/) - An excellent open-source cloud sync tool.
- **SaveTracker**: [https://github.com/KrachDev/SaveTracker](https://github.com/KrachDev/SaveTracker) - Provided valuable reference and inspiration for the implementation of cloud sync features.

## 🤝 Contribution

Contributions are welcome! You can:
- Report bugs or suggest features in [Issues](../../issues).
- Submit Pull Requests.
- Help translate into other languages.

## 📄 License

This project is licensed under the AGPL3.0 License.
---

*Made with ❤️ for Playnite gamers*
