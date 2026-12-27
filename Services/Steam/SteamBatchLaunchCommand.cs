using System;
using System.IO;
using SteamPluginManager.Models;

namespace SteamPluginManager.Services.Steam;

internal static class SteamBatchLaunchCommand
{
    internal const string CrossDriveInterpreterFileName = "hz-cmd.exe";

    internal static SteamLaunchOption Create(
        string executablePath,
        string relativeExecutable,
        string arguments,
        string workingDirectory)
    {
        string extension = Path.GetExtension(executablePath);
        if (!extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            return new SteamLaunchOption
            {
                Executable = relativeExecutable,
                Arguments = arguments,
                WorkingDirectory = string.Empty
            };
        }

        string batchPath = Path.GetFullPath(executablePath);
        string commandInterpreter = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string relativeInterpreter = Path.GetRelativePath(workingDirectory, commandInterpreter);
        // Steam prepends the game install directory to launch executables, so absolute paths
        // across drives fail with "missing executable". Use a local file symlink to cmd.exe.
        string launchExecutable = Path.IsPathRooted(relativeInterpreter)
            ? CrossDriveInterpreterFileName
            : relativeInterpreter;

        string batchArguments = string.IsNullOrWhiteSpace(arguments) ? string.Empty : $" {arguments}";
        return new SteamLaunchOption
        {
            Executable = launchExecutable,
            Arguments = $"/D /S /C \"\"{batchPath}\"{batchArguments}\"",
            WorkingDirectory = string.Empty
        };
    }

    internal static bool UsesCrossDriveInterpreter(string executable) =>
        string.Equals(executable.Trim(), CrossDriveInterpreterFileName, StringComparison.OrdinalIgnoreCase);

    internal static void EnsureCrossDriveInterpreterLink(string gameInstallDirectory)
    {
        string linkPath = Path.Combine(gameInstallDirectory, CrossDriveInterpreterFileName);
        string targetPath = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
        var info = new FileInfo(linkPath);

        if (info.LinkTarget != null)
        {
            string? existingTarget = null;
            try
            {
                existingTarget = Path.GetFullPath(Path.IsPathRooted(info.LinkTarget)
                    ? info.LinkTarget
                    : Path.Combine(gameInstallDirectory, info.LinkTarget));
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
            }

            if (string.Equals(existingTarget, targetPath, StringComparison.OrdinalIgnoreCase))
                return;

            File.Delete(linkPath);
        }
        else if (info.Exists)
        {
            throw new IOException(
                $"Cannot create the cross-drive batch interpreter link because a regular file already exists at '{linkPath}'.");
        }

        try
        {
            File.CreateSymbolicLink(linkPath, targetPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new InvalidOperationException(
                $"Could not create the batch interpreter link in '{gameInstallDirectory}'. Ensure the game drive supports symbolic links (NTFS) and run HZ Lua Manager as Administrator.",
                ex);
        }
    }

    internal static void RemoveCrossDriveInterpreterLink(string gameInstallDirectory)
    {
        try
        {
            string linkPath = Path.Combine(gameInstallDirectory, CrossDriveInterpreterFileName);
            string targetPath = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "cmd.exe"));
            var info = new FileInfo(linkPath);
            if (info.LinkTarget == null)
                return;

            string existingTarget = Path.GetFullPath(Path.IsPathRooted(info.LinkTarget)
                ? info.LinkTarget
                : Path.Combine(gameInstallDirectory, info.LinkTarget));
            if (string.Equals(existingTarget, targetPath, StringComparison.OrdinalIgnoreCase))
                File.Delete(linkPath);
        }
        catch
        {
        }
    }

    internal static bool TryExtractArguments(
        string executable,
        string arguments,
        string gameInstallDirectory,
        out string batchArguments)
    {
        batchArguments = arguments;

        if (!UsesCrossDriveInterpreter(executable))
        {
            try
            {
                string commandInterpreter = Path.GetFullPath(Path.Combine(
                    gameInstallDirectory,
                    executable));
                if (!string.Equals(
                        commandInterpreter,
                        Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "cmd.exe")),
                        StringComparison.OrdinalIgnoreCase))
                    return false;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
            {
                return false;
            }
        }

        const string prefix = "/D /S /C \"\"";
        if (!arguments.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || arguments.Length <= prefix.Length
            || arguments[^1] != '"')
            return false;

        int pathEnd = arguments.IndexOf('"', prefix.Length);
        if (pathEnd < prefix.Length)
            return false;

        string batchPath = arguments.Substring(prefix.Length, pathEnd - prefix.Length);
        string extension = Path.GetExtension(batchPath);
        if (!extension.Equals(".bat", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
            return false;

        batchArguments = arguments.Substring(pathEnd + 1, arguments.Length - pathEnd - 2).TrimStart();
        return true;
    }
}
