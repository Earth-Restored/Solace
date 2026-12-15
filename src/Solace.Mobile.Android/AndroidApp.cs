using Android.Runtime;
using Avalonia;
using Avalonia.Android;

namespace Solace.Mobile.Android;

[Application(
    Label = "Solace Server",
    ExtractNativeLibs = true,
    UsesCleartextTraffic = true)]
public sealed class AndroidApp(nint javaReference, JniHandleOwnership transfer)
    : AvaloniaAndroidApplication<App>(javaReference, transfer)
{
    protected override AppBuilder CustomizeAppBuilder(AppBuilder builder)
        => base.CustomizeAppBuilder(builder)
            .WithInterFont();
}
