using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace VibrantbitLauncher.Helpers
{
    /// <summary>
    /// 远程图标缓存。自绘框架的 <c>Image</c> 只认磁盘路径（<c>SourcePath</c>），
    /// 所以这里把 URL 落到本地临时目录再交给界面，顺带做了内存期去重。
    /// </summary>
    public static class RemoteImageCache
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

        private static readonly ConcurrentDictionary<string, string?> Done = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, Task<string?>> InFlight = new(StringComparer.OrdinalIgnoreCase);

        static RemoteImageCache()
        {
            // 部分 CDN（含 cdn.modrinth.com）会校验 UA，带一个常规值更稳。
            Http.DefaultRequestHeaders.UserAgent.ParseAdd(
                "VibrantbitLauncher/1.0 (+https://github.com/vibrantbit)");
        }

        private static string CacheRoot => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "VibrantbitLauncher", "imagecache");

        public static Task<string?> LoadAsync(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
                return Task.FromResult<string?>(null);

            if (Done.TryGetValue(url, out var cached))
                return Task.FromResult(cached);

            return InFlight.GetOrAdd(url, FetchAsync);
        }

        private static async Task<string?> FetchAsync(string url)
        {
            try
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..24];
                var ext = ExtensionOf(url);
                var folder = CacheRoot;
                Directory.CreateDirectory(folder);

                var file = Path.Combine(folder, hash + ext);
                if (File.Exists(file) && new FileInfo(file).Length > 0)
                {
                    Done[url] = file;
                    return file;
                }

                var bytes = await Http.GetByteArrayAsync(url).ConfigureAwait(false);
                if (bytes.Length == 0)
                {
                    Done[url] = null;
                    return null;
                }

                await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false);
                Done[url] = file;
                return file;
            }
            catch (Exception ex)
            {
                Serilog.Log.Debug(ex, "图标下载失败：{Url}", url);
                Done[url] = null;
                return null;
            }
            finally
            {
                InFlight.TryRemove(url, out _);
            }
        }

        private static string ExtensionOf(string url)
        {
            var path = url.Split('?')[0];
            var ext = Path.GetExtension(path);

            return ext.ToLowerInvariant() switch
            {
                ".png" => ".png",
                ".jpg" => ".jpg",
                ".jpeg" => ".jpg",
                ".gif" => ".png",
                ".webp" => ".png",
                _ => ".png"
            };
        }
    }
}
