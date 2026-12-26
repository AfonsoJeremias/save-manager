using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using Playnite.SDK;
using SaveManager.Models;

namespace SaveManager.ViewModels
{
    /// <summary>Linha do editor de agendamentos (tela de configurações do Desktop).</summary>
    public class ScheduleItemViewModel : ObservableObject
    {
        private readonly Func<BackupSchedule, string> describe;

        public BackupSchedule Model { get; }

        public IEnumerable<int> HourOptions => Enumerable.Range(0, 24);
        public IEnumerable<int> MinuteOptions => Enumerable.Range(0, 60);
        public IEnumerable<int> DayOfMonthOptions => Enumerable.Range(1, 31);

        public string MondayLabel { get; }
        public string TuesdayLabel { get; }
        public string WednesdayLabel { get; }
        public string ThursdayLabel { get; }
        public string FridayLabel { get; }
        public string SaturdayLabel { get; }
        public string SundayLabel { get; }

        public ICommand RemoveCommand { get; }
        public ICommand RunNowCommand { get; }
        public ICommand ChooseGamesCommand { get; }
        public ICommand AllGamesCommand { get; }
        public ICommand ChooseProfilesCommand { get; }

        /// <summary>Perfis só aparecem quando a opção está ativada nas configurações.</summary>
        public bool ProfilesEnabled { get; }

        public ScheduleItemViewModel(BackupSchedule model, CultureInfo culture, Func<BackupSchedule, string> describe,
            Action<ScheduleItemViewModel> onRemove, Action<ScheduleItemViewModel> onRunNow, Action<ScheduleItemViewModel> onChooseGames,
            Action<ScheduleItemViewModel> onChooseProfiles = null, bool profilesEnabled = false)
        {
            Model = model;
            this.describe = describe;
            ProfilesEnabled = profilesEnabled;
            ChooseProfilesCommand = new RelayCommand(() => onChooseProfiles?.Invoke(this));

            MondayLabel = DayName(culture, DayOfWeek.Monday);
            TuesdayLabel = DayName(culture, DayOfWeek.Tuesday);
            WednesdayLabel = DayName(culture, DayOfWeek.Wednesday);
            ThursdayLabel = DayName(culture, DayOfWeek.Thursday);
            FridayLabel = DayName(culture, DayOfWeek.Friday);
            SaturdayLabel = DayName(culture, DayOfWeek.Saturday);
            SundayLabel = DayName(culture, DayOfWeek.Sunday);

            RemoveCommand = new RelayCommand(() => onRemove(this));
            RunNowCommand = new RelayCommand(() => onRunNow(this));
            ChooseGamesCommand = new RelayCommand(() => onChooseGames(this));
            AllGamesCommand = new RelayCommand(() =>
            {
                Model.GameIds.Clear();
                RefreshGames();
            });
        }

        private static string DayName(CultureInfo culture, DayOfWeek day) => culture.DateTimeFormat.GetAbbreviatedDayName(day);

        public string Summary => describe(Model);

        public bool Enabled
        {
            get => Model.Enabled;
            set
            {
                Model.Enabled = value;
                if (value) Model.LastRun = DateTime.Now; // não executa ocorrências antigas ao reativar
                OnPropertyChanged();
            }
        }

        public int FrequencyIndex
        {
            get => (int)Model.Frequency;
            set
            {
                Model.Frequency = (ScheduleFrequency)value;
                if (Model.Frequency == ScheduleFrequency.Weekly && Model.Days.Count == 0) Model.Days.Add(DayOfWeek.Sunday);
                Touch();
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsWeekly));
                OnPropertyChanged(nameof(IsMonthly));
                RefreshDays();
            }
        }

        public bool IsWeekly => Model.Frequency == ScheduleFrequency.Weekly;
        public bool IsMonthly => Model.Frequency == ScheduleFrequency.Monthly;

        public int Hour
        {
            get => Model.Hour;
            set { Model.Hour = value; Touch(); OnPropertyChanged(); }
        }

        public int Minute
        {
            get => Model.Minute;
            set { Model.Minute = value; Touch(); OnPropertyChanged(); }
        }

        public int DayOfMonth
        {
            get => Model.DayOfMonth;
            set { Model.DayOfMonth = value; Touch(); OnPropertyChanged(); }
        }

        public bool IncludeGames
        {
            get => Model.IncludeGames;
            set { Model.IncludeGames = value; OnPropertyChanged(); }
        }

        /// <summary>0 = nenhum perfil, 1 = todos os perfis, 2 = perfis escolhidos.</summary>
        public int ProfileModeIndex
        {
            get => Model.ProfileMode;
            set
            {
                Model.ProfileMode = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsProfileSelection));
                RefreshProfiles();
            }
        }

        public bool IsProfileSelection => ProfilesEnabled && Model.ProfileMode == 2;

        public string ProfilesSummary => string.Format(ResourceProvider.GetString("LOCSaveManagerNProfiles"), Model.ProfileIds.Count);

        public void RefreshProfiles() => OnPropertyChanged(nameof(ProfilesSummary));

        public bool UploadToCloud
        {
            get => Model.UploadToCloud;
            set { Model.UploadToCloud = value; OnPropertyChanged(); }
        }

        public bool Monday { get => HasDay(DayOfWeek.Monday); set => SetDay(DayOfWeek.Monday, value); }
        public bool Tuesday { get => HasDay(DayOfWeek.Tuesday); set => SetDay(DayOfWeek.Tuesday, value); }
        public bool Wednesday { get => HasDay(DayOfWeek.Wednesday); set => SetDay(DayOfWeek.Wednesday, value); }
        public bool Thursday { get => HasDay(DayOfWeek.Thursday); set => SetDay(DayOfWeek.Thursday, value); }
        public bool Friday { get => HasDay(DayOfWeek.Friday); set => SetDay(DayOfWeek.Friday, value); }
        public bool Saturday { get => HasDay(DayOfWeek.Saturday); set => SetDay(DayOfWeek.Saturday, value); }
        public bool Sunday { get => HasDay(DayOfWeek.Sunday); set => SetDay(DayOfWeek.Sunday, value); }

        public string GamesSummary => Model.GameIds.Count == 0
            ? ResourceProvider.GetString("LOCSaveManagerAllGamesWithSaves")
            : string.Format(ResourceProvider.GetString("LOCSaveManagerNGames"), Model.GameIds.Count);

        public void RefreshGames() => OnPropertyChanged(nameof(GamesSummary));

        private bool HasDay(DayOfWeek day) => Model.Days.Contains(day);

        private void SetDay(DayOfWeek day, bool value)
        {
            if (value && !Model.Days.Contains(day)) Model.Days.Add(day);
            if (!value) Model.Days.Remove(day);
            Touch();
            OnPropertyChanged(day.ToString());
            OnPropertyChanged(nameof(Summary));
        }

        private void RefreshDays()
        {
            foreach (var d in new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" }) OnPropertyChanged(d);
        }

        /// <summary>Qualquer mudança nas regras reinicia a contagem, para não disparar ocorrências do passado.</summary>
        private void Touch()
        {
            Model.LastRun = DateTime.Now;
            OnPropertyChanged(nameof(Summary));
        }
    }
}
