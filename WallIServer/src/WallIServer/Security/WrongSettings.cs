using Microsoft.Extensions.Options;

namespace WallIServer.Security;

/// <summary>A setting the server can't start with.</summary>
public sealed class WrongSettingException(string message) : Exception(message);

/// <summary>
/// Tells the service manager that starting again won't help. Other failures, such as a network address
/// that isn't there yet after a power cut, go away by themselves, so the service retries those.
/// </summary>
public static class WrongSettings
{
    /// <summary>EX_CONFIG of sysexits.h; <c>RestartPreventExitStatus</c> in walliserver.service.</summary>
    public const int ExitCode = 78;

    public static void ExitWithCode() => AppDomain.CurrentDomain.UnhandledException += (_, e) =>
    {
        if (e.ExceptionObject is not (WrongSettingException or OptionsValidationException)) return;
        Console.Error.WriteLine(((Exception)e.ExceptionObject).Message);
        Environment.Exit(ExitCode);
    };
}
