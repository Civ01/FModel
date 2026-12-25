using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CUE4Parse.UE4.Assets.Exports.Sound;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse_Conversion.Textures;
using FModel.Services;
using FModel.Settings;
using FModel.Viewers.Tables;
using Serilog;
using SkiaSharp;

namespace FModel.ViewModels.Viewers;

/// <summary>
/// Preview of a referenced texture or sound. The asset is loaded when the page opens and dropped when it closes: at most one
/// is in memory. Textures are decoded at a reduced size; a sound is only decoded and handed to FModel's player on Play.
/// </summary>
public sealed class TablePreviewPage : TablePopupPage
{
    private const int MaxSize = 2048;

    private readonly CancellationTokenSource _cancel = new();
    private USoundWave _sound;

    /// <summary>Classes with a preview. Soft references don't say their class, so those are tried.</summary>
    public static bool Supports(TableReference reference) => reference.IsSoft
        ? !reference.Path.EndsWith("_C", StringComparison.Ordinal)
        : reference.ClassName is "Texture2D" or "TextureCube" or "SoundWave" or "VirtualTexture2D" or "LightMapVirtualTexture2D";

    private string _status = "Loading…";
    /// <summary>Loading, an error, or null once the preview shows.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private string _info;
    public string Info
    {
        get => _info;
        private set => SetProperty(ref _info, value);
    }

    private ImageSource _image;
    public ImageSource Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    private bool _isSound;
    public bool IsSound
    {
        get => _isSound;
        private set => SetProperty(ref _isSound, value);
    }

    public TablePreviewPage(TableReference reference) : base(reference.ObjectName) => Load(reference);

    private async void Load(TableReference reference)
    {
        var token = _cancel.Token;
        var provider = ApplicationService.ApplicationView.CUE4Parse.Provider;
        try
        {
            var (info, image, sound) = await Task.Run(() =>
            {
                var asset = provider.LoadPackageObject(provider.FixPath(reference.PackagePath).Replace(".uasset", ""), reference.ObjectName);
                token.ThrowIfCancellationRequested();
                return asset switch
                {
                    UTexture texture => (Describe(texture), Decode(texture, token), null),
                    USoundWave wave => (Describe(wave), (ImageSource) null, wave),
                    _ => throw new NotSupportedException($"There's no preview for {asset.ExportType}. Use Go To to open it."),
                };
            }, token);
            if (token.IsCancellationRequested) return;
            (Info, Image, _sound, IsSound, Status) = (info, image, sound, sound != null, null);
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            if (e is not NotSupportedException) Log.Warning(e, "Table: no preview of {Path}", reference.Path);
            Status = e is NotSupportedException ? e.Message : $"Couldn't load the preview: {e.Message}";
        }
    }

    private static string Describe(UTexture texture) =>
        $"{texture.PlatformData.SizeX} × {texture.PlatformData.SizeY} · {texture.Format.ToString().Replace("PF_", "")}";

    private static string Describe(USoundWave wave)
    {
        var duration = wave.GetOrDefault<float>("Duration");
        var channels = wave.GetOrDefault("NumChannels", 1);
        return $"{(duration > 0 ? $"{TimeSpan.FromSeconds(duration):m\\:ss\\.f} · " : "")}{(channels == 1 ? "mono" : channels == 2 ? "stereo" : $"{channels} channels")}";
    }

    private static ImageSource Decode(UTexture texture, CancellationToken token)
    {
        var decoded = texture.Decode(MaxSize, UserSettings.GetExportOptions(), token) ?? throw new InvalidOperationException("the texture has no pixels in these archives");
        token.ThrowIfCancellationRequested();
        using var bitmap = decoded.ToSkBitmap();
        // A texture without smaller mips comes at full size.
        var scale = Math.Min(1.0, (double) MaxSize / Math.Max(bitmap.Width, bitmap.Height));
        using var pixels = new SKBitmap(new SKImageInfo(Math.Max(1, (int) (bitmap.Width * scale)), Math.Max(1, (int) (bitmap.Height * scale)), SKColorType.Bgra8888, SKAlphaType.Unpremul));
        if (scale < 1 || bitmap.ColorType != SKColorType.Bgra8888)
        {
            if (!bitmap.ScalePixels(pixels, SKFilterQuality.Medium)) throw new InvalidOperationException("the texture couldn't be scaled");
        }
        else bitmap.CopyTo(pixels, SKColorType.Bgra8888);

        var image = BitmapSource.Create(pixels.Width, pixels.Height, 96, 96, PixelFormats.Bgra32, null, pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
        image.Freeze(); // made on this thread, shown on the UI's
        return image;
    }

    public void Play()
    {
        if (_sound is not { } sound) return;
        _ = ApplicationService.ThreadWorkerView.Begin(token => ApplicationService.ApplicationView.CUE4Parse.PlaySound(token, sound));
    }

    public override void Dispose()
    {
        _cancel.Cancel();
        Image = null;
        _sound = null;
    }
}
