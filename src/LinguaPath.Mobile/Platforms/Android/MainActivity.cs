using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using LinguaPath.Mobile.Core.Services;

namespace LinguaPath.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop,
    ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode |
                           ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
// "Share → LinguaPath" from WhatsApp, Messages, Gmail… opens the Message translator with the shared text.
[IntentFilter([Intent.ActionSend], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain", Label = "Translate with LinguaPath")]
public class MainActivity : MauiAppCompatActivity
{
    /// <summary>Extra set by the text-menu popup when it hands a draft reply (not a received message) to the app.</summary>
    public const string ExtraIsReply = "linguapath.is_reply";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        TakeSharedText(Intent);
    }

    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        TakeSharedText(intent);
    }

    private static void TakeSharedText(Intent? intent)
    {
        if (intent?.Action != Intent.ActionSend) return;
        var text = intent.GetStringExtra(Intent.ExtraText);
        if (string.IsNullOrWhiteSpace(text)) return;
        var isReply = intent.GetBooleanExtra(ExtraIsReply, false);
        // The shell routes to the Message translator once the learner is signed in (see AppShell).
        IPlatformApplication.Current?.Services.GetService<IncomingText>()?.Set(text, isReply);
    }
}
