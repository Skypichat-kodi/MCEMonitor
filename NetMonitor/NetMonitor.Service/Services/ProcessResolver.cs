using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace NetMonitor.Service.Services;

public static class ProcessResolver
{
    private static readonly ConcurrentDictionary<int, (string Name, DateTime CachedAt)> _cache = new();
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(30);

    public static string Resolve(int pid)
    {
        if (pid <= 0) return "?";
        if (pid == 4) return "System";

        if (_cache.TryGetValue(pid, out var entry) && DateTime.UtcNow - entry.CachedAt < CacheTtl)
            return entry.Name;

        try
        {
            using var p = Process.GetProcessById(pid);
            var name = p.ProcessName;
            _cache[pid] = (name, DateTime.UtcNow);
            return name;
        }
        catch
        {
            _cache[pid] = ("<inaccessible>", DateTime.UtcNow);
            return "<inaccessible>";
        }
    }

    public static void ClearCache() => _cache.Clear();

    // ── Le chemin complet de l'exécutable d'un PID ──

    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder buffer, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    /// <summary>
    /// Le chemin complet de l'exécutable d'un PID, ou null si le processus est
    /// protégé ou déjà terminé.
    /// </summary>
    public static string? ResolvePath(int pid)
    {
        if (pid <= 0) return null;

        IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;

        try
        {
            var sb = new StringBuilder(1024);
            int taille = sb.Capacity;

            if (!QueryFullProcessImageName(h, 0, sb, ref taille) || taille <= 0) return null;

            return sb.ToString(0, taille);
        }
        catch { return null; }
        finally { CloseHandle(h); }
    }
}