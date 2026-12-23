using System;
using System.Collections.Generic;

namespace NetMonitor.Service.Models
{
    /// <summary>
    /// Tout ce que NetMonitor sait d'une adresse IP, rassemblé pour la fiche « + ».
    ///
    /// Ces informations vivent éparpillées : intrusions actives, IP bloquées,
    /// historique des alertes, alertes ignorées, tentatives sur IP bloquée, cache
    /// géographique, listes officielles. GetIpDetails les réunit en un seul objet,
    /// pour que l'interface et la page web n'aient pas à recouper cinq tableaux.
    /// </summary>
    public sealed class IpDetails
    {
        public string Ip { get; set; } = "";

        /// <summary>Origine de l'adresse (Scanner, Blacklist, Microsoft…) — la même
        /// qui colore le badge « Origine » du tableau. Sert au bandeau de la fiche.</summary>
        public string Origine { get; set; } = "";

        // ─── Blocage ───
        public bool      EstBloquee         { get; set; }
        public DateTime? BloqueeLe          { get; set; }
        public string?   BloquePar          { get; set; }
        public string?   SeveriteBloquee    { get; set; }
        public string?   OrigineBloquee     { get; set; }
        public string?   RaisonBlocage      { get; set; }
        public string?   DetailsBlocage     { get; set; }
        public string?   SeveriteManuelle   { get; set; }
        public DateTime? SeveriteManuelleLe { get; set; }

        // ─── Tentatives après blocage ───
        public int       Tentatives         { get; set; }
        public DateTime? PremiereTentative  { get; set; }
        public DateTime? DerniereTentative  { get; set; }

        // ─── Activité ───
        public int       NombreAlertes      { get; set; }
        public int       NombreActives      { get; set; }
        public int       NombreIgnorees     { get; set; }
        public DateTime? PremiereVue        { get; set; }
        public DateTime? DerniereVue        { get; set; }
        public string?   DerniereSeverite   { get; set; }
        public string?   DernierDetecteur   { get; set; }
        public string?   DerniereRaison     { get; set; }
        public bool      EstSortant         { get; set; }

        /// <summary>Le trafic « sortant » répond en fait à une connexion entrante
        /// (port d'écoute local) — l'initiative vient de l'extérieur.</summary>
        public bool      EstReponse         { get; set; }
        public List<string> Processus       { get; set; } = new();

        // ─── Connexion observée ───
        public int       DernierPortDistant { get; set; }
        public int       DernierPortLocal   { get; set; }
        public List<int> PortsDistants      { get; set; } = new();
        public List<int> PortsLocaux        { get; set; } = new();
        public int       Pid                { get; set; }
        public string?   CheminProcessus    { get; set; }

        // ─── Géolocalisation ───
        public string?   Pays               { get; set; }
        public string?   CodePays           { get; set; }
        public string?   Ville              { get; set; }
        public string?   Fai                { get; set; }
        public string?   Organisation       { get; set; }
        public string?   NomInverse         { get; set; }
        public DateTime? ResoluLe           { get; set; }

        // ─── Confiance ───
        public bool      EstScannerConnu    { get; set; }
        public bool      SafeManuel         { get; set; }
        public List<AppartenanceListe> Listes { get; set; } = new();

        /// <summary>Niveau IPsum de l'adresse : nombre de listes noires où elle figure
        /// (0 si elle n'y est pas) — pour le logo coloré au-dessus du pays.</summary>
        public int IpsumNiveau { get; set; }

        /// <summary>Voie de capture de la dernière alerte : « ETW » ou « WinDivert » —
        /// pour le logo posé à droite de celui d'IPsum.</summary>
        public string Voie { get; set; } = "";

        /// <summary>Toutes les voies de capture qui ont vu cette adresse (ETW,
        /// WinDivert), sur l'ensemble de ses alertes : les deux logos de la fiche
        /// sont affichés quand l'IP a été vue par les deux.</summary>
        public List<string> Voies { get; set; } = new();

        // ─── Réseau (AS) ───
        /// <summary>L'AS de l'adresse et son arbre de voisins (RIPE Stat), ou null
        /// tant qu'il n'est pas résolu — la fiche le demande en arrière-plan à la
        /// première ouverture et le trouve au second appel.</summary>
        public AsInfo?   As                { get; set; }
    }

    /// <summary>L'IP figure-t-elle dans cette liste ?</summary>
    public sealed class AppartenanceListe
    {
        public string Nom      { get; set; } = "";
        public bool   Presente { get; set; }

        /// <summary>Libellé propre à la liste quand « oui / non » ne dit pas assez —
        /// pour IPsum : Critique / Warning / Sain / Inconnu (niveau de l'adresse).</summary>
        public string Libelle  { get; set; } = "";

        /// <summary>Ton du libellé : « critical », « warning », « ok », « unknown ».</summary>
        public string Ton      { get; set; } = "";
    }
}
