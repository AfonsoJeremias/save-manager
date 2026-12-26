using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Playnite.SDK;
using Playnite.SDK.Models;
using SaveManager.Models;

namespace SaveManager.Desktop
{
    /// <summary>Janela do Desktop para escolher os jogos incluídos em um agendamento.</summary>
    public static class GameSelectionDialog
    {
        public class Option
        {
            public Guid Id { get; set; }
            public string Name { get; set; }
            public bool IsSelected { get; set; }
        }

        private const string Template = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <CheckBox IsChecked='{Binding IsSelected, Mode=TwoWay}' Content='{Binding Name}' Margin='2,4' Foreground='{DynamicResource TextBrush}'/>
</DataTemplate>";

        /// <summary>Escolha dos perfis de um agendamento (ProfileMode = 2).</summary>
        public static bool ShowProfiles(IPlayniteAPI api, BackupSchedule schedule, IEnumerable<GameSaveConfig> profiles)
        {
            var options = profiles.OrderBy(p => p.GameName).Select(p => new Option
            {
                Id = p.ConfigId,
                Name = p.GameName,
                IsSelected = schedule.ProfileIds.Contains(p.ConfigId)
            }).ToList();

            if (!RunDialog(api, ResourceProvider.GetString("LOCSaveManagerProfiles"), options)) return false;
            schedule.ProfileIds = options.Where(o => o.IsSelected).Select(o => o.Id).ToList();
            return true;
        }

        /// <summary>Retorna true se o usuário confirmou. Selecionar todos equivale a "todos os jogos com saves".</summary>
        public static bool Show(IPlayniteAPI api, BackupSchedule schedule, IEnumerable<Game> games)
        {
            var options = games.OrderBy(g => g.Name).Select(g => new Option
            {
                Id = g.Id,
                Name = g.Name,
                IsSelected = schedule.GameIds.Count == 0 || schedule.GameIds.Contains(g.Id)
            }).ToList();

            if (!RunDialog(api, ResourceProvider.GetString("LOCSaveManagerGames"), options)) return false;
            var selected = options.Where(o => o.IsSelected).Select(o => o.Id).ToList();
            if (selected.Count == 0) return false; // nada marcado: mantém o que já estava
            schedule.GameIds.Clear();
            if (selected.Count != options.Count) schedule.GameIds.AddRange(selected);
            return true;
        }

        private static bool RunDialog(IPlayniteAPI api, string title, List<Option> options)
        {
            var window = api.Dialogs.CreateWindow(new WindowCreationOptions
            {
                ShowMinimizeButton = false,
                ShowMaximizeButton = false,
                ShowCloseButton = true
            });
            window.Title = title;
            window.Owner = api.Dialogs.GetCurrentAppWindow();
            window.Width = 540;
            window.Height = 640;
            window.WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var list = new ListBox { ItemsSource = options, ItemTemplate = (DataTemplate)XamlReader.Parse(Template) };
            root.Children.Add(list);

            var confirmed = false;
            var ok = new Button { Content = ResourceProvider.GetString("LOCSaveManagerBtnSave"), MinWidth = 90, Padding = new Thickness(12, 6, 12, 6), IsDefault = true };
            var cancel = new Button { Content = ResourceProvider.GetString("LOCSaveManagerBtnCancel"), MinWidth = 90, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0), IsCancel = true };
            ok.Click += (s, e) => { confirmed = true; window.Close(); };
            cancel.Click += (s, e) => window.Close();
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(ok);
            buttons.Children.Add(cancel);
            Grid.SetRow(buttons, 1);
            root.Children.Add(buttons);

            window.Content = root;
            window.ShowDialog();

            return confirmed;
        }
    }
}
