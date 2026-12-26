using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using Playnite.SDK;
using Playnite.SDK.Models;
using SaveManager.Models;
using SaveManager.ViewModels;

namespace SaveManager
{
    /// <summary>
    /// Perfis: grupos de pastas e arquivos que não pertencem a jogos (por exemplo, configurações de emuladores).
    /// Cada perfil guarda os backups em Backups/Profiles/{NomeDoPerfil} e tem as mesmas opções de um jogo
    /// (locais, exclusões na restauração, padrões a ignorar, quantidade mantida) e pode entrar nos agendamentos.
    /// </summary>
    public partial class SaveManagerPlugin
    {
        /// <summary>O perfil é tratado como um "jogo" interno cujo Id é o ConfigId do perfil.</summary>
        internal static Game ProfileAsGame(GameSaveConfig profile) => new Game(profile.GameName) { Id = profile.ConfigId };

        private void OpenProfile(GameSaveConfig profile)
        {
            var game = ProfileAsGame(profile);
            if (IsFullscreen) ShowFullscreenGameMenu(game); else OpenSaveManager(game);
        }

        private GameSaveConfig CreateProfileInteractive()
        {
            var name = AskText(L("ProfileNamePrompt"), L("NewProfile"), "");
            if (string.IsNullOrWhiteSpace(name)) return null;
            try
            {
                return backupService.CreateProfile(name);
            }
            catch (Exception ex)
            {
                PlayniteApi.Dialogs.ShowErrorMessage(ex.Message, "Save Manager");
                return null;
            }
        }

        private void RenameProfileInteractive(GameSaveConfig profile)
        {
            var name = AskText(L("ProfileNamePrompt"), L("RenameProfile"), profile.GameName);
            if (string.IsNullOrWhiteSpace(name)) return;
            try
            {
                backupService.RenameProfile(profile, name);
            }
            catch (Exception ex)
            {
                PlayniteApi.Dialogs.ShowErrorMessage(ex.Message, "Save Manager");
            }
        }

        private bool DeleteProfileInteractive(GameSaveConfig profile)
        {
            if (!Confirm(string.Format(L("MsgConfirmDeleteProfile"), profile.GameName))) return false;

            var removed = backupService.DeleteProfile(profile);
            if (settings.CloudSyncEnabled && cloudSyncManager != null && removed.Count > 0)
            {
                // Se a nuvem estiver inacessível, cada backup fica pendente e será perguntado depois.
                backgroundTaskManager.RunTask("DeleteProfileCloud", async () =>
                {
                    foreach (var backup in removed) await cloudSyncManager.DeleteBackupFromCloudAsync(backup, profile.GameName);
                });
            }
            return true;
        }

        private string ProfileInfo(GameSaveConfig p) =>
            string.Format(L("ProfileInfo"), p.SavePaths.Count, backupService.GetBackupsByConfigId(p.ConfigId).Count);

        // Fullscreen ---------------------------------------------------------------------------

        private void ShowFullscreenProfiles()
        {
            RunMenu(L("Profiles"), () => L("ProfilesHint"), () =>
            {
                var entries = new List<Entry>
                {
                    new Entry("➕", L("NewProfile"), "", L("NewProfileDetail"), () =>
                    {
                        var created = CreateProfileInteractive();
                        if (created != null) OpenProfile(created);
                    })
                };
                entries.AddRange(backupService.GetAllProfiles().Select(p => new Entry("🗂", p.GameName, p.SavePaths.Count.ToString(),
                    ProfileInfo(p), () => OpenProfile(p)) { Tag = p }));
                return entries;
            },
            xLabel: L("RenameProfile"), onX: e => { if (e.Tag is GameSaveConfig p) RenameProfileInteractive(p); },
            yLabel: L("Delete"), onY: e => { if (e.Tag is GameSaveConfig p) DeleteProfileInteractive(p); });
        }

        // Desktop ------------------------------------------------------------------------------

        private class ProfileRow
        {
            public GameSaveConfig Config { get; set; }
            public string Name { get; set; }
            public string Info { get; set; }
        }

        private const string ProfileRowTemplate = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <StackPanel Margin='4,6'>
    <TextBlock Text='{Binding Name}' FontSize='15' FontWeight='SemiBold' Foreground='{DynamicResource TextBrush}'/>
    <TextBlock Text='{Binding Info}' FontSize='12' Opacity='0.7' Margin='0,2,0,0' Foreground='{DynamicResource TextBrush}'/>
  </StackPanel>
</DataTemplate>";

        private void ShowProfilesDesktop()
        {
            var window = PlayniteApi.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });
            window.Title = L("Profiles");
            window.Owner = PlayniteApi.Dialogs.GetCurrentAppWindow();
            window.Width = 860;
            window.Height = 640;
            window.MinWidth = 640;
            window.MinHeight = 440;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new Grid { Margin = new Thickness(20) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextElement.SetForeground(root, (System.Windows.Media.Brush)Application.Current.TryFindResource("TextBrush") ?? System.Windows.Media.Brushes.White);

            var hint = new TextBlock { Text = L("ProfilesHint"), TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12) };
            hint.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            root.Children.Add(hint);

            var list = new ListBox { ItemTemplate = (DataTemplate)XamlReader.Parse(ProfileRowTemplate) };
            Grid.SetRow(list, 1);
            root.Children.Add(list);

            var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            Grid.SetRow(buttons, 2);
            root.Children.Add(buttons);

            Button Make(string text, Action<GameSaveConfig> action, bool needsSelection = true)
            {
                var button = new Button { Content = text, MinWidth = 100, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 4, 0, 4) };
                button.Click += (s, e) =>
                {
                    var row = list.SelectedItem as ProfileRow;
                    if (needsSelection && row == null) return;
                    try { action(row?.Config); }
                    catch (Exception ex) { PlayniteApi.Dialogs.ShowErrorMessage(ex.Message, "Save Manager"); }
                    Refresh();
                };
                buttons.Children.Add(button);
                return button;
            }

            void Refresh()
            {
                var selected = (list.SelectedItem as ProfileRow)?.Config.ConfigId;
                var rows = backupService.GetAllProfiles()
                    .Select(p => new ProfileRow { Config = p, Name = p.GameName, Info = ProfileInfo(p) }).ToList();
                list.ItemsSource = rows;
                list.SelectedItem = rows.FirstOrDefault(r => r.Config.ConfigId == selected) ?? rows.FirstOrDefault();
            }

            Make(L("NewProfile"), _ =>
            {
                var created = CreateProfileInteractive();
                if (created != null) OpenProfile(created);
            }, false);
            Make(L("ManageProfile"), p => OpenProfile(p));
            Make(L("MenuQuickBackup"), p => QuickBackup(ProfileAsGame(p)));
            Make(L("RenameProfile"), p => RenameProfileInteractive(p));
            Make(L("Delete"), p => DeleteProfileInteractive(p));
            var close = new Button { Content = L("PromptBack"), MinWidth = 100, Padding = new Thickness(14, 7, 14, 7), Margin = new Thickness(8, 4, 0, 4), IsCancel = true };
            close.Click += (s, e) => window.Close();
            buttons.Children.Add(close);

            list.MouseDoubleClick += (s, e) =>
            {
                if (list.SelectedItem is ProfileRow row) { OpenProfile(row.Config); Refresh(); }
            };

            window.Content = root;
            Refresh();
            window.ShowDialog();
        }
    }
}
