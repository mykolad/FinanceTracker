using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using FinanceTracker.Storage;
using Windows.Security.Credentials;
using Windows.Security.Cryptography.Core;

namespace FinanceTracker.App.Services;

/// <summary>What Windows Hello said. Without a problem there is no answer because the user cancelled.</summary>
internal sealed record HelloAnswer(byte[]? Signature, string? Problem = null);

/// <summary>
/// Windows Hello as the key to the data, and not only as a question in front of it. Windows makes a key of its own for this app, which never leaves
/// the PC's security chip where it has one, and signs with it only after the user's face, finger or PIN. The data's key is encrypted with one
/// made from such a signature (<see cref="DataFile.ForHello"/>), so without Windows Hello nothing on the PC opens it but the passphrase.
/// </summary>
internal static class WindowsHello
{
    /// <summary>After a new PIN, or once it was chosen for other data in the same folder. The passphrase comes first in Settings, as Windows Hello is still
    /// what is chosen there, and choosing it again does nothing.</summary>
    public const string HasAnotherKey = "Windows Hello can't open this data any more. Enter the passphrase. To use Windows Hello again, choose Passphrase in Settings, then Windows Hello.";

    private static string KeyName => $"{AppServices.Name} {AppServices.FolderKey}";

#if DEBUG
    // "1" for one that always says yes, "cancel" for a user who doesn't want to. For screenshots: the real one asks whoever is at the PC.
    private static readonly string? Simulated = Environment.GetEnvironmentVariable("FINANCETRACKER_SIMULATE_HELLO");

    private static bool IsTest => Simulated is not null || Environment.GetEnvironmentVariable("FINANCETRACKER_CAPTURE") is not null;

    private static HelloAnswer Simulate(byte[] challenge) =>
        new(Simulated == "cancel" ? null : SHA512.HashData([.. System.Text.Encoding.UTF8.GetBytes(AppServices.FolderKey), .. challenge]));
#endif

    /// <summary>Whether it is set up on this PC. Asks nobody.</summary>
    public static async Task<bool> IsSetUpAsync()
    {
#if DEBUG
        if (IsTest)
            return Simulated is not null;
#endif
        try
        {
            return await KeyCredentialManager.IsSupportedAsync();
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            return false;
        }
    }

    /// <summary>Makes a new key and signs with it, for which Windows can ask twice.</summary>
    public static async Task<(HelloNote? Note, string? Problem)> SetUpAsync((DataNote Note, byte[] Key) made)
    {
        var challenge = RandomNumberGenerator.GetBytes(32);
#if DEBUG
        if (IsTest)
            return (Simulate(challenge).Signature is { } simulated ? DataFile.ForHello(made, challenge, simulated) : null, null);
#endif
        try
        {
            var created = await InFrontAsync(() => KeyCredentialManager.RequestCreateAsync(KeyName, KeyCredentialCreationOption.ReplaceExisting).AsTask());
            if (created.Status != KeyCredentialStatus.Success)
                return (null, Problem(created.Status));
            var answer = await SignAsync(created.Credential, challenge);
            if (answer.Signature is not { } signature)
                return (null, answer.Problem);
            // Only this kind of signature is the same every time. Another one would lock the user out at the next start.
            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(created.Credential.RetrievePublicKey(CryptographicPublicKeyBlobType.X509SubjectPublicKeyInfo).ToArray(), out _);
            return key.VerifyData(challenge, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
                ? (DataFile.ForHello(made, challenge, signature), null)
                : (null, "Windows Hello on this PC can't be used for this.");
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            return (null, "Windows Hello didn't work just now.");
        }
    }

    /// <summary>Asks the user, for the data that is locked.</summary>
    public static async Task<HelloAnswer> AskAsync(HelloNote note)
    {
        try
        {
            var challenge = Convert.FromBase64String(note.Challenge);
#if DEBUG
            if (IsTest)
                return Simulate(challenge);
#endif
            var opened = await KeyCredentialManager.OpenAsync(KeyName);
            return opened.Status == KeyCredentialStatus.Success ? await SignAsync(opened.Credential, challenge) : new(null, Problem(opened.Status));
        }
        catch (Exception ex)
        {
            Problems.Log.Note(ex);
            return new(null, "Windows Hello didn't work just now. Try again, or enter the passphrase.");
        }
    }

    /// <summary>The key isn't used any more.</summary>
    public static async Task RemoveAsync()
    {
#if DEBUG
        if (IsTest)
            return;
#endif
        try
        {
            await KeyCredentialManager.DeleteAsync(KeyName);
        }
        catch (Exception ex)
        {
            // There was none, or it stays: it opens nothing any more.
            Problems.Log.Note(ex);
        }
    }

    private static async Task<HelloAnswer> SignAsync(KeyCredential key, byte[] challenge)
    {
        var signed = await InFrontAsync(() => key.RequestSignAsync(challenge.AsBuffer()).AsTask());
        return signed.Status == KeyCredentialStatus.Success ? new(signed.Result.ToArray()) : new(null, Problem(signed.Status));
    }

    private static string? Problem(KeyCredentialStatus status) => status switch
    {
        KeyCredentialStatus.UserCanceled or KeyCredentialStatus.UserPrefersPassword => null,
        KeyCredentialStatus.NotFound => HasAnotherKey,
        KeyCredentialStatus.SecurityDeviceLocked => "Windows Hello is locked after too many tries. Enter the passphrase.",
        _ => "Windows Hello didn't work just now. Try again, or enter the passphrase.",
    };

    // Windows opens its question behind the window of an app like this one.
    private static async Task<T> InFrontAsync<T>(Func<Task<T>> ask)
    {
        var asked = ask();
        for (var tries = 0; tries < 40 && !asked.IsCompleted; tries++)
        {
            if (FindWindow("Credential Dialog Xaml Host", null) is var question and not 0)
            {
                SetForegroundWindow(question);
                break;
            }
            await Task.Delay(100);
        }
        return await asked;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")]
    private static extern nint FindWindow(string className, string? title);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);
}
