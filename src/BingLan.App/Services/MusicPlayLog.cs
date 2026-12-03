using System.IO;

namespace BingLan.App.Services;

/// <summary>
/// Start-of-playback diagnostic log for the online music chain
/// (kept as a permanent, low-frequency feature: it only records the
/// double-click → inspect → engine open → start-guard steps).
/// One line per step: timestamp, step name, source / track name /
/// elapsed / status only — NEVER a stream URL in full and never any
/// credential. Lives next to the other widget data at
/// %LocalAppData%\BingLanWidgets\music-play.log. All failures to
/// write are swallowed: logging must never break playback.
/// </summary>
internal static class MusicPlayLog
{
    private static readonly object Gate = new();
    private static readonly string LogPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BingLanWidgets", "music-play.log");

    public static void Write(string step, string detail)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(LogPath)!);
                File.AppendAllText(LogPath,
                    $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{step}] {detail}\n");
            }
        }
        catch (Exception)
        {
            // Diagnostic only — never let a log failure surface.
        }
    }

    /// <summary>Short identity of a track for log lines: source + id + name, no URL.</summary>
    public static string Describe(string source, string id, string name) =>
        $"src={source} id={id} name=《{name}》";
}
