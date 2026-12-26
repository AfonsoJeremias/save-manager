using System;
using System.Collections.Generic;

namespace SaveManager.Models
{
    public enum ScheduleFrequency
    {
        Daily = 0,
        Weekly = 1,
        Monthly = 2
    }

    /// <summary>Um agendamento de backup. Vários agendamentos podem existir ao mesmo tempo.</summary>
    public class BackupSchedule
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public bool Enabled { get; set; } = true;
        public ScheduleFrequency Frequency { get; set; } = ScheduleFrequency.Daily;

        /// <summary>Dias da semana (somente para Weekly).</summary>
        public List<DayOfWeek> Days { get; set; } = new List<DayOfWeek>();

        /// <summary>Dia do mês 1-31 (somente para Monthly). Se o mês for mais curto, usa o último dia.</summary>
        public int DayOfMonth { get; set; } = 1;

        public int Hour { get; set; } = 3;
        public int Minute { get; set; } = 0;

        /// <summary>Ids de jogos do Playnite incluídos. Vazio = todos os jogos com saves configurados.</summary>
        public List<Guid> GameIds { get; set; } = new List<Guid>();

        /// <summary>Inclui os jogos no agendamento (padrão: sim).</summary>
        public bool IncludeGames { get; set; } = true;

        /// <summary>0 = nenhum perfil, 1 = todos os perfis, 2 = somente os perfis escolhidos.</summary>
        public int ProfileMode { get; set; } = 0;

        /// <summary>ConfigIds dos perfis escolhidos (quando ProfileMode = 2).</summary>
        public List<Guid> ProfileIds { get; set; } = new List<Guid>();

        /// <summary>Envia o backup para a nuvem quando a sincronização estiver ativa.</summary>
        public bool UploadToCloud { get; set; } = true;

        /// <summary>Última ocorrência já executada (ou criação do agendamento).</summary>
        public DateTime LastRun { get; set; } = DateTime.Now;

        public string TimeText => $"{Hour:00}:{Minute:00}";

        /// <summary>
        /// Ocorrência mais recente (&lt;= now) deste agendamento, procurando até 62 dias atrás.
        /// Null quando nenhuma regra bate.
        /// </summary>
        public DateTime? LatestDueBefore(DateTime now)
        {
            for (int back = 0; back <= 62; back++)
            {
                var day = now.Date.AddDays(-back);
                var candidate = day.AddHours(Hour).AddMinutes(Minute);
                if (candidate > now) continue;
                if (Matches(day)) return candidate;
            }
            return null;
        }

        private bool Matches(DateTime day)
        {
            switch (Frequency)
            {
                case ScheduleFrequency.Weekly:
                    return Days != null && Days.Contains(day.DayOfWeek);
                case ScheduleFrequency.Monthly:
                    var target = Math.Min(Math.Max(1, DayOfMonth), DateTime.DaysInMonth(day.Year, day.Month));
                    return day.Day == target;
                default:
                    return true;
            }
        }

        /// <summary>True se existe uma ocorrência que ainda não foi executada.</summary>
        public bool IsDue(DateTime now)
        {
            if (!Enabled) return false;
            var due = LatestDueBefore(now);
            return due.HasValue && due.Value > LastRun;
        }
    }
}
