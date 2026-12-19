using System;

public class WakeInfo
{
    // --- Données brutes Windows ---
    public DateTime WakeTime { get; set; }
    public DateTime SleepTime { get; set; }
    public TimeSpan SleepDuration { get; set; }

    // --- NOUVEAU : séparation correcte ---
    // État précédent : S3 / S4 / S0ix
    public string SleepState { get; set; } = "Inconnue";

    // Cause réelle du réveil : Power Button / USB / WOL / Timer
    public string WakeCause { get; set; } = "Inconnue";

    // --- Compatibilité avec ton code existant ---
    // Ton Program.cs utilise encore "Cause"
    // ? on le mappe automatiquement sur WakeCause
    public string Cause
    {
        get => WakeCause;
        set => WakeCause = value;
    }

    // Nombre d'événements dans /lastwake (0 = Windows n'a rien enregistré)
    public int LastWakeCount { get; set; } = -1;

    // La carte réseau supporte-t-elle le WOL ? (wake_programmable)
    public bool NicSupportsWol { get; set; } = false;

    // --- Champs structurés de l'événement Power-Troubleshooter 1 ---
    // 0 = inconnue, 1 = bouton, 3 = veille vers hibernation, 5 = périphérique, 6 = minuterie
    public int WakeSourceType { get; set; } = 0;
    public string WakeSourceText { get; set; } = "";
    public string WakeTimerOwner { get; set; } = "";

    // Réveil depuis une veille prolongée (S4) : la demande a été reçue par le BIOS,
    // Windows ne sait pas d'où elle vient.
    public bool DepuisHibernation { get; set; } = false;

    // Réveil depuis une veille normale (S3), lu sur Kernel-Power 130/131 : Windows
    // n'écrit alors aucun événement Power-Troubleshooter.
    public bool DepuisS3 { get; set; } = false;

    // --- Détection intelligente ---
    // True si on estime que le réveil est un WOL mal classé par Windows
    public bool IsLikelyWol { get; set; } = false;

    // Cause corrigée (si WOL probable)
    public string CorrectedCause
    {
        get
        {
            if (IsLikelyWol)
                return "Wake-on-LAN (classification Windows incorrecte)";

            return WakeCause;
        }
    }
}

