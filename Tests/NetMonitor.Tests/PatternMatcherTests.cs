using NetMonitor.Service.Services;

namespace NetMonitor.Tests;

/// <summary>
/// La fonction de correspondance unique : deux règles, et une seule différence
/// entre les listes.
/// </summary>
public class PatternMatcherTests
{
    private static readonly string[] Scanners =
        { "shadowserver.org", "censys.io", "onyphe.com", "rapid7.com" };

    // ─── Règle du domaine, valable partout ───

    [Fact]
    public void Domaine_Exact()
    {
        Assert.True(PatternMatcher.Matches("onyphe.com", Scanners));
    }

    [Fact]
    public void Sous_Domaine()
    {
        Assert.True(PatternMatcher.Matches("wheeler.probe.onyphe.com", Scanners));
    }

    [Fact]
    public void Domaine_Voisin_Ne_Correspond_Pas()
    {
        // « pas-onyphe.com » se termine par « onyphe.com » sans en être un
        // sous-domaine : le point compte.
        Assert.False(PatternMatcher.Matches("pas-onyphe.com", Scanners));
    }

    /// <summary>
    /// Un motif joker reconnaît le domaine **et** ses sous-domaines.
    ///
    /// Le commentaire d'origine annonçait « *.infrawat.ch uniquement », mais le code
    /// acceptait aussi le domaine nu. On garde le comportement — un motif de scanner
    /// doit répondre pour le domaine comme pour ses sondes — et on corrige la
    /// promesse écrite, pas la machine.
    /// </summary>
    [Fact]
    public void Joker_Reconnait_Le_Domaine_Et_Ses_Sous_Domaines()
    {
        Assert.True(PatternMatcher.Matches("31-14-254-18.infrawat.ch", new[] { "*.infrawat.ch" }));
        Assert.True(PatternMatcher.Matches("infrawat.ch", new[] { "*.infrawat.ch" }));
        Assert.False(PatternMatcher.Matches("pas-infrawat.ch", new[] { "*.infrawat.ch" }));
    }

    // ─── Règle du fournisseur, sur demande seulement ───

    [Fact]
    public void Nom_De_Fournisseur_Refuse_Par_Defaut()
    {
        Assert.False(PatternMatcher.Matches("ONYPHE SAS", Scanners));
    }

    [Fact]
    public void Nom_De_Fournisseur_Accepte_Pour_Les_Scanners()
    {
        Assert.True(PatternMatcher.Matches("ONYPHE SAS", Scanners, accepterNomDeFournisseur: true));
    }

    [Fact]
    public void Nom_De_Fournisseur_Ignore_Les_Espaces_Et_Virgules()
    {
        Assert.True(PatternMatcher.Matches("The Shadowserver Foundation, Inc.", Scanners,
                                           accepterNomDeFournisseur: true));
    }

    [Fact]
    public void Motif_Trop_Court_Ne_S_Accroche_Pas()
    {
        // « .io » retiré laisse « 7 » : moins de quatre caractères, aucun rapprochement.
        Assert.False(PatternMatcher.Matches("orange s.a.", new[] { "7.io" },
                                            accepterNomDeFournisseur: true));
    }

    // ─── Robustesse ───

    [Fact]
    public void Valeur_Vide_Ou_Motifs_Nuls()
    {
        Assert.False(PatternMatcher.Matches(null, Scanners));
        Assert.False(PatternMatcher.Matches("   ", Scanners));
        Assert.False(PatternMatcher.Matches("onyphe.com", null));
        Assert.False(PatternMatcher.Matches("onyphe.com", Array.Empty<string>()));
    }

    [Fact]
    public void Comparaison_Insensible_A_La_Casse()
    {
        Assert.True(PatternMatcher.Matches("ONYPHE.COM", Scanners));
        Assert.True(PatternMatcher.Matches("onyphe.com", new[] { "ONYPHE.COM" }));
    }

    [Fact]
    public void MatchesAny_S_Arrete_A_La_Premiere_Correspondance()
    {
        var valeurs = new[] { "Orange S.A.", "wheeler.probe.onyphe.com", null };

        Assert.True(PatternMatcher.MatchesAny(valeurs, Scanners));
        Assert.False(PatternMatcher.MatchesAny(new[] { "Orange S.A." }, Scanners));
    }
}
