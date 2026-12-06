using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SAMRemake.Services
{
    /// <summary>Downloads Steam artwork once, keeps it on disk and in memory.</summary>
    public static class ImageCache
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Gate = new(8);
        private static readonly ConcurrentDictionary<string, Task<ImageSource>> Memory = new();
        private static readonly string Folder = Path.Combine(SteamLibrary.DataFolder, "images");

        public static Task<ImageSource> GetAsync(string url, int decodeWidth = 0)
        {
            if (string.IsNullOrEmpty(url))
            {
                return Task.FromResult<ImageSource>(null);
            }
            return Memory.GetOrAdd(url + "|" + decodeWidth, _ => LoadAsync(url, decodeWidth));
        }

        private static async Task<ImageSource> LoadAsync(string url, int decodeWidth)
        {
            Directory.CreateDirectory(Folder);
            var file = Path.Combine(Folder, Hash(url) + Path.GetExtension(new Uri(url).AbsolutePath));
            byte[] bytes = null;
            try
            {
                if (File.Exists(file))
                {
                    bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
                }
                else
                {
                    await Gate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        using var response = await Http.GetAsync(url).ConfigureAwait(false);
                        if (response.IsSuccessStatusCode == false)
                        {
                            return null;
                        }
                        bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    }
                    finally
                    {
                        Gate.Release();
                    }
                    await File.WriteAllBytesAsync(file, bytes).ConfigureAwait(false);
                }

                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = new MemoryStream(bytes);
                if (decodeWidth > 0)
                {
                    image.DecodePixelWidth = decodeWidth;
                }
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception)
            {
                try { File.Delete(file); } catch (Exception) { }
                return null;
            }
        }

        private static string Hash(string text)
        {
            var bytes = SHA1.HashData(Encoding.UTF8.GetBytes(text));
            return Convert.ToHexString(bytes, 0, 10);
        }
    }
}
