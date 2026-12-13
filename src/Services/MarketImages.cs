using System.IO;
using System.Net.Http;
using System.Windows.Media.Imaging;

namespace PCL;

internal enum MarketImage { Icon, Preview, Full }

internal sealed class MarketImages(HttpClient http)
{
    readonly SemaphoreSlim slots = new(4);
    readonly Dictionary<Uri, BitmapSource> icons = [];
    readonly Dictionary<Uri, BitmapSource> previews = [];

    internal static Uri? Source(string value, string repository)
    {
        if (value.Length is 0 or > 1024 || !Uri.TryCreate(value, UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || uri.Host != "raw.githubusercontent.com" || !uri.IsDefaultPort ||
            uri.UserInfo != "" || uri.Fragment != "" ||
            !uri.AbsolutePath.StartsWith("/" + repository + "/", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp"
            ? uri : null;
    }

    public async Task<BitmapSource?> Load(Uri uri, MarketImage kind, CancellationToken cancel)
    {
        var cache = kind == MarketImage.Icon ? icons : kind == MarketImage.Preview ? previews : null;
        if (cache != null)
            lock (cache)
                if (cache.TryGetValue(uri, out var cached)) return cached;
        try
        {
            await slots.WaitAsync(cancel).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync((kind == MarketImage.Icon ? 2 : 8) * 1024 * 1024, timeout.Token).ConfigureAwait(false);
                var bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
                int side = kind switch { MarketImage.Icon => 96, MarketImage.Preview => 512, _ => 1400 };
                var image = await Task.Run(() => Decode(bytes, side), cancel).ConfigureAwait(false);
                if (cache != null)
                {
                    lock (cache)
                    {
                        if (cache.Count >= (kind == MarketImage.Icon ? 128 : 24)) cache.Remove(cache.Keys.First());
                        cache[uri] = image;
                    }
                }
                return image;
            }
            finally { slots.Release(); }
        }
        catch (Exception ex) when (ex is OperationCanceledException or HttpRequestException or IOException or InvalidDataException
            or NotSupportedException or ArgumentException or FormatException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    static BitmapSource Decode(byte[] bytes, int maxSide)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if (width is < 1 or > 10000 || height is < 1 or > 10000 || (long)width * height > 25000000)
            throw new InvalidDataException();
        stream.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.StreamSource = stream;
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (width >= height) image.DecodePixelWidth = Math.Min(width, maxSide);
        else image.DecodePixelHeight = Math.Min(height, maxSide);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
