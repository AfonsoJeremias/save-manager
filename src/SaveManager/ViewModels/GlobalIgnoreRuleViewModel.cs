using System;
using System.Collections.Generic;
using System.Windows.Input;
using Playnite.SDK;
using SaveManager.Models;

namespace SaveManager.ViewModels
{
    public class ProfileOption
    {
        public Guid Id { get; set; }
        public string Name { get; set; }
    }

    /// <summary>Linha da lista "Ignorar por nome" na tela de configurações.</summary>
    public class GlobalIgnoreRuleViewModel : ObservableObject
    {
        public GlobalIgnoreRule Model { get; }
        public IList<ProfileOption> ProfileOptions { get; }
        public ICommand RemoveCommand { get; }

        public GlobalIgnoreRuleViewModel(GlobalIgnoreRule model, IList<ProfileOption> profiles, Action<GlobalIgnoreRuleViewModel> onRemove)
        {
            Model = model;
            ProfileOptions = profiles;
            RemoveCommand = new RelayCommand(() => onRemove(this));
        }

        public string Pattern => Model.Pattern;

        public int ScopeIndex
        {
            get => (int)Model.Scope;
            set
            {
                Model.Scope = (IgnoreScope)value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOneProfile));
            }
        }

        public bool IsOneProfile => Model.Scope == IgnoreScope.OneProfile;

        public Guid ProfileId
        {
            get => Model.ProfileId;
            set { Model.ProfileId = value; OnPropertyChanged(); }
        }
    }
}
