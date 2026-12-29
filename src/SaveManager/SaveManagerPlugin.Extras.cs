using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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
        private Timer scheduleTimer;
        private int scheduleBusy;
        private int pendingDeletionsBusy;
        private int pendingUploadsBusy;
        private DateTime lastPendingUploadRetry = DateTime.MinValue;
        private readonly HashSet<string> notifiedOrphans = new HashSet<string>();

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

        /// <summary>Chamado em OnApplicationStarted: agendador e pendências da nuvem.</summary>
        private void StartBackgroundFeatures()
        {
            scheduleTimer = new Timer(_ => PlayniteApi.MainView.UIDispatcher.BeginInvoke(new Action(CheckSchedules)), null,
                TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(30));

            if (settings.CloudSyncEnabled)
            {
                backgroundTaskManager.RunTask("PendingCloudDeletions", async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(20)); // deixa a inicialização e a sincronização terminarem
                    await ProcessPendingUploadsAsync();
                    await ProcessPendingCloudDeletionsAsync();
                });
            }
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

        #region Backups na nuvem apagados offline

        /// <summary>
        /// Backups apagados no PC enquanto a nuvem estava inacessível: quando a nuvem voltar,
        /// pergunta se o arquivo órfão deve ser apagado ou mantido.
        /// </summary>
        internal async Task ProcessPendingCloudDeletionsAsync()
        {
            if (cloudSyncManager == null || !settings.CloudSyncEnabled) return;
            if (Interlocked.Exchange(ref pendingDeletionsBusy, 1) == 1) return;

            try
            {
                var pending = cloudSyncManager.PendingDeletions.GetAll();
                if (pending.Count == 0) return;

                var provider = (CloudProvider)settings.CloudProvider;
                if (!await rcloneService.TestConnectionAsync(provider)) return; // continua pendente

                foreach (var entry in pending)
                {
                    var remotePath = cloudSyncManager.GetRemoteBackupPath(entry.ConfigId, entry.BackupFileName);
                    var exists = await rcloneService.RemoteFileExistsAsync(remotePath, provider);
                    if (exists == null) continue;               // não deu para saber: tenta de novo depois
                    if (exists == false)                        // já não existe na nuvem
                    {
                        cloudSyncManager.PendingDeletions.Remove(entry);
                        continue;
                    }

                    // O backup foi recriado/atualizado localmente (mesmo arquivo na lista ou em disco): não é órfão.
                    if (backupService.GetBackupsByConfigId(entry.ConfigId).Any(b => Path.GetFileName(b.BackupFilePath) == entry.BackupFileName)
                        || File.Exists(Path.Combine(backupService.GetGameBackupDirectory(entry.ConfigId), entry.BackupFileName))
                        || cloudSyncManager.PendingUploads.GetAll().Any(u => u.ConfigId == entry.ConfigId && u.BackupFileName == entry.BackupFileName))
                    {
                        cloudSyncManager.PendingDeletions.Remove(entry);
                        continue;
                    }

                    // Sem janela: só uma notificação. A pergunta aparece quando o usuário clicar nela.
                    var key = $"{entry.ConfigId}/{entry.BackupFileName}";
                    if (!notifiedOrphans.Add(key)) continue;
                    var captured = entry;
                    PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_Orphan_{key}",
                        string.Format(L("MsgOrphanCloudNotification"), entry.GameName, entry.BackupName, entry.DeletedAt.ToString("g")),
                        NotificationType.Info,
                        () => ResolveOrphanCloudBackup(captured, key)));
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to process pending cloud deletions");
            }
            finally
            {
                Interlocked.Exchange(ref pendingDeletionsBusy, 0);
            }
        }

        /// <summary>Executado ao clicar na notificação: pergunta se apaga ou mantém o backup órfão da nuvem.</summary>
        private void ResolveOrphanCloudBackup(PendingCloudDeletion entry, string key)
        {
            var delete = AskDeleteOrphanCloudBackup(entry);
            PlayniteApi.Notifications.Remove($"SaveManager_Orphan_{key}");

            if (!delete)
            {
                cloudSyncManager.PendingDeletions.Remove(entry); // mantido: não pergunta de novo
                notifiedOrphans.Remove(key);
                return;
            }

            backgroundTaskManager.RunTask("OrphanCloudBackupDelete", async () =>
            {
                var provider = (CloudProvider)settings.CloudProvider;
                var remotePath = cloudSyncManager.GetRemoteBackupPath(entry.ConfigId, entry.BackupFileName);
                if (await rcloneService.DeleteRemoteFileAsync(remotePath, provider))
                {
                    cloudSyncManager.PendingDeletions.Remove(entry);
                    await cloudSyncManager.UploadConfigToCloudAsync();
                    PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_OrphanDone_{Guid.NewGuid()}",
                        string.Format(L("MsgOrphanDeleted"), entry.GameName, entry.BackupName), NotificationType.Info));
                }
                else
                {
                    notifiedOrphans.Remove(key); // tenta de novo na próxima verificação
                    PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_OrphanFail_{Guid.NewGuid()}",
                        string.Format(L("MsgOrphanDeleteFailed"), entry.GameName, entry.BackupName), NotificationType.Error));
                }
            });
        }

        private bool AskDeleteOrphanCloudBackup(PendingCloudDeletion entry)
        {
            var deleteOption = new MessageBoxOption(L("BtnDeleteFromCloud"), false, false);
            var keepOption = new MessageBoxOption(L("BtnKeepInCloud"), true, true);
            MessageBoxOption chosen = null;
            PlayniteApi.MainView.UIDispatcher.Invoke(() =>
            {
                chosen = PlayniteApi.Dialogs.ShowMessage(
                    string.Format(L("MsgOrphanCloudBackup"), entry.GameName, entry.BackupName),
                    L("TitleOrphanCloudBackup"),
                    MessageBoxImage.Question,
                    new List<MessageBoxOption> { deleteOption, keepOption });
            });
            return chosen == deleteOption;
        }

        #endregion

        #region Agendamento

        private void CheckSchedules()
        {
            if (Interlocked.Exchange(ref scheduleBusy, 1) == 1) return;
            try
            {
                var now = DateTime.Now;

                // A cada 10 minutos tenta enviar os backups feitos offline.
                if (settings.CloudSyncEnabled && cloudSyncManager != null && cloudSyncManager.PendingUploads.Count > 0
                    && now - lastPendingUploadRetry > TimeSpan.FromMinutes(10))
                {
                    lastPendingUploadRetry = now;
                    backgroundTaskManager.RunTask("PendingUploadsRetry", ProcessPendingUploadsAsync);
                }

                foreach (var schedule in (settings.BackupSchedules ?? new List<BackupSchedule>()).ToList())
                {
                    if (!schedule.IsDue(now)) continue;
                    schedule.LastRun = now;
                    settings.SaveLocalSettings();
                    var captured = schedule;
                    backgroundTaskManager.RunTask($"ScheduledBackup_{captured.Id}", () => RunScheduleAsync(captured));
                }
            }
            finally
            {
                Interlocked.Exchange(ref scheduleBusy, 0);
            }
        }

        /// <summary>Envia os backups que foram feitos offline (ou cujo envio falhou) quando a nuvem voltar.</summary>
        internal async Task ProcessPendingUploadsAsync()
        {
            if (cloudSyncManager == null || !settings.CloudSyncEnabled) return;
            if (cloudSyncManager.PendingUploads.Count == 0) return;
            if (Interlocked.Exchange(ref pendingUploadsBusy, 1) == 1) return;

            try
            {
                var provider = (CloudProvider)settings.CloudProvider;
                if (!await rcloneService.TestConnectionAsync(provider)) return; // continua offline

                var pending = cloudSyncManager.PendingUploads.GetAll();
                var started = DateTime.Now;
                PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_PendingUploadStart_{Guid.NewGuid()}",
                    string.Format(L("MsgPendingUploadStart"), pending.Count, started.ToString("T")), NotificationType.Info));

                int ok = 0, failed = 0, missing = 0;
                foreach (var entry in pending)
                {
                    var backup = backupService.GetBackupsByConfigId(entry.ConfigId)
                        .FirstOrDefault(b => Path.GetFileName(b.BackupFilePath) == entry.BackupFileName);
                    if (backup == null || !File.Exists(backupService.GetFullBackupPath(backup.BackupFilePath)))
                    {
                        cloudSyncManager.PendingUploads.Remove(entry.ConfigId, entry.BackupFileName);
                        missing++;
                        continue;
                    }

                    var name = backupService.GetConfigByConfigId(entry.ConfigId)?.GameName ?? entry.GameName;
                    if (await cloudSyncManager.UploadBackupToCloudAsync(backup, name)) ok++; else failed++;
                }

                var elapsed = DateTime.Now - started;
                PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_PendingUploadEnd_{Guid.NewGuid()}",
                    string.Format(L("MsgPendingUploadEnd"), DateTime.Now.ToString("T"), FormatElapsed(elapsed), ok, failed, missing),
                    failed > 0 ? NotificationType.Error : NotificationType.Info));
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to upload pending backups");
            }
            finally
            {
                Interlocked.Exchange(ref pendingUploadsBusy, 0);
            }
        }

        private static string FormatElapsed(TimeSpan elapsed) =>
            elapsed.TotalHours >= 1
                ? $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s"
                : $"{(int)elapsed.TotalMinutes}m {elapsed.Seconds}s";

        private class BackupTarget
        {
            public Guid Id;
            public string Name;
            public bool IsProfile;
            public Game Game;
        }

        private List<BackupTarget> ScheduleTargets(BackupSchedule schedule)
        {
            var targets = new List<BackupTarget>();
            if (schedule.IncludeGames)
            {
                targets.AddRange(PlayniteApi.Database.Games
                    .Where(g => HasSaveConfig(g.Id) && (schedule.GameIds.Count == 0 || schedule.GameIds.Contains(g.Id)))
                    .Select(g => new BackupTarget { Id = g.Id, Name = g.Name, Game = g }));
            }
            if (settings.EnableProfiles && schedule.ProfileMode != 0)
            {
                targets.AddRange(backupService.GetAllProfiles()
                    .Where(p => p.SavePaths.Count > 0 && (schedule.ProfileMode == 1 || schedule.ProfileIds.Contains(p.ConfigId)))
                    .Select(p => new BackupTarget { Id = p.ConfigId, Name = p.GameName, IsProfile = true }));
            }
            return targets;
        }

        private async Task RunScheduleAsync(BackupSchedule schedule)
        {
            var started = DateTime.Now;
            var targets = ScheduleTargets(schedule);
            int created = 0, failedBackups = 0, skipped = 0, uploadedOk = 0, uploadedFailed = 0;
            var cloud = settings.CloudSyncEnabled && cloudSyncManager != null;

            logger.Info($"Scheduled backup {schedule.TimeText} started: {targets.Count} item(s), cloud={cloud}, upload={schedule.UploadToCloud}");
            PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_ScheduleStart_{Guid.NewGuid()}",
                string.Format(L("MsgScheduleStartedAt"), schedule.TimeText, started.ToString("T"), targets.Count), NotificationType.Info));

            foreach (var target in targets)
            {
                // Não copia saves de um jogo em uso
                if (target.Game != null && (target.Game.IsRunning || target.Game.IsLaunching)) { skipped++; continue; }

                try
                {
                    var config = backupService.GetGameConfig(target.Id);
                    var note = string.Format(L("ScheduleBackupNote"), schedule.TimeText);
                    var backup = backupService.CreateBackup(target.Id, target.Name, note, true);
                    created++;
                    logger.Info($"Scheduled backup created for {target.Name}: {backup.Name}");

                    var deleted = backupService.CleanupOldAutoBackups(target.Id, config.MaxAutoBackupOverride ?? settings.MaxAutoBackupCount);
                    if (!cloud) continue;

                    foreach (var old in deleted) await cloudSyncManager.DeleteBackupFromCloudAsync(old, target.Name);

                    if (schedule.UploadToCloud)
                    {
                        // Se estiver offline, o envio fica registrado e é refeito quando a conexão voltar.
                        if (await cloudSyncManager.UploadBackupToCloudAsync(backup, target.Name)) uploadedOk++; else uploadedFailed++;
                        logger.Info($"Scheduled backup upload for {target.Name}: {(uploadedFailed == 0 ? "ok" : "ok/failed " + uploadedOk + "/" + uploadedFailed)}");
                    }
                }
                catch (Exception ex)
                {
                    failedBackups++;
                    logger.Error(ex, $"Scheduled backup failed for {target.Name}");
                }
            }

            var elapsed = DateTime.Now - started;
            var text = string.Format(L("MsgScheduleEndedAt"), schedule.TimeText, DateTime.Now.ToString("T"), FormatElapsed(elapsed),
                created, failedBackups, skipped);
            if (cloud && schedule.UploadToCloud)
            {
                text += "\n" + string.Format(L("MsgScheduleUploads"), uploadedOk, uploadedFailed);
                if (uploadedFailed > 0) text += "\n" + L("MsgUploadsWillRetry");
            }
            PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_ScheduleEnd_{Guid.NewGuid()}",
                text, failedBackups > 0 || uploadedFailed > 0 ? NotificationType.Error : NotificationType.Info));

            if (cloud)
            {
                await ProcessPendingUploadsAsync();
                await ProcessPendingCloudDeletionsAsync();
            }
        }

        internal CultureInfo UiCulture()
        {
            try { return new CultureInfo(PlayniteApi.ApplicationSettings.Language.Replace('_', '-')); }
            catch { return CultureInfo.InvariantCulture; }
        }

        internal string DescribeSchedule(BackupSchedule s)
        {
            var culture = UiCulture();
            string when;
            switch (s.Frequency)
            {
                case ScheduleFrequency.Weekly:
                    var days = s.Days.OrderBy(d => ((int)d + 6) % 7).Select(d => culture.DateTimeFormat.GetAbbreviatedDayName(d));
                    when = s.Days.Count == 0 ? L("ScheduleNoDays") : string.Join(", ", days);
                    break;
                case ScheduleFrequency.Monthly:
                    when = string.Format(L("ScheduleDayOfMonth"), s.DayOfMonth);
                    break;
                default:
                    when = L("ScheduleEveryDay");
                    break;
            }
            return $"{when} • {s.TimeText}";
        }

        private void ShowSchedules()
        {
            RunMenu(L("Schedules"), () => L("SchedulesHint"), () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("➕", L("NewSchedule"), "", L("NewScheduleDetail"), () =>
                    {
                        var created = new BackupSchedule { Frequency = ScheduleFrequency.Daily, Hour = 3, Minute = 0, LastRun = DateTime.Now };
                        settings.BackupSchedules.Add(created);
                        settings.SaveLocalSettings();
                        ShowScheduleEditor(created);
                    })
                };
                foreach (var s in settings.BackupSchedules)
                {
                    var schedule = s;
                    var games = schedule.GameIds.Count == 0 ? L("AllGamesWithSaves") : string.Format(L("NGames"), schedule.GameIds.Count);
                    entries.Add(new Entry("⏰", DescribeSchedule(schedule), OnOff(schedule.Enabled),
                        $"{L("Games")}: {games}\n{L("UploadToCloud")}: {OnOff(schedule.UploadToCloud)}\n{L("LastRun")}: {schedule.LastRun:g}",
                        () => ShowScheduleEditor(schedule)) { Tag = schedule });
                }
                return entries;
            },
            xLabel: L("PromptToggle"), onX: e =>
            {
                if (!(e.Tag is BackupSchedule s)) return;
                s.Enabled = !s.Enabled;
                if (s.Enabled) s.LastRun = DateTime.Now; // não executa ocorrências antigas ao reativar
                settings.SaveLocalSettings();
            },
            yLabel: L("PromptRunNow"), onY: e =>
            {
                if (e.Tag is BackupSchedule s) RunScheduleNow(s);
            });
        }

        internal IEnumerable<Game> GamesWithSaves() => PlayniteApi.Database.Games.Where(g => HasSaveConfig(g.Id)).ToList();

        internal void RunScheduleNow(BackupSchedule s)
        {
            backgroundTaskManager.RunTask($"ScheduledBackupNow_{s.Id}", () => RunScheduleAsync(s));
            PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_ScheduleStart_{Guid.NewGuid()}", L("MsgScheduleStarted"), NotificationType.Info));
        }

        private void ShowScheduleEditor(BackupSchedule s)
        {
            RunMenu(DescribeSchedule(s), () => null, () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("🔘", L("Enabled"), OnOff(s.Enabled), L("ScheduleEnabledTooltip"), () =>
                    {
                        s.Enabled = !s.Enabled;
                        if (s.Enabled) s.LastRun = DateTime.Now;
                        settings.SaveLocalSettings();
                    }),
                    new Entry("🔁", L("Frequency"), FrequencyName(s.Frequency), L("FrequencyDetail"), () =>
                    {
                        s.Frequency = (ScheduleFrequency)(((int)s.Frequency + 1) % 3);
                        if (s.Frequency == ScheduleFrequency.Weekly && s.Days.Count == 0) s.Days.Add(DayOfWeek.Sunday);
                        s.LastRun = DateTime.Now;
                        settings.SaveLocalSettings();
                    }),
                    new Entry("🕒", L("Time"), s.TimeText, L("TimeDetail"), () => PickTime(s))
                };
                if (s.Frequency == ScheduleFrequency.Weekly)
                    entries.Add(new Entry("📅", L("DaysOfWeek"), DescribeSchedule(s).Split('•')[0].Trim(), L("WeekdayTooltip"), () => PickDays(s)));
                if (s.Frequency == ScheduleFrequency.Monthly)
                    entries.Add(new Entry("📅", L("DayOfMonth"), s.DayOfMonth.ToString(), L("DayOfMonthDetail"), () => PickDayOfMonth(s)));
                entries.Add(new Entry("🎮", L("Games"), s.GameIds.Count == 0 ? L("AllGamesWithSaves") : string.Format(L("NGames"), s.GameIds.Count), L("GamesDetail"), () => PickScheduleGames(s)));
                entries.Add(new Entry("☑", L("IncludeGames"), OnOff(s.IncludeGames), L("IncludeGamesDetail"), () =>
                {
                    s.IncludeGames = !s.IncludeGames;
                    settings.SaveLocalSettings();
                }));
                if (settings.EnableProfiles)
                {
                    entries.Add(new Entry("🗂", L("Profiles"), ProfileModeName(s.ProfileMode), L("ProfilesInScheduleDetail"), () =>
                    {
                        s.ProfileMode = (s.ProfileMode + 1) % 3;
                        settings.SaveLocalSettings();
                    }));
                    if (s.ProfileMode == 2)
                    {
                        entries.Add(new Entry("🗂", L("ChooseProfiles"), string.Format(L("NProfiles"), s.ProfileIds.Count), L("ChooseProfilesTooltip"), () => PickScheduleProfiles(s)));
                    }
                }
                entries.Add(new Entry("☁️", L("UploadToCloud"), OnOff(s.UploadToCloud), L("UploadToCloudDetail"), () =>
                {
                    s.UploadToCloud = !s.UploadToCloud;
                    settings.SaveLocalSettings();
                }));
                entries.Add(new Entry("▶", L("PromptRunNow"), "", L("RunNowTooltip"), () => RunScheduleNow(s)));
                entries.Add(new Entry("🗑", L("Delete"), "", L("DeleteScheduleTooltip"), () =>
                {
                    if (!Confirm(L("Delete") + "?")) return;
                    settings.BackupSchedules.Remove(s);
                    settings.SaveLocalSettings();
                    throw new OperationCanceledException(); // fecha o editor
                }));
                return entries;
            }, closeOnCancel: true);
        }

        private string ProfileModeName(int mode)
        {
            switch (mode)
            {
                case 1: return L("AllProfiles");
                case 2: return L("SelectedProfiles");
                default: return L("NoProfiles");
            }
        }

        private void PickScheduleProfiles(BackupSchedule s)
        {
            RunMenu(L("Profiles"), () => null, () => backupService.GetAllProfiles().Select(p =>
                new Entry(s.ProfileIds.Contains(p.ConfigId) ? "☑" : "☐", p.GameName, "", ProfileInfo(p), () =>
                {
                    if (!s.ProfileIds.Remove(p.ConfigId)) s.ProfileIds.Add(p.ConfigId);
                    settings.SaveLocalSettings();
                })).ToList());
        }

        private string FrequencyName(ScheduleFrequency f)
        {
            switch (f)
            {
                case ScheduleFrequency.Weekly: return L("ScheduleWeekly");
                case ScheduleFrequency.Monthly: return L("ScheduleMonthly");
                default: return L("ScheduleDaily");
            }
        }

        private int Pick(string title, IList<string> labels, int selected)
        {
            var models = labels.Select(l => new MenuItemModel { Text = l }).ToList();
            var res = FullscreenMenu.Show(PlayniteApi, title, null, models, selected, Prompts());
            return res.Index;
        }

        private void PickTime(BackupSchedule s)
        {
            var hour = Pick(L("Hour"), Enumerable.Range(0, 24).Select(h => $"{h:00}").ToList(), s.Hour);
            if (hour < 0) return;
            var minutes = Enumerable.Range(0, 12).Select(m => m * 5).ToList();
            var minute = Pick($"{hour:00}:__", minutes.Select(m => $"{hour:00}:{m:00}").ToList(), Math.Max(0, minutes.IndexOf(s.Minute)));
            if (minute < 0) return;
            s.Hour = hour;
            s.Minute = minutes[minute];
            s.LastRun = DateTime.Now;
            settings.SaveLocalSettings();
        }

        private void PickDayOfMonth(BackupSchedule s)
        {
            var day = Pick(L("DayOfMonth"), Enumerable.Range(1, 31).Select(d => d.ToString()).ToList(), s.DayOfMonth - 1);
            if (day < 0) return;
            s.DayOfMonth = day + 1;
            s.LastRun = DateTime.Now;
            settings.SaveLocalSettings();
        }

        private void PickDays(BackupSchedule s)
        {
            var culture = UiCulture();
            var order = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            RunMenu(L("DaysOfWeek"), () => null, () => order.Select(d => new Entry(s.Days.Contains(d) ? "☑" : "☐",
                culture.DateTimeFormat.GetDayName(d), "", L("WeekdayTooltip"), () =>
                {
                    if (!s.Days.Remove(d)) s.Days.Add(d);
                    s.LastRun = DateTime.Now;
                    settings.SaveLocalSettings();
                })).ToList());
        }

        private void PickScheduleGames(BackupSchedule s)
        {
            RunMenu(L("Games"), () => L("GamesDetail"), () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("✔", L("AllGamesWithSaves"), s.GameIds.Count == 0 ? "✓" : "", L("AllGamesTooltip"), () =>
                    {
                        s.GameIds.Clear();
                        settings.SaveLocalSettings();
                    })
                };
                entries.AddRange(PlayniteApi.Database.Games.Where(g => HasSaveConfig(g.Id)).OrderBy(g => g.Name).Select(g =>
                    new Entry(s.GameIds.Contains(g.Id) ? "☑" : "☐", g.Name, "", L("GamesDetail"), () =>
                    {
                        if (!s.GameIds.Remove(g.Id)) s.GameIds.Add(g.Id);
                        settings.SaveLocalSettings();
                    })));
                return entries;
            });
        }

        #endregion

        #region Menus Fullscreen (também usados no Desktop)

        private class Entry
        {
            public string Icon, Text, Value, Detail;
            public bool Enabled = true;
            public Action Run;
            public object Tag;

            public Entry(string icon, string text, string value, string detail, Action run)
            {
                Icon = icon; Text = text; Value = value ?? ""; Detail = detail ?? ""; Run = run;
            }
        }

        private MenuPrompts Prompts(string a = null, string x = null, string y = null) => new MenuPrompts
        {
            A = a ?? L("PromptSelect"),
            B = L("PromptBack"),
            X = x,
            Y = y,
            Page = L("PromptPage")
        };

        private static string OnOff(bool value) => value ? L("On") : L("Off");

        /// <summary>Mostra o menu repetidamente até o usuário voltar (B / linha Voltar).</summary>
        private void RunMenu(string title, Func<string> subtitle, Func<List<Entry>> build,
            string aLabel = null, string xLabel = null, Action<Entry> onX = null,
            string yLabel = null, Action<Entry> onY = null, bool closeOnCancel = false)
        {
            var selected = 1;
            while (true)
            {
                var entries = build();
                var models = new List<MenuItemModel> { new MenuItemModel { Icon = "←", Text = L("Back") } };
                models.AddRange(entries.Select(e => new MenuItemModel
                {
                    Icon = e.Icon, Text = e.Text, Value = e.Value,
                    Detail = string.IsNullOrEmpty(e.Detail) ? (string.IsNullOrEmpty(e.Value) ? e.Text : $"{e.Text}: {e.Value}") : e.Detail,
                    IsEnabled = e.Enabled
                }));

                var res = FullscreenMenu.Show(PlayniteApi, title, subtitle?.Invoke(), models, Math.Min(selected, models.Count - 1),
                    Prompts(aLabel, onX != null ? xLabel : null, onY != null ? yLabel : null));
                if (res.Index <= 0) return;
                selected = res.Index;
                var entry = entries[res.Index - 1];

                try
                {
                    if (res.Button == MenuButton.A) entry.Run?.Invoke();
                    else if (res.Button == MenuButton.X) onX?.Invoke(entry);
                    else if (res.Button == MenuButton.Y) onY?.Invoke(entry);
                }
                catch (OperationCanceledException) when (closeOnCancel)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.Error(ex, "Save Manager menu action failed");
                    PlayniteApi.Dialogs.ShowErrorMessage(ex.Message, "Save Manager");
                }
            }
        }

        private bool Confirm(string text)
        {
            if (!IsFullscreen)
            {
                return PlayniteApi.Dialogs.ShowMessage(text, "Save Manager", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
            }

            var items = new List<MenuItemModel>
            {
                new MenuItemModel { Icon = "✕", Text = L("BtnCancel") },
                new MenuItemModel { Icon = "✔", Text = L("Confirm") }
            };
            return FullscreenMenu.Show(PlayniteApi, text, null, items, 0, Prompts()).Index == 1;
        }

        private string AskText(string prompt, string title, string current)
        {
            var result = PlayniteApi.Dialogs.SelectString(prompt, title, current ?? "");
            return result.Result ? result.SelectedString : null;
        }

        private string ToStoragePath(Game game, string path)
        {
            var useGameRelative = false;
            if (!string.IsNullOrEmpty(game.InstallDirectory))
            {
                var gameDir = Path.GetFullPath(game.InstallDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                useGameRelative = Path.GetFullPath(path).StartsWith(gameDir, StringComparison.OrdinalIgnoreCase);
            }
            return PathHelper.ConvertToStoragePath(path, game.InstallDirectory, backupService.GetEmulatorDirectory(game.Id), useGameRelative);
        }

        private string GameSubtitle(Game game)
        {
            var backups = backupService.GetBackups(game.Id);
            var last = backups.OrderByDescending(b => b.CreatedAt).FirstOrDefault();
            return string.Format(L("GameSubtitle"), backups.Count, last == null ? "—" : last.CreatedAt.ToString("g"),
                settings.CloudSyncEnabled ? L("On") : L("Off"));
        }

        private void ShowFullscreenGameMenu(Game game)
        {
            RunMenu(game.Name, () => GameSubtitle(game), () =>
            {
                var config = backupService.GetGameConfig(game.Id);
                var backups = backupService.GetBackups(game.Id);
                var last = backups.OrderByDescending(b => b.CreatedAt).FirstOrDefault();
                var entriesList = new List<Entry>
                {
                    new Entry("📦", L("MenuQuickBackup"), "", last == null ? L("DetailQuickBackup") : $"{L("DetailQuickBackup")}\n\n{L("LastBackup")}: {last.CreatedAt:g}", () => QuickBackup(game)),
                    new Entry("↩", L("Backups"), backups.Count.ToString(), L("DetailBackups"), () => ShowBackups(game)),
                    new Entry("📁", L("SaveLocations"), (config?.SavePaths.Count ?? 0).ToString(), L("DetailSaveLocations"), () => ShowPathList(game, L("SaveLocations"), c => c.SavePaths)),
                    new Entry("🛡", L("RestoreExclusions"), (config?.RestoreExcludePaths?.Count ?? 0).ToString(), L("RestoreExcludeHint"), () => ShowPathList(game, L("RestoreExclusions"), c => c.RestoreExcludePaths)),
                    new Entry("⚙", L("GameOptions"), "", L("DetailGameOptions"), () => ShowGameOptions(game)),
                    new Entry("🔗", L("LinkConfig"), "", L("DetailLinkConfig"), () => ShowLinkConfig(game)),
                    new Entry("🕒", L("Schedules"), (settings.BackupSchedules?.Count ?? 0).ToString(), L("SchedulesHint"), ShowSchedules)
                };
                // Perfis não se associam a jogos.
                if (config?.IsProfile == true) entriesList.RemoveAll(en => en.Icon == "🔗");
                return entriesList;
            });
        }

        // Backups -----------------------------------------------------------------------------

        /// <summary>Resolve o jogo de um backup "perdido" pelo GameName do backup_info.json.</summary>
        private GameSaveConfig ResolveConfigForLostBackup(string gameName)
        {
            var existing = backupService.GetConfigByGameName(gameName);
            if (existing != null) return existing;

            var game = PlayniteApi.Database.Games.FirstOrDefault(g => string.Equals(g.Name, gameName, StringComparison.OrdinalIgnoreCase));
            return game == null ? null : backupService.GetOrCreateGameConfig(game.Id, game.Name);
        }

        /// <summary>Atualiza a lista de backups de um jogo com o que existe nas pastas (inclusive pastas antigas).</summary>
        private void RescanBackups(GameSaveConfig config)
        {
            if (config == null) return;
            backupService.RegisterUntrackedBackups(config.ConfigId);
            backupService.RegisterLostBackups(name =>
                string.Equals(name, config.GameName, StringComparison.OrdinalIgnoreCase) ? config : null);
        }

        private void ShowBackups(Game game)
        {
            RescanBackups(backupService.GetGameConfig(game.Id));
            RunMenu(L("Backups"), () => game.Name, () =>
            {
                var list = backupService.GetBackups(game.Id).OrderByDescending(b => b.CreatedAt).ToList();
                if (list.Count == 0)
                {
                    return new List<Entry> { new Entry("ℹ", L("MsgNoBackupsFound"), "", "", null) { Enabled = false } };
                }
                return list.Select(backup =>
                {
                    backup.FullPath = backupService.GetFullBackupPath(backup.BackupFilePath);
                    var name = string.IsNullOrEmpty(backup.Description) ? backup.Name : backup.Description;
                    var kind = backup.IsLatest ? L("TypeLatest") : backup.IsAutoBackup ? L("TypeAuto") : L("TypeManual");
                    var detail = $"{backup.Name}\n{backup.FormattedDate}\n{backup.FormattedSize}\n{kind}\n" +
                                 (backup.IsLocalFileExists ? L("StoredLocal") : L("StoredCloudOnly")) +
                                 (string.IsNullOrEmpty(backup.Description) ? "" : $"\n\n{backup.Description}");
                    return new Entry(backup.IsLatest ? "⭐" : backup.IsAutoBackup ? "🤖" : "📦",
                        (backup.IsLocalFileExists ? "" : "☁ ") + name, backup.CreatedAt.ToString("g"), detail,
                        () => RestoreSpecificBackup(game, backup)) { Tag = backup };
                }).ToList();
            },
            aLabel: L("ActionRestore"),
            xLabel: L("Delete"), onX: e => { if (e.Tag is SaveBackup b) DeleteBackupInteractive(game, b); },
            yLabel: L("PromptMore"), onY: e => { if (e.Tag is SaveBackup b) ShowBackupActions(game, b); });
        }

        private void ShowBackupActions(Game game, SaveBackup backup)
        {
            RunMenu(string.IsNullOrEmpty(backup.Description) ? backup.Name : backup.Description, () => backup.FormattedDate, () => new List<Entry>
            {
                new Entry("↩", L("ActionRestore"), "", L("DetailRestore"), () => RestoreSpecificBackup(game, backup)),
                new Entry("⚠", L("ForceRestore"), "", L("MsgConfirmForceRestore").Replace("\n", " "), () => RestoreSpecificBackup(game, backup, true)),
                new Entry("✏", L("ActionNote"), "", L("ActionNoteTooltip"), () => EditBackupNote(backup)),
                new Entry("☁", L("Reupload"), "", L("ReuploadTooltip"), () =>
                {
                    if (!settings.CloudSyncEnabled || cloudSyncManager == null) { PlayniteApi.Dialogs.ShowMessage(L("MsgCloudNotEnabled")); return; }
                    if (!backup.IsLocalFileExists) { PlayniteApi.Dialogs.ShowMessage(L("StoredCloudOnly")); return; }
                    if (Confirm(L("MsgReuploadConfirm").Replace("\n", " "))) RunBackgroundCloudSync(backup, game.Name, true);
                }),
                new Entry("🗑", L("Delete"), "", L("DeleteBackupTooltip"), () =>
                {
                    if (DeleteBackupInteractive(game, backup)) throw new OperationCanceledException();
                })
            }, closeOnCancel: true);
        }

        private void EditBackupNote(SaveBackup backup)
        {
            if (backup.IsLatest) { PlayniteApi.Dialogs.ShowMessage(L("MsgCannotEditLatest")); return; }
            if (backup.IsAutoBackup) PlayniteApi.Dialogs.ShowMessage(L("MsgAutoBackupNoteWarning"));
            var text = AskText(L("MsgEnterNote"), L("TitleEditNote"), backup.Description);
            if (text == null) return;
            backupService.UpdateBackupDescription(backup, text);
        }

        private bool DeleteBackupInteractive(Game game, SaveBackup backup)
        {
            if (backup.IsLatest) { PlayniteApi.Dialogs.ShowMessage(L("MsgCannotDeleteLatest")); return false; }
            var name = string.IsNullOrEmpty(backup.Description) ? backup.Name : backup.Description;
            if (!Confirm($"{L("DeleteBackup")}: {name}?")) return false;
            backupService.DeleteBackup(backup);
            // Se a nuvem estiver inacessível, o backup fica registrado como pendente e será perguntado depois.
            if (settings.CloudSyncEnabled && cloudSyncManager != null) RunBackgroundCloudSync(backup, game.Name, false);
            return true;
        }

        // Caminhos de save / exclusões da restauração -----------------------------------------

        private void ShowPathList(Game game, string title, Func<GameSaveConfig, List<SavePath>> selector)
        {
            RunMenu(title, () => game.Name, () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("➕", L("AddFolder"), "", L("AddFolderTooltip"), () => AddPath(game, selector, true)),
                    new Entry("➕", L("AddFile"), "", L("AddFileTooltip"), () => AddPath(game, selector, false))
                };
                var config = backupService.GetGameConfig(game.Id);
                if (config != null)
                {
                    entries.AddRange(selector(config).ToList().Select(path => new Entry(path.IsDirectory ? "📁" : "📄",
                        path.DisplayName ?? path.Path, "", path.Path, () => RemovePath(game, selector, path))));
                    if (selector(config).Count > 0) entries.Add(new Entry("ℹ", L("RemoveHint"), "", "", null) { Enabled = false });
                }
                return entries;
            });
        }

        private void AddPath(Game game, Func<GameSaveConfig, List<SavePath>> selector, bool folder)
        {
            var path = BrowsePath(folder, game.InstallDirectory);
            if (path == null) return;

            var config = backupService.GetOrCreateGameConfig(game.Id, game.Name);
            var list = selector(config);
            var stored = ToStoragePath(game, path);
            if (list.Any(p => string.Equals(p.Path, stored, StringComparison.OrdinalIgnoreCase)))
            {
                PlayniteApi.Dialogs.ShowMessage(L("MsgPathExists"));
                return;
            }
            list.Add(new SavePath { Path = stored, IsDirectory = folder });
            backupService.SaveGameConfig(config);
        }

        private void RemovePath(Game game, Func<GameSaveConfig, List<SavePath>> selector, SavePath path)
        {
            if (!Confirm($"{L("Remove")}: {path.Path}?")) return;
            var config = backupService.GetGameConfig(game.Id);
            selector(config).Remove(path);
            backupService.SaveGameConfig(config);
        }

        /// <summary>Seletor de arquivos/pastas navegável por controle. Retorna null se cancelado.</summary>
        private string BrowsePath(bool folder, string start)
        {
            // Desktop: diálogos normais do Windows.
            if (!IsFullscreen)
            {
                return folder ? FileDialogHelper.SelectFolder(PlayniteApi) : FileDialogHelper.SelectFile(PlayniteApi);
            }

            var current = !string.IsNullOrEmpty(start) && Directory.Exists(start) ? Path.GetFullPath(start) : null;
            while (true)
            {
                var models = new List<MenuItemModel> { new MenuItemModel { Icon = "✕", Text = L("BtnCancel") } };
                var values = new List<string> { null };
                if (current == null)
                {
                    // Atalhos fixos para chegar mais rápido a locais distantes
                    foreach (var place in FileDialogHelper.QuickAccess())
                    {
                        models.Add(new MenuItemModel { Icon = "⭐", Text = place.Key, Detail = place.Value });
                        values.Add(place.Value);
                    }
                    foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady))
                    {
                        models.Add(new MenuItemModel { Icon = "💽", Text = drive.Name, Value = $"{drive.AvailableFreeSpace / 1073741824} GB" });
                        values.Add(drive.Name);
                    }
                }
                else
                {
                    if (folder) { models.Add(new MenuItemModel { Icon = "✔", Text = L("SelectThisFolder"), Detail = current }); values.Add("."); }
                    models.Add(new MenuItemModel { Icon = "⬆", Text = ".." }); values.Add("..");
                    try
                    {
                        foreach (var dir in Directory.GetDirectories(current))
                        {
                            models.Add(new MenuItemModel { Icon = "📁", Text = Path.GetFileName(dir), Detail = dir });
                            values.Add(dir);
                        }
                        if (!folder)
                        {
                            foreach (var file in Directory.GetFiles(current))
                            {
                                models.Add(new MenuItemModel { Icon = "📄", Text = Path.GetFileName(file), Detail = file });
                                values.Add(file);
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.Warn(ex, $"Cannot list {current}");
                    }
                }

                var res = FullscreenMenu.Show(PlayniteApi, current ?? L("SelectDrive"), folder ? L("BrowseFolderHint") : L("BrowseFileHint"),
                    models, folder && current != null ? 1 : 0, Prompts(L("PromptOpen"), folder ? L("PromptSelectHere") : null, L("PromptUp")));
                if (res.Index == 0) return null;

                // B e Y sobem um nível; X escolhe a pasta atual.
                if (res.Index < 0 || res.Button == MenuButton.Y || values[res.Index] == "..")
                {
                    if (current == null) return null;
                    current = Directory.GetParent(current)?.FullName;
                }
                else if (res.Button == MenuButton.X && folder && current != null) return current;
                else if (values[res.Index] == ".") return current;
                else if (current != null && !folder && File.Exists(values[res.Index])) return values[res.Index];
                else current = values[res.Index];
            }
        }

        // Opções por jogo ---------------------------------------------------------------------

        private void ShowGameOptions(Game game)
        {
            var presets = new[] { "*.log", "*.tmp", "logs", "cache", "shadercache" };
            RunMenu(L("GameOptions"), () => game.Name, () =>
            {
                var config = backupService.GetOrCreateGameConfig(game.Id, game.Name);
                if (config.BackupExcludePatterns == null) config.BackupExcludePatterns = new List<string>();

                var auto = config.AutoBackupOverride.HasValue ? OnOff(config.AutoBackupOverride.Value) : L("UseGlobal");
                var max = config.MaxAutoBackupOverride?.ToString() ?? L("UseGlobal");
                var folder = settings.GameBackupPaths != null && settings.GameBackupPaths.TryGetValue(config.ConfigId, out var root) ? root : L("UseGlobal");

                var entries = new List<Entry>
                {
                    new Entry("🤖", L("AutoBackup"), auto, L("DetailAutoBackup"), () =>
                    {
                        config.AutoBackupOverride = !config.AutoBackupOverride.HasValue ? true
                            : config.AutoBackupOverride.Value ? false : (bool?)null;
                        backupService.SaveGameConfig(config);
                    }) { Tag = "auto" },
                    new Entry("🔢", L("MaxBackups"), max, L("DetailMaxBackups"), () =>
                    {
                        var values = new int?[] { null, 0, 3, 5, 10, 20 };
                        config.MaxAutoBackupOverride = values[(Array.IndexOf(values, config.MaxAutoBackupOverride) + 1) % values.Length];
                        backupService.SaveGameConfig(config);
                    }) { Tag = "max" },
                    new Entry("💾", L("BackupFolder"), folder.Length > 28 ? "…" + folder.Substring(folder.Length - 27) : folder, folder, () =>
                    {
                        var path = BrowsePath(true, null);
                        if (path != null && !TryChangeGameBackupPath(config.ConfigId, path))
                            PlayniteApi.Dialogs.ShowErrorMessage(L("Error"), "Save Manager");
                    }) { Tag = "folder" }
                };

                entries.AddRange(presets.Union(config.BackupExcludePatterns).Select(pattern =>
                    new Entry("🚫", $"{L("Ignore")} {pattern}", OnOff(config.BackupExcludePatterns.Contains(pattern)), L("DetailIgnore"), () =>
                    {
                        if (!config.BackupExcludePatterns.Remove(pattern)) config.BackupExcludePatterns.Add(pattern);
                        backupService.SaveGameConfig(config);
                    })));

                entries.Add(new Entry("➕", L("AddPattern"), "", L("PatternHelp"), () =>
                {
                    var input = AskText(L("PatternHelp"), L("AddPattern"), "");
                    if (string.IsNullOrWhiteSpace(input)) return;
                    config.BackupExcludePatterns.Add(input.Trim());
                    backupService.SaveGameConfig(config);
                }));
                return entries;
            }, xLabel: L("PromptReset"), onX: e =>
            {
                var config = backupService.GetOrCreateGameConfig(game.Id, game.Name);
                switch (e.Tag as string)
                {
                    case "auto": config.AutoBackupOverride = null; break;
                    case "max": config.MaxAutoBackupOverride = null; break;
                    case "folder": TryChangeGameBackupPath(config.ConfigId, null); return;
                    default: return;
                }
                backupService.SaveGameConfig(config);
            });
        }

        // Associação de jogos -----------------------------------------------------------------

        private int matchingFilter = 1; // 0 todos, 1 associados, 2 sem associação
        private string matchingSearch = "";

        private List<Game> GamesOf(GameSaveConfig c) =>
            c.GameIds.Select(id => PlayniteApi.Database.Games.Get(id)).Where(g => g != null).ToList();

        /// <summary>
        /// Lista as configurações de save e o jogo a que cada uma está associada.
        /// Por padrão só mostra as já associadas; a lista completa de jogos só aparece ao trocar a associação.
        /// </summary>
        private void ShowFullscreenMatching()
        {
            RunMenu(L("GameMatching"), () =>
            {
                var all = backupService.GetMatchableConfigs();
                var matched = all.Count(c => GamesOf(c).Count > 0);
                var filter = matchingFilter == 0 ? L("FilterAll") : matchingFilter == 1 ? L("FilterMatched") : L("FilterUnmatched");
                var text = string.Format(L("GameMatchingStatus"), all.Count - matched, matched) + $"  •  {filter}";
                return string.IsNullOrEmpty(matchingSearch) ? text : $"{text}  •  🔍 {matchingSearch}";
            }, () =>
            {
                var rows = backupService.GetMatchableConfigs().OrderBy(c => c.GameName).Select(c => new { c, games = GamesOf(c) });
                if (matchingFilter == 1) rows = rows.Where(r => r.games.Count > 0);
                if (matchingFilter == 2) rows = rows.Where(r => r.games.Count == 0);
                if (!string.IsNullOrWhiteSpace(matchingSearch))
                    rows = rows.Where(r => (r.c.GameName ?? "").IndexOf(matchingSearch, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                           r.games.Any(g => g.Name.IndexOf(matchingSearch, StringComparison.OrdinalIgnoreCase) >= 0));

                var list = rows.Select(r => new Entry(r.games.Count > 0 ? "✅" : "❓", r.c.GameName,
                    r.games.Count > 0 ? string.Join(", ", r.games.Select(g => g.Name)) : L("Unmatched"),
                    $"{L("ConfigId").Replace("{0}", "")}{r.c.ConfigId}\n{L("SaveLocations")}: {r.c.SavePaths.Count}\n{L("Backups")}: {backupService.GetBackupsByConfigId(r.c.ConfigId).Count}",
                    () => ShowConfigAssociation(r.c))).ToList();
                if (list.Count == 0) list.Add(new Entry("ℹ", L("NothingFound"), "", "", null) { Enabled = false });
                return list;
            },
            xLabel: L("PromptFilter"), onX: e => matchingFilter = (matchingFilter + 1) % 3,
            yLabel: L("PromptSearch"), onY: e => matchingSearch = AskText(L("SearchConfigOrGame"), L("PromptSearch"), matchingSearch) ?? matchingSearch);
        }

        private void ShowConfigAssociation(GameSaveConfig config)
        {
            RunMenu(config.GameName, () => L("GameMatching"), () =>
            {
                var games = GamesOf(config);
                var entries = new List<Entry>
                {
                    new Entry("🔁", L("ChangeAssociation"), games.Count > 0 ? games[0].Name : L("Unmatched"), L("ChangeAssociationDetail"), () =>
                    {
                        var picked = PickGame(config);
                        if (picked != null && Confirm($"{config.GameName} → {picked.Name}?"))
                        {
                            LinkGameToConfig(picked, config, true);
                            throw new OperationCanceledException();
                        }
                    })
                };
                if (games.Count > 0)
                {
                    entries.Add(new Entry("✂", L("GameMatchingClearMatch"), "", L("ClearMatchDetail"), () =>
                    {
                        if (!Confirm(L("GameMatchingClearMatch") + "?")) return;
                        foreach (var g in games) UnlinkGame(g, config);
                        backupService.SaveAllConfigs();
                        throw new OperationCanceledException();
                    }));
                }
                entries.Add(new Entry("🧹", L("DeleteLocalBackupsOnly"), backupService.GetBackupsByConfigId(config.ConfigId).Count.ToString(),
                    L("DeleteLocalBackupsDetail"), () =>
                    {
                        if (!Confirm(string.Format(L("DeleteLocalBackupsConfirm"), config.GameName))) return;
                        var n = DeleteLocalBackupsOnly(config);
                        PlayniteApi.Notifications.Add(new NotificationMessage($"SaveManager_LocalDeleted_{Guid.NewGuid()}",
                            string.Format(L("MsgLocalBackupsDeleted"), n, config.GameName), NotificationType.Info));
                    }));
                entries.Add(new Entry("⚠", L("DeleteAllBackupsDanger"), "", L("GameMatchingDeleteConfigTooltip"), () =>
                {
                    if (!Confirm(string.Format(L("GameMatchingDeleteConfigConfirm"), config.GameName).Replace("\n", " "))) return;
                    DeleteConfigEverywhere(config);
                    throw new OperationCanceledException();
                }));
                return entries;
            }, closeOnCancel: true);
        }

        /// <summary>Apaga só os backups locais; a configuração (caminhos, associação) e a nuvem não são alteradas.</summary>
        internal int DeleteLocalBackupsOnly(GameSaveConfig config)
        {
            var count = 0;
            foreach (var backup in backupService.GetBackupsByConfigId(config.ConfigId).ToList())
            {
                try { backupService.DeleteBackup(backup); count++; }
                catch (Exception ex) { logger.Warn(ex, $"Could not delete local backup {backup.Name}"); }
            }
            return count;
        }

        private void DeleteConfigEverywhere(GameSaveConfig config)
        {
            var configId = config.ConfigId;
            backupService.DeleteGameConfig(configId);
            if (settings.CloudSyncEnabled && cloudSyncManager != null)
            {
                backgroundTaskManager.RunTask("DeleteConfigCloud", async () =>
                {
                    await cloudSyncManager.DeleteCloudGameFolderAsync(configId.ToString());
                    await cloudSyncManager.UploadConfigToCloudAsync();
                });
            }
        }

        /// <summary>Lista completa da biblioteca (sem limite) para escolher o jogo, com busca.</summary>
        private Game PickGame(GameSaveConfig config)
        {
            var search = "";
            while (true)
            {
                var inUse = backupService.GetMatchableConfigs().Where(c => c.ConfigId != config.ConfigId)
                    .SelectMany(c => c.GameIds.Select(id => new { id, c.GameName })).GroupBy(x => x.id).ToDictionary(g => g.Key, g => g.First().GameName);

                var games = PlayniteApi.Database.Games
                    .Where(g => string.IsNullOrWhiteSpace(search) || g.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(g => g.Name).ToList();

                var models = new List<MenuItemModel> { new MenuItemModel { Icon = "←", Text = L("Back") } };
                models.AddRange(games.Select(g => new MenuItemModel
                {
                    Icon = config.ContainsGameId(g.Id) ? "✅" : "🎮",
                    Text = g.Name,
                    Value = config.ContainsGameId(g.Id) ? L("Current") : inUse.TryGetValue(g.Id, out var other) ? L("InUse") : "",
                    Detail = inUse.TryGetValue(g.Id, out var o2) ? $"{L("InUse")}: {o2}" : g.Name
                }));

                var res = FullscreenMenu.Show(PlayniteApi, $"{L("ChangeAssociation")} — {config.GameName}",
                    $"{games.Count} {L("Games").ToLowerInvariant()}" + (string.IsNullOrEmpty(search) ? "" : $"  •  🔍 {search}"),
                    models, 1, Prompts(L("PromptChoose"), null, L("PromptSearch")));

                if (res.Index <= 0) return null;
                if (res.Button == MenuButton.Y)
                {
                    search = AskText(L("SearchGame"), L("PromptSearch"), search) ?? search;
                    continue;
                }
                return games[res.Index - 1];
            }
        }

        private void UnlinkGame(Game game, GameSaveConfig config)
        {
            config.RemoveGameId(game.Id);
            if (!config.ExcludedGameIds.Contains(game.Id)) config.ExcludedGameIds.Add(game.Id); // evita reassociar sozinho
        }

        private void LinkGameToConfig(Game game, GameSaveConfig target, bool replaceExisting)
        {
            if (replaceExisting)
            {
                foreach (var old in GamesOf(target).Where(g => g.Id != game.Id)) UnlinkGame(old, target);
            }
            foreach (var other in backupService.GetMatchableConfigs().Where(c => c.ConfigId != target.ConfigId && c.ContainsGameId(game.Id)))
            {
                UnlinkGame(game, other);
            }
            target.ExcludedGameIds.Remove(game.Id);
            target.AddGameId(game.Id);
            backupService.SaveAllConfigs();
        }

        private void ShowLinkConfig(Game game)
        {
            var search = "";
            while (true)
            {
                var configs = backupService.GetMatchableConfigs()
                    .Where(c => string.IsNullOrWhiteSpace(search) || (c.GameName ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0)
                    .OrderBy(c => c.GameName).ToList();

                var models = new List<MenuItemModel> { new MenuItemModel { Icon = "←", Text = L("Back") } };
                models.AddRange(configs.Select(c => new MenuItemModel
                {
                    Icon = c.ContainsGameId(game.Id) ? "✅" : "🔗",
                    Text = c.GameName,
                    Value = c.ContainsGameId(game.Id) ? L("Current") : "",
                    Detail = $"{L("SaveLocations")}: {c.SavePaths.Count}\n{L("Backups")}: {backupService.GetBackupsByConfigId(c.ConfigId).Count}"
                }));

                var res = FullscreenMenu.Show(PlayniteApi, $"{L("LinkConfig")} — {game.Name}",
                    $"{configs.Count}" + (string.IsNullOrEmpty(search) ? "" : $"  •  🔍 {search}"),
                    models, 1, Prompts(L("PromptChoose"), null, L("PromptSearch")));

                if (res.Index <= 0) return;
                if (res.Button == MenuButton.Y)
                {
                    search = AskText(L("SearchConfigOrGame"), L("PromptSearch"), search) ?? search;
                    continue;
                }
                var target = configs[res.Index - 1];
                if (!Confirm($"{target.GameName} → {game.Name}?")) continue;
                LinkGameToConfig(game, target, false);
                return;
            }
        }

        // Configurações globais ---------------------------------------------------------------

        private string ScopeName(GlobalIgnoreRule rule)
        {
            switch (rule.Scope)
            {
                case IgnoreScope.AllGames: return L("ScopeAllGames");
                case IgnoreScope.AllProfiles: return L("ScopeAllProfiles");
                case IgnoreScope.OneProfile:
                    return $"{L("ScopeOneProfile")}: {backupService.GetConfigByConfigId(rule.ProfileId)?.GameName ?? "—"}";
                default: return L("ScopeGamesAndProfiles");
            }
        }

        private List<string> ScopeLabels() => new List<string>
        {
            L("ScopeAllGames"), L("ScopeAllProfiles"), L("ScopeGamesAndProfiles"), L("ScopeOneProfile")
        };

        /// <summary>Escolhe um perfil para a regra. Devolve false se não houver perfis ou se for cancelado.</summary>
        private bool PickProfileFor(GlobalIgnoreRule rule)
        {
            var profiles = backupService.GetAllProfiles();
            if (profiles.Count == 0)
            {
                PlayniteApi.Dialogs.ShowMessage(L("NoProfilesYet"));
                return false;
            }
            var index = Pick(L("Profiles"), profiles.Select(p => p.GameName).ToList(), Math.Max(0, profiles.FindIndex(p => p.ConfigId == rule.ProfileId)));
            if (index < 0) return false;
            rule.ProfileId = profiles[index].ConfigId;
            return true;
        }

        private void ShowGlobalIgnorePatterns()
        {
            RunMenu(L("GlobalIgnoreTitle"), () => L("GlobalIgnoreHint"), () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("➕", L("AddPattern"), "", L("PatternHelp"), () =>
                    {
                        var input = AskText(L("PatternHelp"), L("AddPattern"), "");
                        if (string.IsNullOrWhiteSpace(input)) return;

                        // Onde a regra vale: jogos, perfis, ambos ou um perfil específico
                        var scope = Pick(L("IgnoreScopeTooltip"), ScopeLabels(), 2);
                        if (scope < 0) return;
                        var rule = new GlobalIgnoreRule { Pattern = input.Trim(), Scope = (IgnoreScope)scope };
                        if (rule.Scope == IgnoreScope.OneProfile && !PickProfileFor(rule)) return;

                        settings.GlobalExcludeRules.Add(rule);
                        settings.SaveLocalSettings();
                    })
                };
                entries.AddRange(settings.GlobalExcludeRules.ToList().Select(rule =>
                    new Entry("🚫", rule.Pattern, "", ScopeName(rule), () => ShowGlobalRuleEditor(rule))));
                return entries;
            });
        }

        private void ShowGlobalRuleEditor(GlobalIgnoreRule rule)
        {
            RunMenu(rule.Pattern, () => ScopeName(rule), () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("🎯", L("IgnoreScopeTooltip"), ScopeLabels()[(int)rule.Scope], L("IgnoreScopeTooltip"), () =>
                    {
                        var scope = Pick(L("IgnoreScopeTooltip"), ScopeLabels(), (int)rule.Scope);
                        if (scope < 0) return;
                        rule.Scope = (IgnoreScope)scope;
                        if (rule.Scope == IgnoreScope.OneProfile && !PickProfileFor(rule)) rule.Scope = IgnoreScope.GamesAndProfiles;
                        settings.SaveLocalSettings();
                    })
                };
                if (rule.Scope == IgnoreScope.OneProfile)
                {
                    entries.Add(new Entry("🗂", L("Profiles"), backupService.GetConfigByConfigId(rule.ProfileId)?.GameName ?? "—", L("IgnoreProfileTooltip"), () =>
                    {
                        if (PickProfileFor(rule)) settings.SaveLocalSettings();
                    }));
                }
                entries.Add(new Entry("🗑", L("Delete"), "", L("DeleteRuleTooltip"), () =>
                {
                    if (!Confirm($"{L("Remove")}: {rule.Pattern}?")) return;
                    settings.GlobalExcludeRules.Remove(rule);
                    settings.SaveLocalSettings();
                    throw new OperationCanceledException();
                }));
                return entries;
            }, closeOnCancel: true);
        }

        private Entry Toggle(string icon, string key, bool value, string detailKey, Action<bool> set) =>
            new Entry(icon, L(key), OnOff(value), detailKey == null ? "" : L(detailKey), () =>
            {
                set(!value);
                settings.SaveLocalSettings();
                QueueTagSync();
            });

        private void ShowFullscreenSettings()
        {
            RunMenu(L("Settings"), () => null, () => new List<Entry>
            {
                Toggle("🤖", "AutoBackup", settings.AutoBackupOnGameExit, "DetailAutoBackup", v => settings.AutoBackupOnGameExit = v),
                new Entry("🔢", L("MaxBackups"), settings.MaxAutoBackupCount.ToString(), L("DetailMaxBackups"), () =>
                {
                    var values = new[] { 0, 3, 5, 10, 20 };
                    settings.MaxAutoBackupCount = values[(Array.IndexOf(values, settings.MaxAutoBackupCount) + 1) % values.Length];
                    settings.SaveLocalSettings();
                }),
                Toggle("🔔", "SettingShowAutoBackupNotification", settings.ShowAutoBackupNotification, "ShowAutoBackupNotificationTooltip", v => settings.ShowAutoBackupNotification = v),
                new Entry("🕒", L("Schedules"), (settings.BackupSchedules?.Count ?? 0).ToString(), L("SchedulesHint"), ShowSchedules),
                Toggle("🏷", "EnableStatusTags", settings.EnableStatusTags, "EnableStatusTagsTooltip", v => settings.EnableStatusTags = v),
                Toggle("☁", "EnableCloudSync", settings.CloudSyncEnabled, "DetailCloud", v => settings.CloudSyncEnabled = v),
                new Entry("🌐", L("CloudProvider"), CloudProviderHelper.GetDisplayName((CloudProvider)settings.CloudProvider), L("DetailCloudProvider"), () =>
                {
                    settings.CloudProvider = (settings.CloudProvider + 1) % Enum.GetValues(typeof(CloudProvider)).Length;
                    settings.SaveLocalSettings();
                }),
                Toggle("⭐", "RealtimeSync", settings.RealtimeSyncEnabled, "DetailRealtime", v => settings.RealtimeSyncEnabled = v),
                Toggle("🚀", "SyncConfigOnApplicationStart", settings.SyncConfigOnApplicationStart, "SyncConfigOnApplicationStartTooltip", v => settings.SyncConfigOnApplicationStart = v),
                Toggle("⏳", "SyncConfigInBackground", settings.SyncConfigInBackground, "SyncConfigInBackgroundTooltip", v => settings.SyncConfigInBackground = v),
                Toggle("🔄", "RestoreOnGameReinstall", settings.RestoreOnGameReinstall, "RestoreOnGameReinstallTooltip", v => settings.RestoreOnGameReinstall = v),
                Toggle("🗂", "EnableProfiles", settings.EnableProfiles, "DetailEnableProfiles", v => settings.EnableProfiles = v),
                new Entry("🚫", L("GlobalIgnoreTitle"), settings.GlobalExcludeRules.Count.ToString(), L("GlobalIgnoreHint"), ShowGlobalIgnorePatterns),
                new Entry("💾", L("BackupFolder"), "", backupService.BackupsPath, () =>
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
