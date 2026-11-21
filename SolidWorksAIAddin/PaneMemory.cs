using System;
using System.IO;
using System.Text;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// The pane's long-term memory: a plain-text work journal on disk
    /// (%AppData%\SolidWorksAIBridge\memory.md). The chat clients are
    /// stateless across SolidWorks restarts - every new session used to
    /// start blind, so works and fixes could not build on each other.
    /// Now the pane appends one compact entry per finished task (request,
    /// tool outcomes, the model's report) and injects the journal's tail
    /// into the model's system instruction on every request, so a new
    /// session knows what was built, what it measured and what failed
    /// before. The file is human-readable and hand-editable: delete a
    /// line and the pane forgets it. All IO is best-effort - a memory
    /// failure must never break the chat.
    /// </summary>
    internal static class PaneMemory
    {
        private static string FilePath
        {
            get
            {
                string dir = Path.Combine(
                    System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
                    "SolidWorksAIBridge");
                return Path.Combine(dir, "memory.md");
            }
        }

        internal static string DisplayPath => FilePath;

        /// <summary>The newest entries, up to maxChars, starting on an
        /// entry boundary. Empty when nothing is remembered yet.</summary>
        internal static string LoadTail(int maxChars = 6000)
        {
            try
            {
                string path = FilePath;
                if (!File.Exists(path)) return "";
                string all = File.ReadAllText(path, Encoding.UTF8);
                if (all.Length <= maxChars) return all.Trim();
                string tail = all.Substring(all.Length - maxChars);
                int boundary = tail.IndexOf("\n## ", StringComparison.Ordinal);
                if (boundary > 0) tail = tail.Substring(boundary + 1);
                return tail.Trim();
            }
            catch { return ""; }
        }

        /// <summary>Append one entry; trims the file when it grows past
        /// ~64 KB (keeps the newest ~300 lines).</summary>
        internal static void Append(string entry)
        {
            try
            {
                string path = FilePath;
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
                File.AppendAllText(path, "\n## " + stamp + "\n" + entry.Trim() + "\n", Encoding.UTF8);
                var info = new FileInfo(path);
                if (info.Length > 64 * 1024)
                {
                    string[] lines = File.ReadAllLines(path, Encoding.UTF8);
                    int keep = Math.Min(lines.Length, 300);
                    var sb = new StringBuilder();
                    for (int i = lines.Length - keep; i < lines.Length; i++)
                        sb.Append(lines[i]).Append('\n');
                    File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
                }
            }
            catch { /* memory is best-effort */ }
        }
    }
}
