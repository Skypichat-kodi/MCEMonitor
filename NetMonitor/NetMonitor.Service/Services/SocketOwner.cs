using System;
using System.Net;
using System.Runtime.InteropServices;
using NetMonitor.Service.Models;

namespace NetMonitor.Service.Services;

/// <summary>
/// Retrouve le processus qui possède une connexion, via la table des sockets de
/// Windows (iphlpapi). Un paquet brut (WinDivert) ne porte pas de PID : la table
/// le donne à partir des extrémités de la connexion (port local, port distant,
/// adresse distante).
///
/// Pour une vraie sortie, c'est le processus qui a appelé connect(). Pour une
/// réponse à une connexion entrante (le SYN-ACK ou les données d'un service
/// d'écoute), on retombe sur le processus qui écoute le port local — c'est lui
/// qui émet le paquet sortant.
/// </summary>
public static class SocketOwner
{
    private const int AF_INET = 2;
    private const int AF_INET6 = 23;
    private const int TCP_TABLE_OWNER_PID_ALL = 5;
    private const int UDP_TABLE_OWNER_PID = 1;
    private const int ETAT_ECOUTE = 2;

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr pTcpTable, ref int dwOutBufLen,
                                                   bool sort, int ipVersion, int tblClass, uint reserved);

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedUdpTable(IntPtr pUdpTable, ref int dwOutBufLen,
                                                   bool sort, int ipVersion, int tblClass, uint reserved);

    /// <summary>
    /// Le PID du processus propriétaire de la connexion, ou 0 s'il n'est pas trouvé
    /// (table illisible, connexion déjà fermée).
    /// </summary>
    public static int TrouverPid(TransportProtocol protocole,
                                 string? localIp, int localPort,
                                 string? remoteIp, int remotePort)
    {
        if (localPort <= 0) return 0;

        return protocole == TransportProtocol.Udp
            ? TrouverUdp(localPort)
            : TrouverTcp(localIp, localPort, remoteIp, remotePort);
    }

    private static int TrouverTcp(string? localIp, int localPort, string? remoteIp, int remotePort)
    {
        IntPtr buf = IntPtr.Zero;

        try
        {
            int taille = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref taille, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (taille <= 0) return 0;

            buf = Marshal.AllocHGlobal(taille);
            if (GetExtendedTcpTable(buf, ref taille, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                return 0;

            int nb = Marshal.ReadInt32(buf);
            IntPtr p = buf + 4;   // première entrée MIB_TCPROW_OWNER_PID (24 octets)

            int pidEcoute = 0;
            int pidLocal  = 0;

            for (int i = 0; i < nb; i++, p += 24)
            {
                int lp = LirePort(Marshal.ReadInt32(p + 8));
                if (lp != localPort) continue;

                int pid = Marshal.ReadInt32(p + 20);
                if (pid <= 0) continue;

                int etat = Marshal.ReadInt32(p);
                if (etat == ETAT_ECOUTE) pidEcoute = pid;

                int rp = LirePort(Marshal.ReadInt32(p + 16));
                string adresse = LireAdresse(Marshal.ReadInt32(p + 12));

                if (rp == remotePort
                    && (string.IsNullOrWhiteSpace(remoteIp) || adresse == remoteIp))
                    return pid;

                if (pidLocal == 0) pidLocal = pid;
            }

            // Pas d'extrémité exacte (connexion déjà fermée) : le service à l'écoute
            // du port local reste la meilleure réponse.
            return pidEcoute != 0 ? pidEcoute : pidLocal;
        }
        catch { return 0; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    /// <summary>
    /// Un service écoute-t-il sur ce port TCP local ? Sert à reconnaître la réponse
    /// d'un service (son port d'écoute) à une connexion entrante — l'initiative vient
    /// de l'extérieur, pas de la machine.
    /// </summary>
    public static bool EstEnEcoute(int localPort)
    {
        if (localPort <= 0) return false;

        return EcouteV4(localPort) || EcouteV6(localPort);
    }

    private static bool EcouteV4(int localPort)
    {
        IntPtr buf = IntPtr.Zero;

        try
        {
            int taille = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref taille, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0);
            if (taille <= 0) return false;

            buf = Marshal.AllocHGlobal(taille);
            if (GetExtendedTcpTable(buf, ref taille, false, AF_INET, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                return false;

            int nb = Marshal.ReadInt32(buf);
            IntPtr p = buf + 4;

            for (int i = 0; i < nb; i++, p += 24)
            {
                if (Marshal.ReadInt32(p) != ETAT_ECOUTE) continue;
                if (LirePort(Marshal.ReadInt32(p + 8)) == localPort) return true;
            }

            return false;
        }
        catch { return false; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    /// <summary>
    /// Un service peut écouter en IPv6 double pile (Caddy le fait sur :443) : la
    /// table IPv4 seule ne voit alors aucun écouteur. Entrées MIB_TCP6ROW_OWNER_PID :
    /// 56 octets, port local à +20, état à +48.
    /// </summary>
    private static bool EcouteV6(int localPort)
    {
        IntPtr buf = IntPtr.Zero;

        try
        {
            int taille = 0;
            GetExtendedTcpTable(IntPtr.Zero, ref taille, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0);
            if (taille <= 0) return false;

            buf = Marshal.AllocHGlobal(taille);
            if (GetExtendedTcpTable(buf, ref taille, false, AF_INET6, TCP_TABLE_OWNER_PID_ALL, 0) != 0)
                return false;

            int nb = Marshal.ReadInt32(buf);
            IntPtr p = buf + 4;

            for (int i = 0; i < nb; i++, p += 56)
            {
                if (Marshal.ReadInt32(p + 48) != ETAT_ECOUTE) continue;
                if (LirePort(Marshal.ReadInt32(p + 20)) == localPort) return true;
            }

            return false;
        }
        catch { return false; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    private static int TrouverUdp(int localPort)
    {
        IntPtr buf = IntPtr.Zero;

        try
        {
            int taille = 0;
            GetExtendedUdpTable(IntPtr.Zero, ref taille, false, AF_INET, UDP_TABLE_OWNER_PID, 0);
            if (taille <= 0) return 0;

            buf = Marshal.AllocHGlobal(taille);
            if (GetExtendedUdpTable(buf, ref taille, false, AF_INET, UDP_TABLE_OWNER_PID, 0) != 0)
                return 0;

            int nb = Marshal.ReadInt32(buf);
            IntPtr p = buf + 4;   // première entrée MIB_UDPROW_OWNER_PID (12 octets)

            for (int i = 0; i < nb; i++, p += 12)
            {
                if (LirePort(Marshal.ReadInt32(p + 4)) != localPort) continue;

                int pid = Marshal.ReadInt32(p + 8);
                if (pid > 0) return pid;
            }

            return 0;
        }
        catch { return 0; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); }
    }

    // Les ports de la table sont en ordre réseau dans les 16 bits bas du DWORD.
    private static int LirePort(int valeur)
        => ((valeur & 0xFF) << 8) | ((valeur >> 8) & 0xFF);

    private static string LireAdresse(int valeur)
        => new IPAddress(BitConverter.GetBytes(valeur)).ToString();
}
