using System.Globalization;
using Android.App;
using Android.Content;
using Android.OS;
using LinguaPath.Mobile.Core.Api;
using LinguaPath.Mobile.Core.Localization;
using LinguaPath.Mobile.Core.Services;

namespace LinguaPath.Mobile;

/// <summary>
/// "Translate (LinguaPath)" in the text-selection menu of any app (WhatsApp, Messages, Gmail, browsers…).
/// A small popup appears over the other app:
/// <list type="bullet">
/// <item>A message someone sent (read-only text) is translated into my language; its language is remembered for the reply.</item>
/// <item>My own draft (editable text) is translated into the other person's language, and <b>Replace</b> puts the
/// translation straight into the message box.</item>
/// </list>
/// </summary>
[Activity(Label = "Translate (LinguaPath)", Exported = true, ExcludeFromRecents = true,
    Theme = "@android:style/Theme.Translucent.NoTitleBar")]
[IntentFilter([Intent.ActionProcessText], Categories = [Intent.CategoryDefault], DataMimeType = "text/plain")]
public class ProcessTextActivity : Activity
{
    private AlertDialog? _dialog;
    private CancellationTokenSource? _cts;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        var text = Intent?.GetCharSequenceExtra(Intent.ExtraProcessText)?.ToString()?.Trim();
        var readOnly = Intent?.GetBooleanExtra(Intent.ExtraProcessTextReadonly, false) ?? true;
        var services = IPlatformApplication.Current?.Services;
        if (string.IsNullOrEmpty(text) || services is null)
        {
            Finish();
            return;
        }

        _cts = new CancellationTokenSource();
        _dialog = new AlertDialog.Builder(this)
            .SetTitle(Localizer.T("Msg_PopupTitle"))!
            .SetMessage(Localizer.T("Conv_Translating"))!
            .SetNegativeButton(Localizer.T("Cancel"), (_, _) => Finish())!
            .SetOnCancelListener(new CancelListener(Finish))!
            .Create()!;
        _dialog.Show();
        _ = TranslateAsync(services, text, readOnly, _cts.Token);
    }

    protected override void OnDestroy()
    {
        _cts?.Cancel();
        _dialog?.Dismiss();
        base.OnDestroy();
    }

    private async Task TranslateAsync(IServiceProvider services, string text, bool readOnly, CancellationToken ct)
    {
        var translator = services.GetRequiredService<MessageTranslatorService>();
        try
        {
            MessageTranslation? result = null;
            var asReply = false;
            if (!readOnly)
            {
                // My draft: into the other person's language (the one they last wrote in, or the chosen reply language).
                result = await translator.TranslateReplyAsync(text, ct: ct);
                asReply = result is not null && !MessageTranslatorService.SameLanguage(result.From, result.To);
                if (!asReply) result = null;
            }
            result ??= await translator.TranslateReceivedAsync(text, ct);
            if (ct.IsCancellationRequested) return;
            RunOnUiThread(() => ShowResult(services, text, result, asReply, readOnly));
        }
        catch (System.OperationCanceledException)
        {
            // Closed.
        }
        catch (Exception ex)
        {
            var message = ex is SessionExpiredException ? Localizer.T("Msg_SignInFirst") : ApiError.From(ex).Message;
            RunOnUiThread(() => ShowError(message));
        }
    }

    private void ShowResult(IServiceProvider services, string original, MessageTranslation result, bool asReply, bool readOnly)
    {
        _dialog?.Dismiss();
        var body = result.Text + (result.IsSample ? $"\n\n({Localizer.T("Conv_Sample")})" : "");
        var builder = new AlertDialog.Builder(this)
            .SetTitle($"{LanguageName(result.From)} → {LanguageName(result.To)}")!
            .SetMessage(body)!
            .SetOnCancelListener(new CancelListener(Finish))!;

        if (asReply)
        {
            // Put the translation into the other app's message box.
            builder.SetPositiveButton(Localizer.T("Msg_Replace"), (_, _) =>
            {
                var data = new Intent();
                data.PutExtra(Intent.ExtraProcessText, result.Text);
                SetResult(Result.Ok, data);
                Finish();
            });
            builder.SetNeutralButton(Localizer.T("Msg_Copy"), (_, _) => CopyAndFinish(services, result.Text));
        }
        else
        {
            builder.SetPositiveButton(Localizer.T("Msg_Copy"), (_, _) => CopyAndFinish(services, result.Text));
            // Received message: continue in the app to write a reply in their language.
            builder.SetNeutralButton(Localizer.T("Msg_ReplyInApp"), (_, _) => OpenApp(original, isReply: false));
        }
        builder.SetNegativeButton(Localizer.T("Msg_Close"), (_, _) => Finish());
        _dialog = builder.Create();
        _dialog!.Show();
    }

    private void ShowError(string message)
    {
        _dialog?.Dismiss();
        _dialog = new AlertDialog.Builder(this)
            .SetTitle(Localizer.T("Msg_PopupTitle"))!
            .SetMessage(message)!
            .SetPositiveButton(Localizer.T("Msg_OpenApp"), (_, _) => OpenApp(null, false))!
            .SetNegativeButton(Localizer.T("Msg_Close"), (_, _) => Finish())!
            .SetOnCancelListener(new CancelListener(Finish))!
            .Create()!;
        _dialog.Show();
    }

    private void CopyAndFinish(IServiceProvider services, string text)
    {
        _ = services.GetRequiredService<ITextTools>().SetClipboardTextAsync(text);
        Android.Widget.Toast.MakeText(this, Localizer.T("Msg_Copied"), Android.Widget.ToastLength.Short)?.Show();
        Finish();
    }

    /// <summary>Opens LinguaPath's Message translator, optionally with the text.</summary>
    private void OpenApp(string? text, bool isReply)
    {
        var intent = new Intent(this, typeof(MainActivity));
        intent.AddFlags(ActivityFlags.NewTask | ActivityFlags.SingleTop);
        intent.SetAction(Intent.ActionSend);
        intent.SetType("text/plain");
        intent.PutExtra(Intent.ExtraText, text ?? " ");
        intent.PutExtra(MainActivity.ExtraIsReply, isReply);
        StartActivity(intent);
        Finish();
    }

    private static string LanguageName(string code)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            return culture.EnglishName.StartsWith("Unknown", StringComparison.Ordinal) ? code : culture.NativeName;
        }
        catch (CultureNotFoundException)
        {
            return code;
        }
    }

    private sealed class CancelListener(Action action) : Java.Lang.Object, IDialogInterfaceOnCancelListener
    {
        public void OnCancel(IDialogInterface? dialog) => action();
    }
}
