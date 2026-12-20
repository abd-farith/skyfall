using System.Text.RegularExpressions;

namespace Skyfall.Core.Safety;

/// <summary>
/// Judges a PowerShell command line the planner wants to run (Drive mode's <c>run</c> command).
/// Three outcomes: never (the never-type rules: destroying data, running downloaded or hidden code,
/// admin rights, switching off defences), always ask with the exact command (deleting, moving, installing,
/// system and registry changes, sending data out, stopping programs), and read-only commands that run
/// straight away. Anything else is left to the risk check.
/// </summary>
public static partial class ShellRules
{
    public enum Kind { ReadOnly, AlwaysAsk, Judge }

    public sealed record Verdict(Kind Kind, string Reason);

    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static Regex R(string pattern) => new(pattern, Opts, TimeSpan.FromMilliseconds(250));

    private static readonly (string Reason, Regex Pattern)[] Ask =
    [
        ("deletes files or folders", R(@"\b(remove-item|ri|rm|rmdir|rd|del|erase|clear-content|clear-item|clear-recyclebin)\b")),
        ("moves or renames files", R(@"\b(move-item|mi|mv|move|rename-item|rni|ren|rename)\b")),
        ("overwrites files", R(@"\bcopy-item\b.*-force|\bset-content\b|\bout-file\b|(^|[^-])>{1,2}\s*[^&\s]")),
        ("installs or removes software", R(@"\b(winget|choco|scoop|msiexec|install-\w+|uninstall-\w+|add-appxpackage|remove-appxpackage|update-\w+|dism)\b|\b(pip|pip3|npm|pnpm|yarn)\s+(install|uninstall|i|add|remove)\b")),
        ("changes the registry or system settings", R(@"\b(set-itemproperty|new-itemproperty|remove-itemproperty|rename-itemproperty|reg(\.exe)?\s+(add|import|copy|load|unload)|set-(service|date|timezone|culture|winsystemlocale|winuserlanguagelist|net\w+|dnsclient\w+|localuser|printer|disk|partition|volume|item|content)|enable-\w+|disable-\w+|setx|bcdedit|powercfg|netsh|sc(\.exe)?\s+\w+)\b|\[environment\]::setenvironmentvariable|\bhk(lm|cu|cr|u|cc):")),
        ("touches Windows or program folders", R(@"[a-z]:\\(windows|program files|program files \(x86\)|programdata)\b|\\system32\b|\$env:(windir|systemroot|programfiles)")),
        ("sends data over the network", R(@"\b(send-mailmessage|scp|sftp|ftp|ssh|curl|wget|invoke-webrequest|iwr|invoke-restmethod|irm|start-bitstransfer)\b|\bgit\s+push\b")),
        ("stops or starts programs or services", R(@"\b(stop-process|kill|taskkill|spps|stop-service|start-service|restart-service|suspend-service)\b")),
        ("changes accounts or permissions", R(@"\b(icacls|takeown|cacls|net\s+(user|localgroup|share)|new-localuser|set-acl)\b")),
    ];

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
        return IsReadOnly(command) ? new Verdict(Kind.ReadOnly, "only reads") : new Verdict(Kind.Judge, "");
    }

    private static bool IsReadOnly(string command)
    {
        if (command.Contains('>') || command.Contains('`') || command.Contains("$(")) return false;
        foreach (var statement in command.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            foreach (var stage in statement.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var first = stage.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                if (first.StartsWith('$') || first.StartsWith('[')) return false; // assignments and .NET calls aren't judged here
                if (!ReadOnlyVerbs.Contains(first)) return false;
                if (first is "git" or "dotnet" or "node" or "python" or "py" or "ipconfig" && !ReadOnlyToolUse.IsMatch(stage)) return false;
            }
        }
        return true;
    }
}
