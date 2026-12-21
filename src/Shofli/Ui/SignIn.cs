using Shofli.Watching;

namespace Shofli.Ui;

internal sealed partial class ShofliUi
{
    private Task<bool?>? checkingAccount;
    private bool? signedIn;
    private Action? afterSignIn;
    private string? signInDraft, deviceCode;

    // A failed runtime or network check is not evidence that the user is signed out.
    private async Task<bool?> CheckAccountAsync(ICopilotAccount account)
    {
        try { return await account.IsSignedInAsync(lifetime); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private bool FinishAccountCheck()
    {
        if (checkingAccount is not { IsCompletedSuccessfully: true } check) return false;
        checkingAccount = null;
        if (check.Result == true) SignedIn();
        else
        {
            signedIn = check.Result;
            if (panel != Panel.Closed || state.Screen != Screen.Intake) return true;
            state.Say(check.Result is null ? "Can't check Copilot. Try `shofli --doctor`." : "GitHub Copilot is signed out. F2 or GO to sign in.");
        }
        return true;
    }

    // Gate only model-dependent actions. Browsing saved reports, exporting and
    // searching the library don't require a working Copilot account.
    private bool NeedsSignIn(Action resume, string? draft = null)
    {
        if (signedIn == true || service.Account is not { } account) return false;
        Open(Panel.SignIn);
        afterSignIn = resume;
        signInDraft = draft;
        checkingAccount ??= CheckAccountAsync(account);
        return true;
    }

    private void SignedIn()
    {
        signedIn = true;
        models = LoadModelsAsync(lifetime);
        if (panel != Panel.SignIn) return;
        var resume = afterSignIn;
        afterSignIn = null;
        signInDraft = deviceCode = null;
        Open(Panel.Closed);
        resume?.Invoke();
    }

    private void SignInInput(InputEvent input)
    {
        string? action = input switch
        {
            KeyInput { Key: ConsoleKey.Escape } => "close",
            KeyInput { Kind: KeyEventKind.Press, Control: false, Alt: false } key => key.Key switch
            {
                ConsoleKey.Y => "sign-in", ConsoleKey.O => "browser", ConsoleKey.R => "recheck", _ => null
            },
            MouseInput { Kind: MouseKind.Press, Button: 0, Modifiers: 0 } m when !state.Options.NoMouse =>
                lastCanvas?.HitTest(m.X, m.Y, out _),
            _ => null
        };
        if (action == "close")
        {
            afterSignIn = null;
            deviceCode = null;
            Open(signInDraft is null ? Panel.Closed : Panel.Ask, signInDraft);
            signInDraft = null;
            return;
        }
        if (checkingAccount is not null || service.Account is not { } account) return;
        if (Busy)
        {
            if (action == "browser" && deviceCode != null) Desktop.Open(CopilotHost.DevicePage);
            return;
        }
        if (action == "recheck")
        {
            panelMessage = null;
            checkingAccount = CheckAccountAsync(account);
            return;
        }
        if (action != "sign-in" || signedIn != false || lastCanvas?.Hotspots.Exists(h => h.Id == "sign-in") != true) return;
        deviceCode = null;
        Work("Waiting for GitHub…", async token =>
        {
            await account.SignInAsync(code => Post(() =>
            {
                if (worker?.Source.Token == token && !token.IsCancellationRequested) deviceCode = code;
            }), token);
            return true;
        }, _ => SignedIn());
    }
}
