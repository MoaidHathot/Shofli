using Microsoft.Copilot;
using Microsoft.Copilot.Rpc;

namespace Shofli.Watching;

internal interface ICopilotAccount
{
    Task<bool> IsSignedInAsync(CancellationToken token);
    Task SignInAsync(Action<string> showCode, CancellationToken token);
}

internal sealed partial class CopilotHost
{
    public const string DevicePage = "https://github.com/login/device";
    public const string SignInHint = "Run `shofli --login` or `tldw --login` in a terminal. No separate Copilot CLI is required.";

    public async Task<bool> IsSignedInAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var connected = await ClientAsync(timeout.Token);
            return (await connected.GetAuthStatusAsync(timeout.Token)).IsAuthenticated;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Copilot took too long to check sign-in. Try `shofli --doctor`.");
        }
    }

    public static async Task RequireSignInAsync(ICopilotAccount account, CancellationToken token)
    {
        if (!await account.IsSignedInAsync(token)) throw new InvalidOperationException(SignInHint);
    }

    // The pinned SDK exposes interactive login on a session. No prompt, tools,
    // or video data are sent. The runtime owns authorization and secure storage.
#pragma warning disable MCPSDK001 // Session account APIs are experimental in Microsoft.Copilot.SDK 2.0.9.
    public async Task SignInAsync(Action<string> showCode, CancellationToken token)
    {
        var connected = await ClientAsync(token);
        var session = await connected.CreateSessionAsync(new CreateSessionOptions
        {
            Tools = { AvailableTools = [] },
            Permissions = { OnRequest = static (_, _) => throw new InvalidOperationException("Sign-in cannot run tools.") }
        }, token);
        try
        {
            var login = session.Rpc.Accounts.Login;
            var flow = await login.BeginAsync(LoginProviderKind.GitHub, AuthLoginMethod.DeviceCode, cancellationToken: token);
            bool completed = false;
            try
            {
                if (flow.Step is not AuthLoginStepDeviceCode code ||
                    !string.Equals(code.VerificationUri.TrimEnd('/'), DevicePage, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("GitHub device sign-in is unavailable. Try `gh auth login` or check `shofli --doctor`.");

                token.ThrowIfCancellationRequested();
                showCode(DisplayText.Sanitize(code.UserCode));
                // Advance polls on our behalf. Never opt into plaintext credential storage.
                using var expiry = CancellationTokenSource.CreateLinkedTokenSource(token);
                expiry.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(code.ExpiresIn, 1, 1800)));
                var step = await login.AdvanceAsync(flow.FlowId, cancellationToken: expiry.Token);
                var status = (step as AuthLoginStepCompleted)?.Result.Status;
                if (status == AuthLoginResultStatus.NeedsPlaintextConsent)
                    throw new InvalidOperationException("Unlock your system credential store and try again. Shofli won't save a token in plain text.");
                if (status != AuthLoginResultStatus.Completed)
                    throw new InvalidOperationException("GitHub sign-in didn't complete. Check the code and try again.");
                completed = true;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("The sign-in code expired. Request a new code and try again.");
            }
            finally
            {
                if (!completed)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    try { await login.CancelAsync(flow.FlowId, cleanup.Token); }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { /* Session disposal also ends the flow. */ }
                }
            }
        }
        finally
        {
            var id = session.SessionId;
            await session.DisposeAsync();
            try { await connected.DeleteSessionAsync(id); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
        }
        models = null;
        await RequireSignInAsync(this, token);
    }
#pragma warning restore MCPSDK001
}
