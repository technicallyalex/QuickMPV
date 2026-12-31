using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

internal sealed class BrowserThumbnailCache {
    internal const int PreviewWidth = 768, PreviewHeight = 432;
    const long Budget = 128L * 1024 * 1024;
    const int MaxFiles = 12000;
    readonly string directory;
    int writes;

    internal BrowserThumbnailCache(string directory = null) { this.directory = directory; }

    internal string PathFor(string key) {
        using (var hash = SHA256.Create()) {
            var name = BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "");
            return Path.Combine(directory ?? Path.Combine(CacheStorage.CurrentDirectory(), CacheStorage.Browser), name + ".jpg");
        }
    }

    internal Bitmap Read(string path, bool inspector = false) {
        try {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var image = Image.FromStream(stream)) {
                if (inspector ? Math.Max(image.Width, image.Height) > PreviewWidth ||
                    Math.Min(image.Width, image.Height) > PreviewHeight :
                    image.Width != 160 || image.Height != 90) return null;
                var bitmap = new Bitmap(image);
                try {
                    var now = DateTime.UtcNow;
                    if (File.GetLastWriteTimeUtc(path) < now.AddDays(-1)) File.SetLastWriteTimeUtc(path, now);
                } catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                return bitmap;
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        return null;
    }

    internal void Store(string source, string path) {
        string folder = Path.GetDirectoryName(path);
        string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            Directory.CreateDirectory(folder);
            File.Copy(source, pending);
            // The temporary file and final path are on the same volume.
            if (File.Exists(path)) File.Replace(pending, path, null);
            else File.Move(pending, path);
            if (Interlocked.Increment(ref writes) % 128 == 1) ThreadPool.QueueUserWorkItem(delegate { Trim(folder); });
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally { TryDelete(pending); }
    }

    static void Trim(string directory) {
        try {
            var files = new DirectoryInfo(directory).EnumerateFiles("*.jpg")
                .OrderByDescending(file => file.LastWriteTimeUtc).ToArray();
            long bytes = 0;
            for (int i = 0; i < files.Length; i++) {
                try {
                    bytes += files[i].Length;
                    if (i >= MaxFiles || bytes > Budget) TryDelete(files[i].FullName);
                } catch (IOException) { }
            }
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    static void TryDelete(string path) {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
