using System;
using System.Collections.Generic;

namespace NetMonitor.Service.Models
{
    /// <summary>
    /// Le réseau (système autonome) d'une adresse IP et ses voisins de routage,
    /// tels que RIPE Stat les décrit — la matière de l'arbre de la fiche.
    /// </summary>
    public sealed class AsInfo
    {
        public int Asn { get; set; }

        /// <summary>Nom de l'AS (titulaire RIPE, complété par PeeringDB à défaut).</summary>
        public string Nom { get; set; } = "";

        /// <summary>Le préfixe annoncé qui contient l'IP (ex. 95.214.52.0/23).</summary>
        public string Prefixe { get; set; } = "";

        public int NombreAmonts { get; set; }
        public int NombreAvals  { get; set; }
        public int NombrePairs  { get; set; }

        /// <summary>Les amonts (transit) retenus pour l'arbre, les plus puissants d'abord.</summary>
        public List<AsVoisin> Amonts { get; set; } = new();

        /// <summary>Les avals (clients).</summary>
        public List<AsVoisin> Avals { get; set; } = new();

        /// <summary>Les pairs (échanges) — quelques-uns, pour mémoire.</summary>
        public List<AsVoisin> Pairs { get; set; } = new();

        public DateTime ResoluLe { get; set; }
    }

    /// <summary>Un AS voisin — l'autre extrémité d'un lien de routage.</summary>
    public sealed class AsVoisin
    {
        public int Asn { get; set; }

        /// <summary>Nom de l'AS (PeeringDB), vide si inconnu.</summary>
        public string Nom { get; set; } = "";

        /// <summary>Le « power » de RIPE Stat : le poids du lien dans les tables de routage.</summary>
        public long Power { get; set; }

        /// <summary>Les propres amonts de ce voisin (un cran plus haut) — rempli
        /// pour les principaux amonts seulement.</summary>
        public List<AsVoisin> Amonts { get; set; } = new();
    }
}
