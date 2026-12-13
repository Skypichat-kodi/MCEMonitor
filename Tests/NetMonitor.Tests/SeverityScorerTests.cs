using NetMonitor.Service;
using NetMonitor.Service.Models;
using NetMonitor.Service.Services;

namespace NetMonitor.Tests;

/// <summary>
/// Le calculateur de sévérité, figé par des cas réels.

/// Chaque test porte le nom de la règle qu'il protège. Ils sont nés d'une matinée
/// entière passée à démonter la chaîne de décision sur MCE-SERVER : un motif
/// « google.com » qui blanchissait tous les clients Google, un scanner whitelisté
/// qui n'était reconnu que par son nom d'hôte, et deux fonctions de correspondance
/// qui ne disaient pas la même chose.
///
/// Les plages Microsoft, Google et Amazon ne sont pas couvertes : les services les
/// lisent depuis ProgramData, et les instancier en test demanderait un point
/// d'injection qui n'existe pas encore.
/// </summary>
public class SeverityScorerTests
{
    private static NetMonitorSettings Settings() => new();

    // ─────────────────────────────────────────────────────────────
    //  Motifs sûrs : la règle stricte du domaine
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void DomaineSur_Reconnu_Par_Suffixe()
    {
        var s = SeverityScorer.Evaluate("1.2.3.4", "www.google.com", null, null,
                                        "Blacklist", Severity.Critical,
                                        Settings(), null, null, null, out var origin);

        Assert.Equal(Severity.Safe, s);
    }

    /// <summary>
    /// Le défaut du 13 décembre : « google.com » retirait son extension et
    /// s'accrochait à « Google LLC ». Tous les clients Google passaient Safe,
    /// et vingt-huit IP bloquées à juste titre ont été relâchées.
    /// </summary>
    [Fact]
    public void MotifSur_Sans_Extension_Ne_Blanchit_Pas_Un_Fournisseur()
    {
        var s = SeverityScorer.Evaluate("35.210.9.180", null, "Google LLC", "Google LLC",
                                        "Blacklist", Severity.Critical,
                                        Settings(), null, null, null, out _);

        Assert.NotEqual(Severity.Safe, s);
        Assert.Equal(Severity.Critical, s);
    }

    // ─────────────────────────────────────────────────────────────
    //  Scanners : reconnus par leur nom, comme par leur domaine
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void Scanner_Reconnu_Par_Son_Domaine_Inverse()
    {
        var s = SeverityScorer.Evaluate("66.132.186.207", "207.186.132.66.censys-scanner.com", null, null,
                                        "Blacklist", Severity.Critical,
                                        Settings(), null, null, null, out var origin);

        Assert.Equal(Severity.Trusted, s);
        Assert.Equal(IpOrigin.Scanner, origin);
    }

    /// <summary>
    /// « ONYPHE SAS » ne ressemble à aucun nom d'hôte. Sans le rapprochement par
    /// nom de fournisseur, l'IP restait Critical et se faisait bloquer.
    /// </summary>
    [Fact]
    public void Scanner_Reconnu_Par_Son_Nom_De_Fournisseur()
    {
        var s = SeverityScorer.Evaluate("91.196.152.6", null, "ONYPHE SAS", "ONYPHE SAS",
                                        "Blacklist", Severity.Critical,
                                        Settings(), null, null, null, out var origin);

        Assert.Equal(Severity.Trusted, s);
        Assert.Equal(IpOrigin.Scanner, origin);
    }

    [Fact]
    public void Rapprochement_Par_Nom_Reserve_Aux_Scanners()
    {
        // « hydra » figure dans les motifs de robots, pas dans ceux des scanners.
        // Contrôlé ici : un ISP qui contient un mot de motif critique ne doit pas
        // devenir Critical par simple sous-chaîne.
        var s = SeverityScorer.Evaluate("1.2.3.4", null, "Bulsatcom SA", null,
                                        "Blacklist", Severity.Warning,
                                        Settings(), null, null, null, out _);

        Assert.Equal(Severity.Warning, s);   // pas de motif critique en sous-chaîne
    }

    // ─────────────────────────────────────────────────────────────
    //  Motifs critiques et liste blanche
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void MotifCritique_Reconnu_Par_Son_Domaine()
    {
        var s = SeverityScorer.Evaluate("1.2.3.4", "mail.bulsat.com", null, null,
                                        "Blacklist", Severity.Warning,
                                        Settings(), null, null, null, out _);

        Assert.Equal(Severity.Critical, s);
    }

    [Fact]
    public void ListeBlanche_Passe_Avant_Tout()
    {
        var settings = Settings();
        settings.WhitelistPatterns = new[] { "monserveur.fr" };

        var s = SeverityScorer.Evaluate("1.2.3.4", "www.monserveur.fr", null, null,
                                        "Blacklist", Severity.Critical,
                                        settings, null, null, null, out var origin);

        Assert.Equal(Severity.Whitelisted, s);
        Assert.Equal(IpOrigin.Whitelist, origin);
    }

    // ─────────────────────────────────────────────────────────────
    //  Défauts
    // ─────────────────────────────────────────────────────────────

    [Fact]
    public void Aucun_Motif_Garde_La_Severite_Du_Detecteur()
    {
        var s = SeverityScorer.Evaluate("1.2.3.4", null, "Orange S.A.", null,
                                        "Blacklist", Severity.Critical,
                                        Settings(), null, null, null, out _);

        Assert.Equal(Severity.Critical, s);
    }

    [Fact]
    public void Aucun_Motif_Et_Detecteur_Muet_Donne_Warning()
    {
        var s = SeverityScorer.Evaluate("1.2.3.4", null, "Orange S.A.", null,
                                        "Blacklist", Severity.Info,
                                        Settings(), null, null, null, out _);

        Assert.Equal(Severity.Warning, s);
    }

    [Fact]
    public void Reference_Nulle_Rend_La_Severite_Du_Detecteur()
    {
        var s = SeverityScorer.Evaluate("1.2.3.4", null, "Orange S.A.", null,
                                        "Blacklist", Severity.High,
                                        null!, null, null, null, out _);

        Assert.Equal(Severity.High, s);
    }
}
