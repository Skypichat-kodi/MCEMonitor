using System;
using System.Linq;
using System.Reflection;

namespace SystemMonitor.Service.Web
{
    /// <summary>
    /// La version du service, annoncée sur chaque réponse HTTP.
    ///
    /// La fenêtre « Autres serveurs » de MCEMonitor lit cette en-tête sur le 401,
    /// au moment où elle identifie le module par son realm : aucune authentification
    /// n'est nécessaire, et la version affichée est bien celle du service qui répond.
    /// </summary>
    internal static class VersionHttp
    {
        public static readonly string Valeur = Lire();

        private static string Lire()
        {
            string complete = typeof(VersionHttp).Assembly
                .GetCustomAttributes(typeof(AssemblyInformationalVersionAttribute), false)
                .OfType<AssemblyInformationalVersionAttribute>()
                .FirstOrDefault()?.InformationalVersion ?? "";

            // GitVersion ajoute « +Branch.main.Sha.abc1234 » : on ne garde que le numéro.
            return complete.Split('+')[0].Split('-')[0];
        }
    }
}
