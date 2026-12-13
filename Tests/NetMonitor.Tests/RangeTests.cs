using NetMonitor.Service;
using NetMonitor.Service.Models;
using NetMonitor.Service.Services;

namespace NetMonitor.Tests;

/// <summary>
/// Les plages officielles, et les deux règles qu'elles portent.
///
/// C'est la règle Microsoft qui a coûté une IP bloquée par le pare-feu de
/// MCE-SERVER : une adresse de la liste officielle y était traitée comme une
/// inconnue, faute de liste chargée au bon moment.
/// </summary>
public class RangeTests
{
    private static MicrosoftIpRangeService Microsoft(params string[] cidrs)
    {
        var service = new MicrosoftIpRangeService(enabled: true, refreshHours: 24);
        service.SeedRanges(cidrs);
        return service;
    }

    private static GoogleIpRangeService Google(params string[] cidrs)
    {
        var service = new GoogleIpRangeService(enabled: true, refreshHours: 24);
        service.SeedRanges(cidrs);
        return service;
    }

    private static Severity Eval(
        string ip,
        MicrosoftIpRangeService? ms,
        GoogleIpRangeService? google,
        NetMonitorSettings settings,
        out IpOrigin origin)
        => SeverityScorer.Evaluate(ip, null, "Microsoft Corporation", "Microsoft Corporation",
                                   "Blacklist", Severity.Critical,
                                   settings, google, ms, null, out origin);

    [Fact]
    public void Microsoft_Officiel_Donne_Safe()
    {
        var ms = Microsoft("4.150.0.0/16");

        var sev = Eval("4.150.188.181", ms, null, new NetMonitorSettings(), out var origin);

        Assert.Equal(Severity.Safe, sev);
        Assert.Equal(IpOrigin.Microsoft, origin);
    }

    [Fact]
    public void Microsoft_Hors_Liste_N_Est_Pas_Safe()
    {
        var ms = Microsoft("4.150.0.0/16");

        var sev = Eval("20.190.1.1", ms, null, new NetMonitorSettings(), out _);

        Assert.NotEqual(Severity.Safe, sev);
    }

    [Fact]
    public void Plage_Desactivee_Ne_Reconnait_Rien()
    {
        var ms = new MicrosoftIpRangeService(enabled: false, refreshHours: 24);
        ms.SeedRanges(new[] { "4.150.0.0/16" });

        var sev = Eval("4.150.188.181", ms, null, new NetMonitorSettings(), out _);

        // Liste désactivée par le réglage : la règle 3 ne s'applique pas.
        Assert.NotEqual(Severity.Safe, sev);
    }

    [Fact]
    public void Google_Officiel_Donne_Bot()
    {
        var google = Google("66.249.64.0/19");

        var sev = SeverityScorer.Evaluate("66.249.66.1", "crawl-66-249-66-1.googlebot.com", null, null,
                                          "Blacklist", Severity.Critical,
                                          new NetMonitorSettings(), google, null, null, out var origin);

        Assert.Equal(Severity.Bot, sev);
        Assert.Equal(IpOrigin.Bot, origin);
    }

    [Fact]
    public void Google_Hors_Liste_Officielle_Reste_Blocable()
    {
        var google = Google("66.249.64.0/19");

        var sev = SeverityScorer.Evaluate("35.210.9.180", null, "Google LLC", "Google LLC",
                                          "Blacklist", Severity.Critical,
                                          new NetMonitorSettings(), google, null, null, out _);

        // Google Cloud n'est pas dans la liste des robots officiels : Critical.
        Assert.Equal(Severity.Critical, sev);
    }
}
