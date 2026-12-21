using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Playnite.SDK;
using Playnite.SDK.Controls;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using SaveManager.Fullscreen;
using SaveManager.Models;
using SaveManager.Services;

namespace SaveManager
{
    public partial class SaveManagerPlugin
    {
        private const string ConfigTag = "[SV]-Config";
        private const string BackupTag = "[SV]-Backup";
        private int tagSyncPending;

        private bool IsFullscreen => PlayniteApi.ApplicationInfo.Mode == ApplicationMode.Fullscreen;

        private static string L(string key) => ResourceProvider.GetString("LOCSaveManager" + key);

        private void InitializeExtras()
        {
            backupService.DataChanged += QueueTagSync;

            // Temas: <ContentControl x:Name="SaveManager_GameButton"/>
            AddCustomElementSupport(new AddCustomElementSupportArgs
            {
                SourceName = "SaveManager",
                ElementList = new List<string> { "GameButton" }
            });

            // Temas e outras extensões: playnite://savemanager/{open|backup|restore}/{gameId}
            PlayniteApi.UriHandler.RegisterSource("savemanager", OnUri);
        }

        #region API pública

        public bool HasSaveConfig(Guid gameId) => backupService.GetGameConfig(gameId)?.SavePaths?.Count > 0;

        public bool HasBackups(Guid gameId) => backupService.GetBackups(gameId).Count > 0;

        public bool IsBackupRunning => backupService.IsBusy;

        private void OnUri(PlayniteUriEventArgs args)
        {
            if (args.Arguments == null || args.Arguments.Length < 2 || !Guid.TryParse(args.Arguments[1], out var id)) return;
            var game = PlayniteApi.Database.Games.Get(id);
            if (game == null) return;

            switch (args.Arguments[0].ToLowerInvariant())
            {
                case "open": OpenSaveManager(game); break;
                case "backup": QuickBackup(game); break;
                case "restore": QuickRestore(game); break; // pede confirmação
            }
        }

        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            return args.Name == "GameButton" ? new ThemeButton(this) : null;
        }

        private class ThemeButton : PluginUserControl
        {
            public ThemeButton(SaveManagerPlugin plugin)
            {
                var button = new Button { Content = "Save Manager" };
                button.Click += (s, e) => { if (GameContext != null) plugin.OpenSaveManager(GameContext); };
                Content = button;
            }
        }

        #endregion

        #region Tags

        public void QueueTagSync()
        {
            if (!settings.EnableStatusTags || Interlocked.Exchange(ref tagSyncPending, 1) == 1) return;
            PlayniteApi.MainView.UIDispatcher.BeginInvoke(new Action(SyncTags));
        }

        private void SyncTags()
        {
            Interlocked.Exchange(ref tagSyncPending, 0);
            try
            {
                var configTag = PlayniteApi.Database.Tags.Add(ConfigTag).Id;
                var backupTag = PlayniteApi.Database.Tags.Add(BackupTag).Id;
                using (PlayniteApi.Database.BufferedUpdate())
                {
                    foreach (var game in PlayniteApi.Database.Games.ToList())
                    {
                        var tags = game.TagIds == null ? new List<Guid>() : new List<Guid>(game.TagIds);
                        var changed = SetTag(tags, configTag, HasSaveConfig(game.Id));
                        changed |= SetTag(tags, backupTag, HasBackups(game.Id));
                        if (!changed) continue;
                        game.TagIds = tags;
                        PlayniteApi.Database.Games.Update(game);
                    }
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to update status tags");
            }
        }

        private static bool SetTag(List<Guid> tags, Guid tag, bool wanted)
        {
            if (tags.Contains(tag) == wanted) return false;
            if (wanted) tags.Add(tag); else tags.Remove(tag);
            return true;
        }

        #endregion

        #region Backup com progresso e sincronização adiada

        private SaveBackup CreateBackupWithProgress(Game game, string note)
        {
            SaveBackup backup = null;
            Exception error = null;
            var cancelled = false;

            PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                progress.IsIndeterminate = false;
                try
                {
                    backup = backupService.CreateBackup(game.Id, game.Name, note, false, (file, done, total) =>
                    {
                        progress.ProgressMaxValue = total;
                        progress.CurrentProgressValue = done;
                        progress.Text = $"{L("MsgCreatingBackup")}\n{done}/{total} ({done * 100 / total}%)\n{file}";
                    }, progress.CancelToken);
                }
                catch (OperationCanceledException) { cancelled = true; }
                catch (Exception ex) { error = ex; }
            }, new GlobalProgressOptions(L("MsgCreatingBackup"), true) { IsIndeterminate = false });

            if (error != null) throw new InvalidOperationException(error.Message, error);
            return cancelled ? null : backup;
        }

        private void SyncConfigDeferred()
        {
            backgroundTaskManager.RunTask("DeferredConfigSync", async () =>
            {
                var result = await cloudSyncManager.SyncConfigFromCloudAsync();
                if (!result.Success)
                {
                    PlayniteApi.Notifications.Add(new NotificationMessage("SaveManager_DeferredSync",
                        string.Format(L("MsgConfigSyncFailed"), result.ErrorMessage), NotificationType.Error));
                }
                else if (result.NewConfigIds.Count > 0)
                {
                    var ids = result.NewConfigIds;
                    PlayniteApi.Notifications.Add(new NotificationMessage("SaveManager_NewConfigs",
                        string.Format(L("MsgNewConfigs"), ids.Count), NotificationType.Info,
                        () => ShowGameMatchingDialogForNewConfigs(ids)));
                }
            });
        }

        #endregion

        #region Menus Fullscreen

        private class Entry
        {
            public string Text;
            public Action Run;
            public Entry(string text, Action run) { Text = text; Run = run; }
        }

        /// <summary>Mostra o menu repetidamente até o usuário voltar.</summary>
        private void RunMenu(string title, Func<List<Entry>> build)
        {
            var selected = 1;
            while (true)
            {
                var entries = build();
                entries.Insert(0, new Entry("← " + L("Back"), null));
                var index = FullscreenMenu.Show(PlayniteApi, title, entries.Select(e => e.Text).ToList(), selected);
                if (index <= 0) return;
                selected = index;
                try { entries[index].Run(); }
                catch (Exception ex)
                {
                    logger.Error(ex, "Save Manager menu action failed");
                    PlayniteApi.Dialogs.ShowErrorMessage(ex.Message, "Save Manager");
                }
            }
        }

        private bool Confirm(string text) =>
            FullscreenMenu.Show(PlayniteApi, text, new[] { L("BtnCancel"), L("Confirm") }) == 1;

        private void ShowFullscreenGameMenu(Game game)
        {
            RunMenu(game.Name, () => new List<Entry>
            {
                new Entry(L("MenuQuickBackup"), () => QuickBackup(game)),
                new Entry(L("MenuRestoreBackup"), () => ShowBackupList(game, false)),
                new Entry(L("DeleteBackup"), () => ShowBackupList(game, true)),
                new Entry(L("SaveLocations"), () => ShowSaveLocations(game)),
                new Entry(L("GameOptions"), () => ShowGameOptions(game)),
                new Entry(L("LinkConfig"), () => ShowLinkConfig(game))
            });
        }

        private void ShowBackupList(Game game, bool delete)
        {
            RunMenu(delete ? L("DeleteBackup") : L("MenuRestoreBackup"), () =>
                backupService.GetBackups(game.Id).Where(b => b.Name != "Latest").Select(backup =>
                {
                    backup.FullPath = backupService.GetFullBackupPath(backup.BackupFilePath);
                    var name = string.IsNullOrEmpty(backup.Description) ? backup.Name : backup.Description;
                    var text = $"{(backup.IsLocalFileExists ? "" : "☁️ ")}{name}  •  {backup.FormattedDate}  •  {backup.FormattedSize}";
                    return new Entry(text, () =>
                    {
                        if (!delete)
                        {
                            RestoreSpecificBackup(game, backup);
                        }
                        else if (Confirm($"{L("DeleteBackup")}: {name}?"))
                        {
                            backupService.DeleteBackup(backup);
                            if (settings.CloudSyncEnabled) RunBackgroundCloudSync(backup, game.Name, false);
                        }
                    });
                }).ToList());
        }

        private void ShowSaveLocations(Game game)
        {
            RunMenu(L("SaveLocations"), () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("+ " + L("AddFolder"), () => AddSavePath(game, true)),
                    new Entry("+ " + L("AddFile"), () => AddSavePath(game, false))
                };
                var config = backupService.GetGameConfig(game.Id);
                if (config != null)
                {
                    entries.AddRange(config.SavePaths.ToList().Select(path => new Entry("✕ " + path.Path, () =>
                    {
                        if (!Confirm($"{L("Remove")}: {path.Path}?")) return;
                        config.SavePaths.Remove(path);
                        backupService.SaveGameConfig(config);
                    })));
                }
                return entries;
            });
        }

        private void AddSavePath(Game game, bool folder)
        {
            var path = BrowsePath(folder, game.InstallDirectory);
            if (path == null) return;

            var config = backupService.GetOrCreateGameConfig(game.Id, game.Name);
            var stored = PathHelper.ConvertToStoragePath(path, game.InstallDirectory, backupService.GetEmulatorDirectory(game.Id), true);
            if (config.SavePaths.Any(p => string.Equals(p.Path, stored, StringComparison.OrdinalIgnoreCase))) return;
            config.SavePaths.Add(new SavePath { Path = stored, IsDirectory = folder });
            backupService.SaveGameConfig(config);
        }

        /// <summary>Seletor de arquivos/pastas navegável por controle. Retorna null se cancelado.</summary>
        private string BrowsePath(bool folder, string start)
        {
            var current = !string.IsNullOrEmpty(start) && Directory.Exists(start) ? Path.GetFullPath(start) : null;
            while (true)
            {
                var texts = new List<string> { "✕ " + L("BtnCancel") };
                var values = new List<string> { null };
                if (current == null)
                {
                    foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                    {
                        texts.Add("💽 " + drive.Name);
                        values.Add(drive.Name);
                    }
                }
                else
                {
                    if (folder) { texts.Add("✔ " + L("SelectThisFolder")); values.Add("."); }
                    texts.Add("⬆ .."); values.Add("..");
                    try
                    {
                        foreach (var dir in Directory.GetDirectories(current))
                        {
                            texts.Add("📁 " + Path.GetFileName(dir));
                            values.Add(dir);
                        }
                        if (!folder)
                        {
                            foreach (var file in Directory.GetFiles(current))
                            {
                                texts.Add("📄 " + Path.GetFileName(file));
                                values.Add(file);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.Warn(ex, $"Cannot list {current}");
                    }
                }

                var index = FullscreenMenu.Show(PlayniteApi, current ?? L("SelectDrive"), texts);
                if (index == 0) return null;
                if (index < 0 || values[index] == "..")
                {
                    // Voltar sobe um nível; na lista de discos, cancela.
                    if (current == null) return null;
                    current = Directory.GetParent(current)?.FullName;
                }
                else if (values[index] == ".") return current;
                else if (current != null && !folder && File.Exists(values[index])) return values[index];
                else current = values[index];
            }
        }

        private void ShowGameOptions(Game game)
        {
            var presets = new[] { "*.log", "*.tmp", "logs", "cache", "shadercache" };
            RunMenu($"{L("GameOptions")} — {game.Name}", () =>
            {
                var config = backupService.GetOrCreateGameConfig(game.Id, game.Name);
                if (config.BackupExcludePatterns == null) config.BackupExcludePatterns = new List<string>();

                var auto = config.AutoBackupOverride.HasValue ? OnOff(config.AutoBackupOverride.Value) : L("UseGlobal");
                var max = config.MaxAutoBackupOverride?.ToString() ?? L("UseGlobal");
                var entries = new List<Entry>
                {
                    new Entry($"{L("AutoBackup")}: {auto}", () =>
                    {
                        config.AutoBackupOverride = !config.AutoBackupOverride.HasValue ? true
                            : config.AutoBackupOverride.Value ? false : (bool?)null;
                        backupService.SaveGameConfig(config);
                    }),
                    new Entry($"{L("MaxBackups")}: {max}", () =>
                    {
                        var values = new int?[] { null, 0, 3, 5, 10, 20 };
                        config.MaxAutoBackupOverride = values[(Array.IndexOf(values, config.MaxAutoBackupOverride) + 1) % values.Length];
                        backupService.SaveGameConfig(config);
                    })
                };

                entries.AddRange(presets.Union(config.BackupExcludePatterns).Select(pattern =>
                    new Entry($"{L("Ignore")} {pattern}: {OnOff(config.BackupExcludePatterns.Contains(pattern))}", () =>
                    {
                        if (!config.BackupExcludePatterns.Remove(pattern)) config.BackupExcludePatterns.Add(pattern);
                        backupService.SaveGameConfig(config);
                    })));

                entries.Add(new Entry("+ " + L("AddPattern"), () =>
                {
                    var input = PlayniteApi.Dialogs.SelectString(L("PatternHelp"), L("AddPattern"), "");
                    if (!input.Result || string.IsNullOrWhiteSpace(input.SelectedString)) return;
                    config.BackupExcludePatterns.Add(input.SelectedString.Trim());
                    backupService.SaveGameConfig(config);
                }));
                return entries;
            });
        }

        private static string OnOff(bool value) => value ? L("On") : L("Off");

        /// <summary>Lista completa da biblioteca, sem limite, para associar saves a um jogo.</summary>
        private void ShowFullscreenMatching()
        {
            RunMenu(L("GameMatching"), () => PlayniteApi.Database.Games
                .OrderBy(g => g.Name)
                .Select(g => new Entry((HasSaveConfig(g.Id) ? "✓ " : "") + g.Name, () => ShowLinkConfig(g)))
                .ToList());
        }

        private void ShowLinkConfig(Game game)
        {
            RunMenu($"{L("LinkConfig")} — {game.Name}", () => backupService.GetAllGameConfigs()
                .OrderBy(c => c.GameName)
                .Select(target => new Entry((target.ContainsGameId(game.Id) ? "✓ " : "") + target.GameName, () =>
                {
                    if (!Confirm($"{L("LinkConfig")}: {target.GameName} → {game.Name}?")) return;
                    foreach (var other in backupService.GetAllGameConfigs().Where(c => c.ConfigId != target.ConfigId && c.ContainsGameId(game.Id)))
                    {
                        other.RemoveGameId(game.Id);
                        if (!other.ExcludedGameIds.Contains(game.Id)) other.ExcludedGameIds.Add(game.Id);
                    }
                    target.ExcludedGameIds.Remove(game.Id);
                    target.AddGameId(game.Id);
                    backupService.SaveAllConfigs();
                })).ToList());
        }

        private Entry Toggle(string key, bool value, Action<bool> set) =>
            new Entry($"{L(key)}: {OnOff(value)}", () =>
            {
                set(!value);
                settings.SaveLocalSettings();
                QueueTagSync();
            });

        private void ShowFullscreenSettings()
        {
            RunMenu(L("Settings"), () => new List<Entry>
            {
                Toggle("AutoBackup", settings.AutoBackupOnGameExit, v => settings.AutoBackupOnGameExit = v),
                new Entry($"{L("MaxBackups")}: {settings.MaxAutoBackupCount}", () =>
                {
                    var values = new[] { 0, 3, 5, 10, 20 };
                    settings.MaxAutoBackupCount = values[(Array.IndexOf(values, settings.MaxAutoBackupCount) + 1) % values.Length];
                    settings.SaveLocalSettings();
                }),
                Toggle("SettingShowAutoBackupNotification", settings.ShowAutoBackupNotification, v => settings.ShowAutoBackupNotification = v),
                Toggle("EnableStatusTags", settings.EnableStatusTags, v => settings.EnableStatusTags = v),
                Toggle("EnableCloudSync", settings.CloudSyncEnabled, v => settings.CloudSyncEnabled = v),
                new Entry($"{L("CloudProvider")} {CloudProviderHelper.GetDisplayName((CloudProvider)settings.CloudProvider)}", () =>
                {
                    settings.CloudProvider = (settings.CloudProvider + 1) % Enum.GetValues(typeof(CloudProvider)).Length;
                    settings.SaveLocalSettings();
                }),
                Toggle("RealtimeSync", settings.RealtimeSyncEnabled, v => settings.RealtimeSyncEnabled = v),
                Toggle("SyncConfigOnApplicationStart", settings.SyncConfigOnApplicationStart, v => settings.SyncConfigOnApplicationStart = v),
                Toggle("SyncConfigInBackground", settings.SyncConfigInBackground, v => settings.SyncConfigInBackground = v),
                Toggle("RestoreOnGameReinstall", settings.RestoreOnGameReinstall, v => settings.RestoreOnGameReinstall = v),
                new Entry($"{L("BackupFolder")}: {backupService.BackupsPath}", () =>
                {
                    var path = BrowsePath(true, backupService.BackupsPath);
                    if (path == null || !TryChangeGlobalBackupPath(settings.CustomBackupPath, path)) return;
                    settings.CustomBackupPath = path;
                    settings.SaveLocalSettings();
                })
            });
        }

        #endregion
    }
}
