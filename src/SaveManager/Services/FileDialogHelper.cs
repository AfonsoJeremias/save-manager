using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using Playnite.SDK;

namespace SaveManager.Services
{
    /// <summary>
    /// Diálogos de arquivo/pasta do Desktop com atalhos fixos na barra lateral
    /// (Área de Trabalho, Downloads, Documentos, Imagens, Músicas, Vídeos e as pastas do AppData),
    /// para chegar mais rápido a locais distantes.
    /// </summary>
    public static class FileDialogHelper
    {
        // Pastas conhecidas do Windows (os nomes aparecem traduzidos pelo próprio sistema).
        private static readonly Guid[] KnownPlaces =
        {
            new Guid("B4BFCC3A-DB2C-424C-B029-7FE99A87C641"), // Área de Trabalho
            new Guid("374DE290-123F-4565-9164-39C4925E467B"), // Downloads
            new Guid("FDD39AD0-238F-46AF-ADB4-6C85480369C7"), // Documentos
            new Guid("33E28130-4E1E-4676-835A-98395C3BC3BB"), // Imagens
            new Guid("4BD8D571-6D19-48D3-BE97-422220080E43"), // Músicas
            new Guid("18989B1D-99B5-455B-841C-AB7C74E4DDFC"), // Vídeos
            new Guid("F1B32785-6FBA-4FCF-9D55-7B8E7F157091"), // AppData\Local
            new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16"), // AppData\LocalLow
            new Guid("3EB685DB-65F9-4CF6-A03A-E3EF65729F3D")  // AppData\Roaming
        };

        public static void AddPlaces(FileDialog dialog)
        {
            foreach (var place in KnownPlaces)
            {
                try { dialog.CustomPlaces.Add(new FileDialogCustomPlace(place)); }
                catch { /* pasta indisponível neste sistema */ }
            }
        }

        /// <summary>Pastas de acesso rápido (usadas também pelo navegador do Fullscreen).</summary>
        public static List<KeyValuePair<string, string>> QuickAccess()
        {
            var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var items = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
                new KeyValuePair<string, string>("Downloads", Path.Combine(user, "Downloads")),
                new KeyValuePair<string, string>("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
                new KeyValuePair<string, string>("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)),
                new KeyValuePair<string, string>("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)),
                new KeyValuePair<string, string>("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)),
                new KeyValuePair<string, string>("AppData\\Local", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
                new KeyValuePair<string, string>("AppData\\LocalLow", Path.Combine(user, "AppData", "LocalLow")),
                new KeyValuePair<string, string>("AppData\\Roaming", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData))
            };
            items.RemoveAll(i => string.IsNullOrWhiteSpace(i.Value) || !Directory.Exists(i.Value));
            return items;
        }

        /// <summary>Escolhe uma pasta (null se cancelado).</summary>
        public static string SelectFolder(IPlayniteAPI api, string initialDirectory = null)
        {
            var dialog = new OpenFileDialog
            {
                Title = ResourceProvider.GetString("LOCSaveManagerDialogSelectFolder"),
                ValidateNames = false,
                CheckFileExists = false,
                CheckPathExists = true,
                FileName = "Folder Selection.",
                Filter = "Folder|*.folder"
            };
            if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dialog.InitialDirectory = initialDirectory;
            }
            AddPlaces(dialog);

            var owner = api?.Dialogs?.GetCurrentAppWindow();
            var ok = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            if (ok != true) return null;

            var selected = dialog.FileName;
            if (string.IsNullOrEmpty(selected)) return null;
            // O truque do OpenFileDialog devolve "pasta\Folder Selection." (ou o caminho da própria pasta).
            if (Directory.Exists(selected)) return selected;
            var directory = Path.GetDirectoryName(selected);
            return string.IsNullOrEmpty(directory) ? null : directory;
        }

        /// <summary>Escolhe um arquivo (null se cancelado).</summary>
        public static string SelectFile(IPlayniteAPI api, string initialDirectory = null)
        {
            var dialog = new OpenFileDialog
            {
                Title = ResourceProvider.GetString("LOCSaveManagerDialogSelectFile"),
                Filter = "All files|*.*",
                CheckFileExists = true
            };
            if (!string.IsNullOrEmpty(initialDirectory) && Directory.Exists(initialDirectory))
            {
                dialog.InitialDirectory = initialDirectory;
            }
            AddPlaces(dialog);

            var owner = api?.Dialogs?.GetCurrentAppWindow();
            var ok = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            return ok == true ? dialog.FileName : null;
        }
    }
}
