using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace PCManager.Downloads
{
    // The seven categories, the file types that fall into each, and the folder each saves to
    // (Downloads\PC Manager\<Category> unless changed in settings).
    public static class Categories
    {
        public static readonly string[] All = { "Video", "Audio", "Documents", "Pictures", "Compressed", "Programs", "Other" };

        static readonly Dictionary<string, string> byExt = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        static Categories()
        {
            void Add(string cat, string exts) { foreach (var e in exts.Split(' ')) byExt[e] = cat; }
            Add("Video", "mp4 mkv webm avi mov wmv flv m4v mpg mpeg 3gp ts m2ts mts ogv vob");
            Add("Audio", "mp3 m4a aac wav flac ogg oga opus wma aiff aif mid midi amr");
            Add("Documents", "pdf doc docx xls xlsx ppt pptx txt rtf odt ods odp csv epub md xps djvu");
            Add("Pictures", "jpg jpeg png gif webp bmp svg tif tiff heic heif ico avif raw psd");
            Add("Compressed", "zip rar 7z tar gz bz2 xz tgz zst cab lz lzma");
            Add("Programs", "exe msi msix msixbundle appx appxbundle apk dmg iso img bat cmd deb rpm jar");
        }

        public static string Of(string fileName)
        {
            var ext = Path.GetExtension(fileName ?? "").TrimStart('.');
            return byExt.TryGetValue(ext, out var cat) ? cat : "Other";
        }

        // Which category a MIME type suggests, for files whose name has no extension.
        public static string OfMime(string mime)
        {
            if (string.IsNullOrEmpty(mime)) return "Other";
            if (mime.StartsWith("video/")) return "Video";
            if (mime.StartsWith("audio/")) return "Audio";
            if (mime.StartsWith("image/")) return "Pictures";
            if (mime.Contains("pdf") || mime.StartsWith("text/") || mime.Contains("document") || mime.Contains("msword")) return "Documents";
            if (mime.Contains("zip") || mime.Contains("compressed") || mime.Contains("x-tar") || mime.Contains("gzip")) return "Compressed";
            if (mime.Contains("msdownload") || mime.Contains("x-msi") || mime.Contains("android.package")) return "Programs";
            return "Other";
        }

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
