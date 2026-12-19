using NetMonitor.Service.Models;
using NetMonitor.Service.Services;

namespace NetMonitor.Service.Detectors;

public sealed class BlacklistIpDetector : IConnectionAwareDetector, IDetector
{
    public string Name => "Blacklist";
    private readonly ThreatIntelService _threatIntel;

    public BlacklistIpDetector(ThreatIntelService threatIntel)
    {
        _threatIntel = threatIntel;
    }

    // Appelé par ETW (Connexions établies)
    public DetectorResult? InspectConnection(ConnectionInfo ci, DetectorContext ctx)
    {
        if (_threatIntel.IsBlacklisted(ci.RemoteIp))
        {
            return new DetectorResult
            {
                IsThreat = true,
                Severity = Severity.Critical,
                Message = $"Connexion vers une IP blacklistée : {ci.RemoteIp}",
                Details = $"Processus : {ci.ProcessName} (PID {ci.Pid}) — Port distant : {ci.RemotePort}"
            };
        }
        return null;
    }

    // Appelé par WinDivert (Paquets bruts)
    public DetectorResult? Inspect(NetworkEvent evt, DetectorContext ctx)
    {
        // Si l'IP distante (source ou destination) est dans la blacklist
        if (_threatIntel.IsBlacklisted(evt.SourceIp))
        {
            return new DetectorResult
            {
                IsThreat = true,
                Severity = Severity.Critical,
                Message = $"Trafic entrant depuis une IP blacklistée : {evt.SourceIp}",
                Details = $"Port source : {evt.SourcePort} -> Port local : {evt.DestPort}"
            };
        }

        if (_threatIntel.IsBlacklisted(evt.DestIp))
        {
            // Un paquet local -> extérieur n'est pas toujours une « sortie » : sur un
            // port d'écoute (3306 = MySQL...), c'est la réponse du service à une
            // connexion entrante - c'est l'autre qui a demandé. Seul un SYN sans ACK
            // initie une connexion.
            bool tcp = evt.Protocol == TransportProtocol.Tcp;
            bool synSeul = tcp && (evt.TcpFlags & 0x02) != 0 && (evt.TcpFlags & 0x10) == 0;
            bool reponse = tcp && !synSeul && SocketOwner.EstEnEcoute(evt.SourcePort);

            string message =
                reponse ? $"Réponse à une connexion entrante d'une IP blacklistée : {evt.DestIp}"
              : synSeul ? $"Connexion sortante vers une IP blacklistée : {evt.DestIp}"
              :            $"Trafic sortant vers une IP blacklistée : {evt.DestIp}";

            return new DetectorResult
            {
                IsThreat = true,
                Severity = Severity.Critical,
                Message = message,
                Details = $"Port local : {evt.SourcePort} -> Port distant : {evt.DestPort}",
                EstReponse = reponse
            };
        }
        return null;
    }
}