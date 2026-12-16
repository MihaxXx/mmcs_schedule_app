using AndroidX.Core.View;
using Microsoft.Maui.Handlers;

namespace mmcs_schedule_app.Droid;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        MauiAppBuilder builder = MauiApp.CreateBuilder();

        builder
            .UseSharedMauiApp();

        // The status bar is orange in both themes; modal pages live in their own window, which would
        // otherwise follow the system theme and draw dark icons in light mode
        PageHandler.Mapper.AppendToMapping("LightIconsStatusBar", (handler, _) =>
        {
            handler.PlatformView.ViewAttachedToWindow += (sender, _) =>
            {
                if (sender is Android.Views.View view)
                {
                    ViewCompat.GetWindowInsetsController(view)?.AppearanceLightStatusBars = false;
                }
            };
        });

        Android.Content.Res.ColorStateList transparent =
            Android.Content.Res.ColorStateList.ValueOf(Android.Graphics.Color.Transparent)!;
        PickerHandler.Mapper.AppendToMapping("NoUnderline", (handler, _) =>
        {
            handler.PlatformView.BackgroundTintList = transparent;
        });

        return builder.Build();
    }
}
