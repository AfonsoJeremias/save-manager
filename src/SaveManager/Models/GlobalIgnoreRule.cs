using System;

namespace SaveManager.Models
{
    /// <summary>Onde uma regra global de "ignorar por nome" é aplicada.</summary>
    public enum IgnoreScope
    {
        AllGames = 0,
        AllProfiles = 1,
        GamesAndProfiles = 2,
        OneProfile = 3
    }

    /// <summary>Nome (com * e ?) de arquivos/pastas ignorados nos backups, com a regra de onde vale.</summary>
    public class GlobalIgnoreRule
    {
        public string Pattern { get; set; }

        public IgnoreScope Scope { get; set; } = IgnoreScope.GamesAndProfiles;

        /// <summary>ConfigId do perfil (somente para IgnoreScope.OneProfile).</summary>
        public Guid ProfileId { get; set; }

        public bool AppliesTo(GameSaveConfig config)
        {
            if (config == null) return false;
            switch (Scope)
            {
                case IgnoreScope.AllGames: return !config.IsProfile;
                case IgnoreScope.AllProfiles: return config.IsProfile;
                case IgnoreScope.OneProfile: return config.IsProfile && config.ConfigId == ProfileId;
                default: return true;
            }
        }
    }
}
