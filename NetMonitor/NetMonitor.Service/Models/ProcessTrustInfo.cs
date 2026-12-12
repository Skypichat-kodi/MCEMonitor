namespace NetMonitor.Service.Models;

/// <summary>
/// Entrée de la whitelist des processus approuvés.
/// </summary>
public sealed class ProcessTrustInfo
{
    /// <summary>Nom du processus (ex: "chrome").</summary>
    public string Name { get; set; } = "";

    /// <summary>Chemin complet attendu (ex: C:\Program Files\Google\Chrome\Application\chrome.exe).</summary>
    public string Path { get; set; } = "";

    /// <summary>Hash SHA-256 du binaire (hex minuscule). Vide = non vérifié.</summary>
    public string Sha256 { get; set; } = "";

    /// <summary>Éditeur attendu (subject Authenticode). Vide = non vérifié.</summary>
    public string Publisher { get; set; } = "";

    /// <summary>
    /// Autorisation par le seul chemin : ni l'empreinte ni la signature ne sont
    /// comparées. Une recompilation ne ramène donc plus le processus dans la liste
    /// des examens — au prix du contrôle dont on se prive.
    /// </summary>
    public bool ConfianceParChemin { get; set; }

    /// <summary>Si false, l'entrée est ignorée (permet de désactiver une règle sans la supprimer).</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Résultat de la vérification d'un processus.
/// </summary>
public enum ProcessTrustLevel
{
    /// <summary>Processus approuvé (nom + chemin + hash/signature OK).</summary>
    Trusted,

    /// <summary>Processus inconnu (pas dans la whitelist).</summary>
    Unknown,

    /// <summary>Processus avec un nom whitelisté mais chemin/hash différents → tentative d'usurpation.</summary>
    Spoofed,

    /// <summary>Processus système critique (PID 4, 0).</summary>
    System
}

public sealed class ProcessTrustResult
{
    public ProcessTrustLevel Level { get; init; }
    public string ProcessName { get; init; } = "";
    public string? FullPath { get; init; }
    public string? Sha256 { get; init; }
    public string? Publisher { get; init; }
    public string? MatchedEntry { get; init; }  // nom de l'entrée whitelist qui a matché
    public string? Reason { get; init; }        // raison du spoof / unknown

    /// <summary>
    /// Code d'erreur Win32 remonté par OpenProcess / QueryFullProcessImageName.
    /// 0    = succès
    /// 5    = ERROR_ACCESS_DENIED   → processus protégé (PPL) ou droits insuffisants
    /// 87   = ERROR_INVALID_PARAMETER → PID inexistant (processus déjà terminé)
    /// 6    = ERROR_INVALID_HANDLE
    /// autre = voir https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes
    /// </summary>
    public int Win32Error { get; init; }
}