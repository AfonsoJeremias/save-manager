using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Playnite.SDK;
using Playnite.SDK.Data;

namespace SaveManager.Services
{
    /// <summary>Backup apagado localmente cujo arquivo na nuvem ainda precisa ser resolvido.</summary>
    public class PendingCloudDeletion
    {
        public Guid ConfigId { get; set; }
        public string GameName { get; set; }
        public string BackupName { get; set; }
        public string BackupFileName { get; set; }
        public DateTime DeletedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// Lembra os backups que foram apagados no PC mas não puderam ser apagados da nuvem (offline, erro),
    /// para perguntar ao usuário mais tarde, quando a nuvem estiver acessível. Fica só neste PC.
    /// </summary>
    public class PendingCloudDeletionStore
    {
        private readonly string filePath;
        private readonly ILogger logger;
        private readonly object sync = new object();
        private List<PendingCloudDeletion> items = new List<PendingCloudDeletion>();

        public PendingCloudDeletionStore(string dataPath, ILogger logger)
        {
            this.logger = logger;
            filePath = Path.Combine(dataPath, "pending_cloud_deletions.json");
            try
            {
                if (File.Exists(filePath))
                {
                    items = Serialization.FromJson<List<PendingCloudDeletion>>(File.ReadAllText(filePath)) ?? new List<PendingCloudDeletion>();
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to load pending cloud deletions");
            }
        }

        public List<PendingCloudDeletion> GetAll()
        {
            lock (sync) return items.ToList();
        }

        public void Add(Guid configId, string gameName, string backupName, string backupFilePath)
        {
            var fileName = Path.GetFileName(backupFilePath ?? backupName);
            lock (sync)
            {
                if (items.Any(i => i.ConfigId == configId && i.BackupFileName == fileName)) return;
                items.Add(new PendingCloudDeletion
                {
                    ConfigId = configId,
                    GameName = gameName,
                    BackupName = backupName,
                    BackupFileName = fileName
                });
                Save();
            }
        }

        public void Remove(PendingCloudDeletion item)
        {
            lock (sync)
            {
                items.RemoveAll(i => i.ConfigId == item.ConfigId && i.BackupFileName == item.BackupFileName);
                Save();
            }
        }

        private void Save()
        {
            try
            {
                File.WriteAllText(filePath, Serialization.ToJson(items, true));
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to save pending cloud deletions");
            }
        }
    }
}
