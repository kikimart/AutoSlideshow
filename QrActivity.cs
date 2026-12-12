using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.OS;
using Android.Views;
using Android.Widget;
using ZXing;
using Camera = Android.Hardware.Camera;

namespace AutoSlideshow;

#pragma warning disable CS0618
[Activity(Label = "PDFのQRコードを読み取る", Exported = false)]
public sealed class QrActivity : Activity, TextureView.ISurfaceTextureListener
{
    private TextureView preview = null!;
    private Camera? camera;
    private bool reading;
    private bool resumed;
    private long lastRead;
    private int generation;

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        var root = new FrameLayout(this);
        preview = new TextureView(this) { SurfaceTextureListener = this };
        root.AddView(preview, new FrameLayout.LayoutParams(-1, -1));
        var prompt = new TextView(this) { Text = "QRコードを画面に収めてください", TextSize = 19, Gravity = GravityFlags.Center };
        prompt.SetTextColor(Color.White);
        prompt.SetBackgroundColor(Color.Argb(195, 0, 0, 0));
        root.AddView(prompt, new FrameLayout.LayoutParams(-1, -2, GravityFlags.Top));
        SetContentView(root);
        if (CheckSelfPermission(Android.Manifest.Permission.Camera) != Permission.Granted)
            RequestPermissions([Android.Manifest.Permission.Camera], 1);
    }

    protected override void OnResume()
    {
        base.OnResume();
        resumed = true;
        OpenCamera();
    }

    protected override void OnPause()
    {
        resumed = false;
        CloseCamera();
        base.OnPause();
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grants)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grants);
        if (requestCode != 1)
            return;
        if (grants.FirstOrDefault() == Permission.Granted && grants.Length > 0)
            OpenCamera();
        else
        {
            Toast.MakeText(this, "QRコードを読むにはカメラの許可が必要です。", ToastLength.Long)?.Show();
            Finish();
        }
    }

    private void OpenCamera()
    {
        if (!resumed || camera is not null || !preview.IsAvailable || preview.SurfaceTexture is not { } texture ||
            CheckSelfPermission(Android.Manifest.Permission.Camera) != Permission.Granted)
            return;
        try
        {
            camera = Camera.Open() ?? throw new IOException();
            using var info = new Camera.CameraInfo();
            Camera.GetCameraInfo(0, info);
            var rotation = WindowManager?.DefaultDisplay?.Rotation switch
            {
                SurfaceOrientation.Rotation90 => 90,
                SurfaceOrientation.Rotation180 => 180,
                SurfaceOrientation.Rotation270 => 270,
                _ => 0
            };
            camera.SetDisplayOrientation((info.Orientation - rotation + 360) % 360);
            using var parameters = camera.GetParameters();
            if (parameters?.SupportedFocusModes?.Contains(Camera.Parameters.FocusModeContinuousPicture) == true)
            {
                parameters.FocusMode = Camera.Parameters.FocusModeContinuousPicture;
                camera.SetParameters(parameters);
            }
            camera.SetPreviewTexture(texture);
            camera.StartPreview();
        }
        catch (Exception)
        {
            CloseCamera();
            Toast.MakeText(this, "カメラを開けませんでした。", ToastLength.Long)?.Show();
            Finish();
        }
    }

    private void CloseCamera()
    {
        generation++;
        camera?.Release();
        camera?.Dispose();
        camera = null;
    }

    public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height) => OpenCamera();
    public bool OnSurfaceTextureDestroyed(SurfaceTexture surface) { CloseCamera(); return true; }
    public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) { }

    public async void OnSurfaceTextureUpdated(SurfaceTexture surface)
    {
        var now = SystemClock.ElapsedRealtime();
        if (camera is null || reading || now - lastRead < 350)
            return;
        reading = true;
        lastRead = now;
        var current = generation;
        try
        {
            var ratio = 640f / Math.Max(preview.Width, preview.Height);
            using var bitmap = preview.GetBitmap(Math.Max(1, (int)(preview.Width * ratio)),
                Math.Max(1, (int)(preview.Height * ratio)));
            if (bitmap is null)
                return;
            var result = await Task.Run(() =>
            {
                var pixels = new int[bitmap.Width * bitmap.Height];
                bitmap.GetPixels(pixels, 0, bitmap.Width, 0, 0, bitmap.Width, bitmap.Height);
                var reader = new BarcodeReaderGeneric
                {
                    AutoRotate = true,
                    Options = { PossibleFormats = [BarcodeFormat.QR_CODE], TryHarder = true }
                };
                var rgb = new byte[pixels.Length * 3];
                for (var i = 0; i < pixels.Length; i++)
                {
                    rgb[i * 3] = (byte)(pixels[i] >> 16);
                    rgb[i * 3 + 1] = (byte)(pixels[i] >> 8);
                    rgb[i * 3 + 2] = (byte)pixels[i];
                }
                return reader.Decode(new RGBLuminanceSource(rgb, bitmap.Width, bitmap.Height,
                    RGBLuminanceSource.BitmapFormat.RGB24))?.Text;
            });
            if (result is null || generation != current || !resumed)
                return;
            using var data = new Intent();
            data.PutExtra("qr", result);
            SetResult(Android.App.Result.Ok, data);
            Finish();
        }
        catch (Exception) { }
        finally { reading = false; }
    }
}
#pragma warning restore CS0618
