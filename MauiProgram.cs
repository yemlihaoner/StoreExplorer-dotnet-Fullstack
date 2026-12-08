using Microsoft.Extensions.Logging;
using StoreExplorer.Services;
#if IOS || MACCATALYST
using Microsoft.Maui.Handlers;
using StoreExplorer.Handlers;
using UIKit;
#endif

namespace StoreExplorer;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        ServiceRegistry.PasskeyAuthenticator = new MauiPasskeyAuthenticator();

        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
#if IOS || MACCATALYST
            .ConfigureMauiHandlers(handlers =>
            {
                handlers.AddHandler(typeof(Shell), typeof(LiquidGlassShellRenderer));
            })
#endif
            .ConfigureFonts(fonts =>
            {
                fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

#if IOS || MACCATALYST
        ConfigureAppleLiquidGlassScroll();
#endif

#if DEBUG
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }

#if IOS || MACCATALYST
    private static void ConfigureAppleLiquidGlassScroll()
    {
        if (!OperatingSystem.IsIOSVersionAtLeast(26) && !OperatingSystem.IsMacCatalystVersionAtLeast(26))
        {
            return;
        }

        ScrollViewHandler.Mapper.AppendToMapping("LiquidGlassScrollEdge", (handler, _) =>
        {
            handler.PlatformView.ContentInsetAdjustmentBehavior = UIScrollViewContentInsetAdjustmentBehavior.Automatic;
        });
    }
#endif
}
