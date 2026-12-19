using System;
using System.Collections.Generic;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Xml.Linq;

public static class WakeEventReader
{
    public static WakeInfo GetLastWakeInfo()
    {
        var pt = LirePowerTroubleshooter();
        var s3 = LireRepriseS3();

        // Le plus récent des deux : un réveil depuis l'hibernation laisse un
        // Power-Troubleshooter, un réveil depuis une veille normale S3 n'en laisse
        // pas — il se lit sur Kernel-Power 130/131.
        if (s3 != null && (pt == null || s3.WakeTime > pt.WakeTime))
            return s3;

        return pt ?? new WakeInfo { WakeTime = DateTime.Now };
    }

    private static WakeInfo? LirePowerTroubleshooter()
    {
        var query = new EventLogQuery(
            "System",
            PathType.LogName,
            "*[System[Provider[@Name='Microsoft-Windows-Power-Troubleshooter'] and (EventID=1)]]"
        )
        {
            ReverseDirection = true
        };

        using var reader = new EventLogReader(query);
        var evt = reader.ReadEvent();

        if (evt == null)
            return null;

        // Les champs structurés de l'événement (XML) ne dépendent pas de la langue
        // de Windows : SleepTime, WakeTime, WakeSourceType, WakeSourceText,
        // WakeTimerOwner... Le texte du détail reste lu en secours.
        var champs = LireChamps(evt);

        string desc = Clean(evt.FormatDescription() ?? "");
        string[] lines = desc.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        DateTime wakeTime = evt.TimeCreated ?? DateTime.Now;
        DateTime sleepTime = wakeTime;

        string sleepState = "Inconnue";
        string wakeCause  = "Inconnue";

        foreach (var raw in lines)
        {
            string l = Clean(raw);

            if (l.StartsWith("Temps de veille", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDate(l, out var dt))
                    sleepTime = dt.ToLocalTime();
            }
            else if (l.StartsWith("Temps de réveil", StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDate(l, out var dt))
                    wakeTime = dt.ToLocalTime();
            }
            else if (l.StartsWith("État de veille", StringComparison.OrdinalIgnoreCase) ||
                     l.StartsWith("État du système", StringComparison.OrdinalIgnoreCase) ||
                     l.StartsWith("Sleep State", StringComparison.OrdinalIgnoreCase))
            {
                int p = l.IndexOf(':');
                if (p >= 0) sleepState = l[(p + 1)..].Trim();
            }
            else if (l.StartsWith("Source de réveil", StringComparison.OrdinalIgnoreCase))
            {
                int p = l.IndexOf(':');
                if (p >= 0) wakeCause = l[(p + 1)..].Trim();
            }
        }

        // Champs structurés : prioritaires quand ils sont présents.
        if (champs.TryGetValue("SleepTime", out var s) && TryParseIso(s, out var ds))
            sleepTime = ds.ToLocalTime();

        if (champs.TryGetValue("WakeTime", out var w) && TryParseIso(w, out var dw))
            wakeTime = dw.ToLocalTime();

        int sourceType = 0;
        if (champs.TryGetValue("WakeSourceType", out var st))
            int.TryParse(st, out sourceType);

        string sourceText = champs.TryGetValue("WakeSourceText", out var tx) ? tx.Trim() : "";
        string timerOwner = champs.TryGetValue("WakeTimerOwner", out var ow) ? ow.Trim() : "";

        // Durées d'écriture/lecture de l'hibernation : non nulles quand le réveil
        // vient d'une veille prolongée (S4) — la demande est alors reçue par le
        // BIOS, et Windows ne journalise pas qui l'a faite.
        long hiberLecture = 0, hiberEcriture = 0;
        if (champs.TryGetValue("HiberReadDuration", out var hl)) long.TryParse(hl, out hiberLecture);
        if (champs.TryGetValue("HiberWriteDuration", out var hc)) long.TryParse(hc, out hiberEcriture);
        bool depuisHibernation = hiberLecture > 0 || hiberEcriture > 0;

        return new WakeInfo
        {
            WakeTime = wakeTime,
            SleepTime = sleepTime,
            SleepDuration = wakeTime - sleepTime,

            SleepState = sleepState,
            WakeCause  = wakeCause,

            WakeSourceType  = sourceType,
            WakeSourceText  = sourceText,
            WakeTimerOwner  = timerOwner,
            DepuisHibernation = depuisHibernation
        };
    }

    /// <summary>
    /// Réveil depuis une veille normale (S3) : Windows n'écrit pas d'événement
    /// Power-Troubleshooter, mais Kernel-Power 130/131 au moment de la reprise ;
    /// l'entrée en veille est le dernier Kernel-Power 42 qui la précède.
    /// </summary>
    private static WakeInfo? LireRepriseS3()
    {
        try
        {
            var query = new EventLogQuery(
                "System",
                PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and (EventID=130 or EventID=131)]]"
            )
            {
                ReverseDirection = true
            };

            using var reader = new EventLogReader(query);
            var evt = reader.ReadEvent();

            if (evt == null)
                return null;

            DateTime wakeTime = (evt.TimeCreated ?? DateTime.Now).ToLocalTime();
            DateTime sleepTime = wakeTime;

            var q42 = new EventLogQuery(
                "System",
                PathType.LogName,
                "*[System[Provider[@Name='Microsoft-Windows-Kernel-Power'] and EventID=42]]"
            )
            {
                ReverseDirection = true
            };

            using var r42 = new EventLogReader(q42);

            for (int i = 0; i < 200; i++)
            {
                var e = r42.ReadEvent();
                if (e == null) break;

                DateTime t = (e.TimeCreated ?? DateTime.MinValue).ToLocalTime();
                if (t <= wakeTime) { sleepTime = t; break; }
            }

            return new WakeInfo
            {
                WakeTime = wakeTime,
                SleepTime = sleepTime,
                SleepDuration = wakeTime - sleepTime,
                SleepState = "S3",
                WakeCause  = "Inconnue",
                DepuisS3   = true
            };
        }
        catch { return null; }
    }

    /// <summary>Les paires Data Name='...' de l'événement, lues dans son XML.</summary>
    private static Dictionary<string, string> LireChamps(EventRecord evt)
    {
        var champs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            var doc = XDocument.Parse(evt.ToXml());

            foreach (var data in doc.Descendants())
            {
                if (data.Name.LocalName != "Data") continue;

                string? nom = data.Attribute("Name")?.Value;
                if (string.IsNullOrEmpty(nom)) continue;

                champs[nom] = data.Value;
            }
        }
        catch { }

        return champs;
    }

    /// <summary>Date ISO du XML (2026-12-19T02:00:00.0918217Z).</summary>
    private static bool TryParseIso(string texte, out DateTime dt)
        => DateTime.TryParse(texte, CultureInfo.InvariantCulture,
                             DateTimeStyles.RoundtripKind, out dt);

    private static string Clean(string s)
    {
        return new string(s.Where(c => !char.IsControl(c) || c == '\n').ToArray())
            .Replace("\u200E", "")
            .Replace("\u200F", "")
            .Replace("\u202A", "")
            .Replace("\u202B", "")
            .Replace("\u202C", "")
            .Trim();
    }

    private static bool TryParseDate(string line, out DateTime dt)
    {
        dt = DateTime.MinValue;

        int idx = line.IndexOf(':');
        if (idx < 0)
            return false;

        string raw = Clean(line[(idx + 1)..].Trim());

        return DateTime.TryParse(raw, out dt);
    }
}
