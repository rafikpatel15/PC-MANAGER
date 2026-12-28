using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PCManager.Downloads
{
    // The four categories (the user cut them down to these on 2026-12-28), the file types that fall
    // into each, and the folder each saves to: Downloads\PC Manager\<Category>, or the folder picked
    // for it in Settings > Downloads, used as it is (no category folder made inside it).
    public static class Categories
    {
        public static readonly string[] All = { "Video", "Audio", "Compressed", "Other" };

        static readonly Dictionary<string, string> byExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static Categories()
        {
            void Add(string cat, string exts) { foreach (var e in exts.Split(' ')) byExt[e] = cat; }
            Add("Video", "mp4 mkv webm avi mov wmv flv m4v mpg mpeg 3gp ts m2ts mts ogv vob");
            Add("Audio", "mp3 m4a aac wav flac ogg oga opus wma aiff aif mid midi amr");
            Add("Compressed", "zip rar 7z tar gz bz2 xz tgz zst cab lz lzma");
        }

        public static string Of(string fileName)
        {
            var ext = Path.GetExtension(fileName ?? "").TrimStart('.');
            return byExt.TryGetValue(ext, out var cat) ? cat : "Other";
        }

        // A saved download's category from before 2.3.9 (Documents, Pictures, Programs) is Other now.
        public static string Known(string category) =>
            Array.IndexOf(All, category) >= 0 ? category : "Other";

        public static string DefaultRoot => Path.Combine(DownloadsFolder(), "PC Manager");

        // The user's Downloads folder, wherever they have moved it.
        public static string DownloadsFolder()
        {
            try
            {
                var id = new Guid("374DE290-123F-4565-9164-39C4925E467B");
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out var p) == 0)
                {
                    var s = Marshal.PtrToStringUni(p);
                    Marshal.FreeCoTaskMem(p);
                    if (!string.IsNullOrEmpty(s)) return s;
                }
            }
            catch (Exception logEx) { Log.Error(logEx); }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        }

        [DllImport("shell32.dll")]
        static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }
}
