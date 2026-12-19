using System;
using System.Diagnostics.Eventing.Reader;

namespace WakeMonitor
{
    public static class WakeEventFilter
    {
        // Vérifie si l'événement est un vrai réveil Power-Troubleshooter
        public static bool IsRealWakeEvent()
        {
            try
            {
                var query = new EventLogQuery(
                    "System",
                    PathType.LogName,
                    "*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and (EventID=1)]]"
                );

                using var reader = new EventLogReader(query);

                var evt = reader.ReadEvent();
                if (evt == null)
                    return false;

                return true;
            }
            catch
            {
                return false;
            }
        }

        // Détection d'une tentative WOL : Windows ne nomme pas la source du réveil
        public static bool IsWolAttempt()
        {
            try
            {
                var wake = WakeEventReader.GetLastWakeInfo();

                return wake.WakeSourceType == 0
                    && string.IsNullOrWhiteSpace(wake.WakeSourceText)
                    && string.IsNullOrWhiteSpace(wake.WakeTimerOwner);
            }
            catch
            {
                return false;
            }
        }
    }
}

