namespace NetMonitor.Service.Models;

public sealed class IntrusionEvent
{
    public DateTime Timestamp   { get; set; } = DateTime.UtcNow;
    public string Source        { get; set; } = "";       
    public Severity Severity    { get; set; }
    public string Message       { get; set; } = "";
    public string? RemoteIp     { get; set; }
    public int RemotePort       { get; set; }
    public int LocalPort        { get; set; }
    public int Pid              { get; set; }
    public string? ProcessName  { get; set; }
    public string? Details      { get; set; }
    public string? ProcessPath  { get; set; }   
    public string? TrustReason  { get; set; }   
    public string? Country      { get; set; }
    public string? CountryCode  { get; set; }
    public string? Isp          { get; set; }    
    public string? Org          { get; set; }   
    public string? ReverseDns   { get; set; }   
    public bool IsKnownScanner  { get; set; }
    public bool IsOutbound      { get; set; }

    /// <summary>Trafic sortant qui répond en réalité à une connexion entrante
    /// (port d'écoute local) : l'initiative vient de l'extérieur.</summary>
    public bool EstReponse      { get; set; }

    /// <summary>Voie de capture qui a produit l'alerte : « ETW » (connexion
    /// établie) ou « WinDivert » (paquet brut).</summary>
    public string Voie          { get; set; } = "";

    /// <summary>Origine de l'IP (Scanner / Crawler / Bot / Microsoft / Blacklist / Whitelist).</summary>
    public IpOrigin Origin      { get; set; } = IpOrigin.Unknown;

    /// <summary>
    /// Liste de confiance qui a fait retirer cette alerte : « Microsoft »,
    /// « Google », ou vide. Distincte de <see cref="Origin"/>, qui décrit la nature
    /// de l'IP et mélange scanners, robots et blacklist. Champ libre, pour accueillir
    /// d'autres listes plus tard.
    /// </summary>
    public string? TrustedList  { get; set; }
}