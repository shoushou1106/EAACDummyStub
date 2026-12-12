using System.Diagnostics;
using System.Text;

using Microsoft.Win32.SafeHandles;

using EAACDummyStub;

const string configFileName = "EAAntiCheat.cfg";
const string argsFileName = "EAACDummyStub.Args.txt";
const string logFileName = "EAACDummyStub.log";
const string stubArgPrefix = "--EAACDummyStub";

// The stub sits next to the game, resolve everything relative to itself.
string gameDirectory = AppContext.BaseDirectory;
bool wait = false, pause = false, writeLog = false;
int exitCode = 0;

StringBuilder logBuffer = new();
logBuffer.AppendLine($"=== {DateTime.UtcNow:O} (PID: {Environment.ProcessId}) ===");

void Log(string message)
{
    Console.WriteLine(message);
    logBuffer.AppendLine(message);
}

void LogError(string message)
{
    Console.Error.WriteLine(message);
    logBuffer.AppendLine(message);
}

void LogList(string label, IReadOnlyCollection<string> items)
{
    Log($"[EAAC Dummy Stub] {label}:");
    foreach ((int i, string item) in items.Index())
    {
        Log($"  [{i}] {item}");
    }
}

void FlushLog()
{
    if (!writeLog || logBuffer.Length == 0)
    {
        return;
    }

    string logPath = Path.Combine(gameDirectory, logFileName);
    try
    {
        File.AppendAllText(logPath, logBuffer.ToString(), Encoding.UTF8);
        logBuffer.Clear();
    }
    catch (Exception ex)
    {
        writeLog = false;
        Console.Error.WriteLine($"[EAAC Dummy Stub] Failed to write log file '{logPath}': {ex}");
    }
}

Log($"[EAAC Dummy Stub] Working directory: {Environment.CurrentDirectory}");
Log($"[EAAC Dummy Stub] GAME_DATA_DIR: {Environment.GetEnvironmentVariable("GAME_DATA_DIR") ?? "<not set>"}");
LogList($"Received {args.Length} argument(s)", args);

try
{
    // Extra arguments from the text file next to the stub, appended after the received ones.
    List<string> allArgs = [.. args];
    EnumerationOptions caseInsensitive = new() { MatchCasing = MatchCasing.CaseInsensitive };
    foreach (string argsPath in Directory.EnumerateFiles(gameDirectory, argsFileName, caseInsensitive))
    {
        List<string> fileArgs = ReadArgsFile(argsPath);
        LogList($"Loaded {fileArgs.Count} argument(s) from {Path.GetFileName(argsPath)}", fileArgs);
        allArgs.AddRange(fileArgs);
    }

    // --EAACDummyStub-Wait    Stay alive until the game exits and return its exit code
    // --EAACDummyStub-Pause   Wait for a key press before the stub closes, to read the output
    // --EAACDummyStub-Log     Append console output to EAACDummyStub.log next to the stub
    // Stub-only switches are stripped so the game never sees them.
    List<string> gameArgs = [];
    foreach (string arg in allArgs)
    {
        if (!arg.StartsWith(stubArgPrefix, StringComparison.OrdinalIgnoreCase))
        {
            gameArgs.Add(arg);
            continue;
        }

        switch (arg[stubArgPrefix.Length..].ToLowerInvariant())
        {
            case "-wait":
                wait = true;
                Log("[EAAC Dummy Stub] Stub option -Wait received and excluded");
                break;
            case "-pause":
                pause = true;
                Log("[EAAC Dummy Stub] Stub option -Pause received and excluded");
                break;
            case "-log":
                writeLog = true;
                Log("[EAAC Dummy Stub] Stub option -Log received and excluded");
                break;
            default:
                Log($"[EAAC Dummy Stub] Ignoring and excluding unknown stub option: {arg}");
                break;
        }
    }

    string configPath = Path.Combine(gameDirectory, configFileName);
    List<GameProfile> profiles = EaacConfig.Read(configPath);
    foreach (GameProfile p in profiles)
    {
        Log($"[EAAC Dummy Stub] Profile '{p.Name}': {p.Executable} (ID: {p.GameId})");
    }

    // Prefer the "default" profile, but fall back to whichever executable is actually installed (e.g. trial)
    GameProfile profile = profiles
        .OrderByDescending(static p => p.Name == "default")
        .FirstOrDefault(p => File.Exists(Path.Combine(gameDirectory, p.Executable)))
        ?? throw new FileNotFoundException($"None of the executables listed in {configFileName} exist in {gameDirectory}");

    string gamePath = Path.Combine(gameDirectory, profile.Executable);
    Log($"[EAAC Dummy Stub] Launching '{profile.Name}' profile: {gamePath}");
    LogList($"Forwarding {gameArgs.Count} argument(s) to game", gameArgs);

    ProcessStartInfo startInfo = new(gamePath, gameArgs)
    {
        WorkingDirectory = gameDirectory,
        InheritedHandles = [],
    };
    using SafeProcessHandle game = SafeProcessHandle.Start(startInfo);
    Log($"[EAAC Dummy Stub] Game started, PID: {game.ProcessId}");

    // Exit right after launching unless asked to wait.
    if (wait)
    {
        Log("[EAAC Dummy Stub] Waiting for the game to exit...");
        FlushLog();
        ProcessExitStatus status = game.WaitForExit();
        exitCode = status.ExitCode;
        Log($"[EAAC Dummy Stub] Game exited with code: {exitCode}");
    }
}
catch (Exception ex)
{
    LogError($"[EAAC Dummy Stub] Error occurred: {ex}");
    exitCode = 1;
    pause = true;
}
finally
{
    logBuffer.AppendLine();
    FlushLog();
}

if (pause && !Console.IsInputRedirected)
{
    Console.WriteLine("Press any key to exit.");
    Console.ReadKey(true);
}
return exitCode;

// Each line split on whitespace, double quotes group text containing spaces.
// Blank lines and lines starting with '#' are ignored.
static List<string> ReadArgsFile(string path)
{
    List<string> result = [];
    foreach (string rawLine in File.ReadLines(path))
    {
        string line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#'))
        {
            continue;
        }

        StringBuilder current = new();
        bool inQuotes = false, hasToken = false;
        foreach (char c in line)
        {
            if (c == '"')
            {
                inQuotes = !inQuotes;
                hasToken = true;
            }
            else if (char.IsWhiteSpace(c) && !inQuotes)
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
            }
            else
            {
                current.Append(c);
                hasToken = true;
            }
        }
        if (hasToken)
        {
            result.Add(current.ToString());
        }
    }
    return result;
}