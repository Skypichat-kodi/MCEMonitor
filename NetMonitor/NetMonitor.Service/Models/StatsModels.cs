using System;
using System.Collections.Generic;

namespace NetMonitor.Service.Models;

public sealed class IpStats
{
    public string Ip                { get; set; } = "";
    public int Count                { get; set; }
    public DateTime FirstSeen       { get; set; }
    public DateTime LastSeen        { get; set; }
    public string MaxSeverity       { get; set; } = "ok";
    public List<string> Detectors   { get; set; } = new();

    public string? Country          { get; set; }
    public string? CountryCode      { get; set; }
    public string? City             { get; set; }
    public string? Isp              { get; set; }
    public string? ReverseDns       { get; set; }
    public bool IsPrivate           { get; set; }
}

public sealed class CountryStats
{
    public string Country           { get; set; } = "";
    public string CountryCode       { get; set; } = "";
    public int Count                { get; set; }
    public int DistinctIps          { get; set; }
}

public sealed class DetectorStats
{
    public string Detector          { get; set; } = "";
    public int Count                { get; set; }
}

public sealed class IspStats
{
    public string Isp               { get; set; } = "";
    public string Country           { get; set; } = "";
    public string CountryCode       { get; set; } = "";
    public int Count                { get; set; }
}

/// <summary>
/// Bloc de statistiques pour un groupe (actives OU bloquées).
/// </summary>
public sealed class StatsBlock
{
    public int TotalAlerts                              { get; set; }
    public int DistinctIps                              { get; set; }
    public int DistinctCountries                        { get; set; }
    public string WorstSeverity                         { get; set; } = "ok";
    public List<IpStats> TopIps                         { get; set; } = new();
    public List<CountryStats> TopCountries              { get; set; } = new();
    public List<DetectorStats> TopDetectors             { get; set; } = new();
    public List<IspStats> TopIsps                       { get; set; } = new();
    public Dictionary<string, int> AlertsByCountryCode  { get; set; } = new();
}

public sealed class GlobalStats
{
    // --- Résumé global (toutes alertes) ---
    public int TotalAlerts                          { get; set; }
    public int DistinctIps                          { get; set; }
    public int DistinctCountries                    { get; set; }
    public string WorstSeverity                     { get; set; } = "ok";
    public DateTime GeneratedAt                     { get; set; } = DateTime.UtcNow;

    /// <summary>Pays sur l'ensemble des alertes, toutes périodes : carte et classement.</summary>
    public List<CountryStats> TopCountries          { get; set; } = new();
    public Dictionary<string, int> AlertsByCountryCode { get; set; } = new();

    public Dictionary<string, int> SeverityCounts   { get; set; } = new();
    public List<PortStats> TopLocalPorts            { get; set; } = new();
    public List<PortStats> TopRemotePorts           { get; set; } = new();
    public List<HourlyStats> ActivityByHour         { get; set; } = new();
    public Dictionary<TimeGranularity, List<TimeBucket>> ActivityByGranularity { get; set; } = new();
    public List<DailyStats> ActivityByDay           { get; set; } = new();
    public List<ProcessStats> TopProcesses          { get; set; } = new();
    public List<SeverityStat> SeverityDistribution  { get; set; } = new();
    public List<DetectorStats> TopDetectors         { get; set; } = new();
    public bool AutoBlockMode                       { get; set; }
    public StatsBlock Active                        { get; set; } = new();
    public StatsBlock Blocked                       { get; set; } = new();        

    /// <summary>
    /// Organisations classees par agressivite. Un acteur qui revient sans cesse avec
    /// beaucoup d adresses dit plus sur la qualite de son hebergement qu une IP isolee.
    /// </summary>
    public List<OrgAggressivite> TopAggressifs      { get; set; } = new();

    /// <summary>
    /// Top des FAI des IP bloquées « toutes en rouge » : Origine Blacklist,
    /// niveau IPsum ≥ 7 et sévérité Critical/High (la pastille de voie est rouge)
    /// — les adresses à considérer comme réellement malveillantes.
    /// </summary>
    public List<IspStats> TopIspsRouges             { get; set; } = new();
}
public sealed class PortStats
{
    public int Port                     { get; set; }
    public int Count                    { get; set; }
    public List<string> TopDetectors    { get; set; } = new();
}

public sealed class HourlyStats
{
    public int Hour             { get; set; }
    public int Count            { get; set; }
    public int CriticalCount    { get; set; }
}

public sealed class DailyStats
{
    public int DayOfWeek    { get; set; }
    public string DayName   { get; set; } = "";
    public int Count        { get; set; }
}

public sealed class ProcessStats
{
    public string ProcessName   { get; set; } = "";
    public int Count            { get; set; }
}

public sealed class SeverityStat
{
    public string Severity  { get; set; } = "";
    public int Count        { get; set; }
}

// ═══════════════════════════════════════════════════════════════
//  Granularités temporelles
// ═══════════════════════════════════════════════════════════════
public enum TimeGranularity { Hour, Day, Week, Month, Year }

public sealed class TimeBucket
{
    public DateTime BucketStart   { get; set; }
    public string   Label         { get; set; } = "";
    public int      Count         { get; set; }
    public int      CriticalCount { get; set; }
}

/// <summary>
/// Une organisation, vue par l agressivite de ses adresses.
/// </summary>
public sealed class OrgAggressivite
{
    /// <summary>Nom tel qu il est enregistre, apres nettoyage.</summary>
    public string Organisation      { get; set; } = "";

    public int IpCount              { get; set; }
    public int RetryCount           { get; set; }
    public int CountryCount         { get; set; }

    /// <summary>Indice de 0 a 100 : volume, insistance, diversite.</summary>
    public int Score                { get; set; }

    /// <summary>Vrai si l organisation est un service de scan d Internet connu.</summary>
    public bool EstScannerConnu     { get; set; }

    public List<string> Pays        { get; set; } = new();
}
