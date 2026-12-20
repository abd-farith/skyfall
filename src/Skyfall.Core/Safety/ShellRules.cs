using System.Text.RegularExpressions;

namespace Skyfall.Core.Safety;

/// <summary>
/// Judges a PowerShell command line the planner wants to run (<c>run</c>, in Background and Drive).
/// Four outcomes: never (the never-type rules: destroying data, running downloaded or hidden code, admin rights,
/// switching off defences); always ask with the exact command (destructive or sensitive: deleting, overwriting,
/// installing, system, registry, account and permission changes, stopping programs, sending data out, anything in
/// Windows' own folders); runs straight away (reading, and everyday work that destroys nothing: making files and
/// folders, copying, moving, renaming, zipping, opening apps, files and links, downloading); and anything else is
/// left to the risk check.
/// </summary>
public static partial class ShellRules
{
    public enum Kind { ReadOnly, Safe, AlwaysAsk, Judge }

    public sealed record Verdict(Kind Kind, string Reason);

    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static Regex R(string pattern) => new(pattern, Opts, TimeSpan.FromMilliseconds(250));

    private static readonly (string Reason, Regex Pattern)[] Ask =
    [
        ("deletes files or folders", R(@"\b(remove-item|ri|rm|rmdir|rd|del|erase|clear-content|clear-item|clear-recyclebin)\b")),
        // Replacing what a file holds. Appending (>>, Add-Content, Out-File -Append) and -NoClobber don't.
        // Replacing what a file holds (Out-File and > redirects are checked in Overwrites: appending doesn't count).
        ("overwrites files", R(@"\b(copy-item|cp|copy|cpi|move-item|mv|move|mi|new-item|ni|out-file|expand-archive|compress-archive|rename-item|rni)\b[^;|]*\s-force\b|\bset-content\b")),
        ("installs or removes software", R(@"\b(winget|choco|scoop|msiexec|install-\w+|uninstall-\w+|add-appxpackage|remove-appxpackage|update-\w+|dism)\b|\b(pip|pip3|npm|pnpm|yarn)\s+(install|uninstall|i|add|remove)\b")),
        ("changes the registry or system settings", R(@"\b(set-itemproperty|new-itemproperty|remove-itemproperty|rename-itemproperty|reg(\.exe)?\s+(add|delete|import|copy|load|unload)|set-(service|date|timezone|culture|winsystemlocale|winuserlanguagelist|net\w+|dnsclient\w+|localuser|printer|disk|partition|volume|item|executionpolicy)|enable-\w+|disable-\w+|setx|bcdedit|powercfg|netsh|sc(\.exe)?\s+\w+)\b|\[environment\]::setenvironmentvariable|\bhk(lm|cu|cr|u|cc):")),
        ("touches Windows or program folders", R(@"[a-z]:\\(windows|program files|program files \(x86\)|programdata)\b|\\system32\b|\$env:(windir|systemroot|programfiles)")),
        ("sends data out", R(@"\b(send-mailmessage|scp|sftp|ftp|ssh)\b|\bgit\s+push\b|\b(invoke-webrequest|iwr|invoke-restmethod|irm|curl|wget)\b[^;|]*(\s-(method|m)\s+(post|put|patch|delete)\b|\s-(body|infile|form)\b|\s(-d|--data\S*|-t|--upload-file|-f|--form|-x\s+(post|put|patch|delete))\s)|\bstart-bitstransfer\b[^;|]*-upload")),
        ("stops or starts programs or services", R(@"\b(stop-process|kill|taskkill|spps|stop-service|start-service|restart-service|suspend-service|stop-computer|restart-computer)\b")),
        // Starting apps by name, documents, folders and links is everyday; a program file could be anything you downloaded.
        ("runs a program file", R(@"\b(start-process|start|saps|invoke-item|ii)\b[^;|]*\.(exe|bat|cmd|ps1|psm1|msi|msix|appx|vbs|vbe|js|jse|wsf|scr|hta|reg|lnk)\b|(^|[;|&]\s*)(\.\\|\.\/|[a-z]:\\|~\\|\$env:\w+\\|['""])[^;|]*\.(exe|bat|cmd|ps1|msi|vbs|js|scr|hta)['""]?(\s|$)")),
        ("changes accounts or permissions", R(@"\b(icacls|takeown|cacls|net\s+(user|localgroup|share)|new-localuser|set-acl)\b")),
    ];

    // Everyday work that changes nothing that's already there (the Ask rules above catch -Force and overwrites).
    private static readonly HashSet<string> SafeVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "new-item", "ni", "mkdir", "md", "copy-item", "copy", "cp", "cpi", "move-item", "move", "mv", "mi", "rename-item", "ren",
        "rni", "compress-archive", "expand-archive", "start-process", "start", "saps", "invoke-item", "ii", "out-file",
        "add-content", "ac", "set-clipboard", "scb", "invoke-webrequest", "iwr", "invoke-restmethod", "irm", "start-sleep", "sleep",
        "set-location", "cd", "push-location", "pop-location", "explorer", "explorer.exe", "notepad", "calc", "mspaint",
    };

    // Commands that only look: every part of a pipeline must start with one of these, with no writing.
    private static readonly HashSet<string> ReadOnlyVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "get-childitem", "gci", "dir", "ls", "get-item", "gi", "get-itemproperty", "gp", "get-content", "gc", "cat", "type",
        "test-path", "resolve-path", "split-path", "join-path", "get-location", "pwd", "get-date", "get-process", "gps", "ps",
        "get-service", "gsv", "get-command", "gcm", "get-help", "get-host", "get-volume", "get-psdrive", "gdr", "get-filehash",
        "get-computerinfo", "get-ciminstance", "get-netipaddress", "get-netadapter", "get-printer", "get-appxpackage",
        "get-localuser", "get-history", "get-uptime", "get-clipboard", "get-culture", "get-timezone", "get-acl",
        "select-object", "select", "where-object", "where", "?", "sort-object", "sort", "measure-object", "measure",
        "group-object", "group", "format-table", "ft", "format-list", "fl", "format-wide", "out-string", "convertto-json",
        "convertto-csv", "convertfrom-json", "select-string", "sls", "foreach-object", "%", "write-output", "echo", "write-host",
        "findstr", "whoami", "hostname", "ipconfig", "systeminfo", "tasklist", "ver", "where.exe", "ping", "nslookup",
        "test-netconnection", "tree", "git", "dotnet", "node", "python", "py",
    };

    // Subcommands that are fine to run without asking for tools that can also change things.
    private static readonly Regex ReadOnlyToolUse = R(@"^\s*(git\s+(status|log|diff|show|branch|remote\s+-v|rev-parse|config\s+--get)|dotnet\s+(--info|--version|--list-sdks|--list-runtimes)|node\s+(-v|--version)|python\s+(-v|--version)|py\s+(-v|--version)|ipconfig(\s+/all)?\s*$)");

    /// <summary>The never-run rules come first (they're the same as the never-type ones).</summary>
    public static RuleHit? Denied(string command) => DenyRules.Denied(command);

    public static Verdict Judge(string command)
    {
        foreach (var (reason, pattern) in Ask)
            if (pattern.IsMatch(command)) return new Verdict(Kind.AlwaysAsk, reason);
        if (Overwrites(command)) return new Verdict(Kind.AlwaysAsk, "overwrites files");
        if (Classify(command, allowSafe: false)) return new Verdict(Kind.ReadOnly, "only reads");
        if (Classify(command, allowSafe: true)) return new Verdict(Kind.Safe, "changes nothing that's already there");
        return new Verdict(Kind.Judge, "");
    }

    private static readonly Regex OutFile = R(@"\bout-file\b");
    private static readonly Regex KeepsOld = R(@"\s-(noclobber|append)\b");

    /// <summary>
    /// Out-File without -NoClobber or -Append, or a > redirect into a file: both replace what the file held.
    /// Appending (>>), 2>&amp;1 and redirects to $null don't.
    /// </summary>
    internal static bool Overwrites(string command)
    {
        foreach (var statement in command.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (OutFile.IsMatch(statement) && !KeepsOld.IsMatch(statement)) return true;
            for (var i = 0; i < statement.Length; i++)
            {
                if (statement[i] != '>') continue;
                if (i + 1 < statement.Length && statement[i + 1] == '>') { i++; continue; }   // >> appends
                if (i > 0 && statement[i - 1] == '-') continue;                                 // -gt style operators don't use >, but be safe
                var rest = statement[(i + 1)..].TrimStart();
                if (rest.StartsWith('&') || rest.StartsWith("$null", StringComparison.OrdinalIgnoreCase)) continue;
                if (rest.Length > 0) return true;
            }
        }
        return false;
    }

    // Values the planner commonly computes first: a variable set to a known folder, a date, or a path.
    private static readonly Regex Assignment = R(@"^\$\w+\s*=\s*");
    private static readonly Regex KnownValue = R(@"^(\[environment\]::getfolderpath\(\s*['""]?\w+['""]?\s*\)|\(?get-date\b[^;|]*\)?|join-path\b|\[io\.path\]::combine\(|['""][^'""]*['""]$|\$env:\w+)");

    /// <summary>True when every part of every statement starts with a read-only verb (or, with <paramref name="allowSafe"/>, a safe one).</summary>
    private static bool Classify(string command, bool allowSafe)
    {
        if (command.Contains('`') || command.Contains("$(") || command.Contains('{')) return false; // hidden or nested code isn't judged here
        foreach (var raw in command.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var statement = raw;
            var assign = Assignment.Match(statement);
            if (assign.Success)
            {
                statement = statement[assign.Length..].Trim();
                if (KnownValue.IsMatch(statement)) continue;
            }
            foreach (var stage in statement.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var first = stage.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (first.StartsWith('$') || first.StartsWith('[') || first.StartsWith('&')) return false; // .NET calls and invocations aren't judged here
                if (ReadOnlyVerbs.Contains(first))
                {
                    if (first is "git" or "dotnet" or "node" or "python" or "py" or "ipconfig" && !ReadOnlyToolUse.IsMatch(stage)) return false;
                    continue;
                }
                if (!allowSafe || !SafeVerbs.Contains(first)) return false;
            }
        }
        return true;
    }
}
