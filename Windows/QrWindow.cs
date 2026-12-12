using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;
using ZXing;

namespace AutoSlideshow.Desktop;

internal sealed class QrWindow : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly TextBlock status = new() { Text = "カメラを開いています…", TextWrapping = TextWrapping.Wrap };
    private readonly Image preview = new() { Height = 320, Stretch = Stretch.Uniform };
    private MediaFrameReader? reader;
    private bool closed;

    public string? Value { get; private set; }

    public QrWindow()
    {
        Title = "PDFのQRコードを読む";
        Width = 490;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(status);
        panel.Children.Add(preview);
        var image = new Button { Content = "QRコード画像を選ぶ", HorizontalAlignment = HorizontalAlignment.Right };
        image.Click += (_, _) => OpenQrImage();
        panel.Children.Add(image);
        Content = panel;
        Loaded += (_, _) => InitializeCameraAsync();
        Closed += (_, _) =>
        {
            closed = true;
            timer.Stop();
        };
        timer.Tick += (_, _) => ReadFrame();
    }

    private async void InitializeCameraAsync()
    {
        using var initialization = new MediaCapture();
        MediaFrameReader? opened = null;
        try
        {
            await initialization.InitializeAsync(new MediaCaptureInitializationSettings
            {
                StreamingCaptureMode = StreamingCaptureMode.Video,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly
            });
            if (closed)
                return;
            var color = initialization.FrameSources.Values.FirstOrDefault(source =>
                source.Info.SourceKind == MediaFrameSourceKind.Color &&
                source.Info.MediaStreamType == MediaStreamType.VideoPreview)
                ?? initialization.FrameSources.Values.FirstOrDefault(source => source.Info.SourceKind == MediaFrameSourceKind.Color);
            if (color is null)
                throw new InvalidOperationException();
            opened = await initialization.CreateFrameReaderAsync(color, MediaEncodingSubtypes.Bgra8);
            if (closed) return;
            if (await opened.StartAsync() != MediaFrameReaderStartStatus.Success) throw new InvalidOperationException();
            if (closed) return;
            await PlayCameraAsync(opened);
        }
        catch (Exception) when (closed) { }
        catch (Exception) { status.Text = "カメラを開けません。アクセスを許可するか、QRコード画像を選んでください。"; }
        finally
        {
            opened?.Dispose();
            reader = null;
        }
    }

    private async Task PlayCameraAsync(MediaFrameReader opened)
    {
        reader = opened;
        status.Text = "QRコードをカメラに向けてください。";
        var untilClose = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Closed += (_, _) => untilClose.TrySetResult();
        timer.Start();
        await untilClose.Task;
    }

    private void ReadFrame()
    {
        try
        {
            using var frame = reader?.TryAcquireLatestFrame();
            using var frameBitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
            if (frameBitmap is null)
                return;
            using var converted = frameBitmap.BitmapPixelFormat == BitmapPixelFormat.Bgra8 ? null :
                SoftwareBitmap.Convert(frameBitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            var bitmap = converted ?? frameBitmap;
            var buffer = new global::Windows.Storage.Streams.Buffer((uint)(bitmap.PixelWidth * bitmap.PixelHeight * 4));
            bitmap.CopyToBuffer(buffer);
            using var bytes = DataReader.FromBuffer(buffer);
            var pixels = new byte[bytes.UnconsumedBufferLength];
            bytes.ReadBytes(pixels);
            var source = BitmapSource.Create(bitmap.PixelWidth, bitmap.PixelHeight, 96, 96, PixelFormats.Bgr32, null, pixels, bitmap.PixelWidth * 4);
            preview.Source = source;
            Decode(source);
        }
        catch (Exception)
        {
            timer.Stop();
            status.Text = "カメラ画像を読み取れません。QRコード画像を選んでください。";
        }
    }

    private void OpenQrImage()
    {
        var picker = new OpenFileDialog { Filter = "画像|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff;*.gif" };
        if (picker.ShowDialog(this) != true)
            return;
        try
        {
            using var input = File.OpenRead(picker.FileName);
            var source = System.Windows.Media.Imaging.BitmapFrame.Create(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            preview.Source = source;
            if (!Decode(source))
                status.Text = "画像にQRコードが見つかりません。";
        }
        catch (Exception) { status.Text = "画像を読み込めません。"; }
    }

    private bool Decode(BitmapSource source)
    {
        var value = DecodeText(source);
        if (value is null)
            return false;
        Value = value;
        DialogResult = true;
        return true;
    }

    internal static string? DecodeText(BitmapSource source)
    {
        var scale = 800d / Math.Max(source.PixelWidth, source.PixelHeight);
        if (scale < 1)
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        var scanner = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true }
        };
        return scanner.Decode(new RGBLuminanceSource(pixels, converted.PixelWidth, converted.PixelHeight,
            RGBLuminanceSource.BitmapFormat.BGRA32))?.Text;
    }
}