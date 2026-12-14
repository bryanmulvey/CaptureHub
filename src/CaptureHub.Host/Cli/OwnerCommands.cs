using CaptureHub.Application.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace CaptureHub.Host.Cli;

/// <summary>
/// `owner create <username>` and `owner reset-password <username>` (spec 08/09). Passwords are only read from standard
/// input: typed at a prompt without echo when a terminal is attached, or one line from a pipe. They are never taken
/// from arguments or environment, never printed and never logged.
/// </summary>
internal static class OwnerCommands
{
    public const int Ok = 0;
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Rejected = 3;

    public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextReader stdin, TextWriter stdout, TextWriter stderr)
    {
        if (args.Length != 3 || args[1] is not ("create" or "reset-password"))
        {
            await stderr.WriteLineAsync("Usage: owner create <username> | owner reset-password <username>");
            await stderr.WriteLineAsync("The password is read from standard input, never from arguments.");
            return Usage;
        }

        var verb = args[1];
        var username = args[2];

        var password = await ReadPasswordAsync(stdin, stdout, confirm: true);
        if (password is null)
        {
            await stderr.WriteLineAsync("No password was provided on standard input, or the confirmation did not match.");
            return Usage;
        }

        await using var scope = services.CreateAsyncScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<IOwnerProvisioning>();
        var result = verb == "create"
            ? await provisioning.CreateOwnerAsync(username, password, CancellationToken.None)
            : await provisioning.ResetPasswordAsync(username, password, CancellationToken.None);

        switch (result.Status)
        {
            case ProvisioningStatus.Created:
                await stdout.WriteLineAsync($"Owner '{username}' created (ID {result.OwnerId}).");
                return Ok;
            case ProvisioningStatus.PasswordReset:
                await stdout.WriteLineAsync($"Password reset for '{username}'. All sessions were signed out and any lockout was cleared.");
                return Ok;
            case ProvisioningStatus.UsernameTaken:
                await stderr.WriteLineAsync("That username is already in use.");
                return Failed;
            case ProvisioningStatus.UnknownOwner:
                await stderr.WriteLineAsync("No owner has that username.");
                return Failed;
            case ProvisioningStatus.InvalidUsername:
                await stderr.WriteLineAsync("Invalid username. " + UsernameRules.Describe());
                return Rejected;
            default:
                foreach (var violation in result.Violations ?? [])
                {
                    await stderr.WriteLineAsync(PasswordPolicy.Describe(violation));
                }

                return Rejected;
        }
    }

    private static async Task<string?> ReadPasswordAsync(TextReader stdin, TextWriter stdout, bool confirm)
    {
        if (!Console.IsInputRedirected && ReferenceEquals(stdin, Console.In))
        {
            var first = await PromptAsync("Password: ", stdout);
            var second = confirm ? await PromptAsync("Confirm password: ", stdout) : first;
            return string.IsNullOrEmpty(first) || first != second ? null : first;
        }

        var line = await stdin.ReadLineAsync();
        return string.IsNullOrEmpty(line) ? null : line;
    }

    private static async Task<string> PromptAsync(string prompt, TextWriter stdout)
    {
        await stdout.WriteAsync(prompt);
        var buffer = new System.Text.StringBuilder();
        while (Console.ReadKey(intercept: true) is var key && key.Key != ConsoleKey.Enter)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                if (buffer.Length > 0)
                {
                    buffer.Length--;
                }
            }
            else if (!char.IsControl(key.KeyChar))
            {
                buffer.Append(key.KeyChar);
            }
        }

        await stdout.WriteLineAsync();
        return buffer.ToString();
    }
}
