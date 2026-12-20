using System.Text.RegularExpressions;

namespace Skyfall.Core.Safety;

/// <summary>A rule that matched typed text.</summary>
public sealed record RuleHit(string Rule, string Reason);

/// <summary>
/// Text Skyfall will never type, whatever the model or the user's settings say: commands that
/// destroy data, run downloaded code, or switch off the computer's defences. Checked on every
/// typed line and again on the whole line when Enter is pressed.
/// </summary>
public static partial class DenyRules
{
    private sealed record Rule(string Id, string Reason, Regex Pattern);

    private static readonly RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    private static readonly Rule[] Deny =
    [
        // Deleting files and disks.
        R("unix-rm-recursive", "deletes files without asking", @"\brm\s+(-[a-z]*\s+)*-[a-z]*(r[a-z]*f|f[a-z]*r)\b|\brm\s+.*--(recursive|no-preserve-root)"),
        R("cmd-del-tree", "deletes a folder tree", @"\b(del|erase)\s+(/[a-z]\s+)*/[a-z]*s\b|\b(rd|rmdir)\s+(/[a-z]\s+)*/s\b"),
        R("ps-remove-recurse", "deletes a folder tree", @"\b(remove-item|ri|rm|rmdir|del|erase|rd)\b[^|;\n]*\s-(r|re|rec|recu|recurse)\b"),
        R("format-volume", "formats a drive", @"\bformat(\.com)?\s+[a-z]:|\bformat-volume\b|\bclear-disk\b|\binitialize-disk\b|\bmkfs(\.\w+)?\b|\bdd\s+if="),
        R("diskpart", "changes disk partitions", @"\bdiskpart\b"),
        R("shadow-copies", "deletes backups (shadow copies)", @"\bvssadmin\b.*\bdelete\b|\bwmic\b.*\bshadowcopy\b.*\bdelete\b|\bwbadmin\b.*\bdelete\b"),
        R("secure-wipe", "wipes free space", @"\bcipher(\.exe)?\s+/w\b|\bsdelete\b"),
        R("registry-delete", "deletes registry keys", @"\breg(\.exe)?\s+delete\b|\bremove-itemproperty\b.*hk(lm|cu|cr|u)"),
        R("boot-config", "changes how Windows starts", @"\bbcdedit\b|\bbootrec\b"),
        R("unix-root", "runs as administrator on Unix", @"\bsudo\b|\bsu\s+-\s*$|\bchmod\s+-r\s+777\s+/"),
        R("fork-bomb", "floods the computer", @":\(\)\s*\{\s*:\s*\|\s*:\s*&\s*\}\s*;\s*:"),

        // Power and processes.
        R("shutdown", "shuts down or restarts the computer", @"\bshutdown(\.exe)?\s+[/-][srpfh]\b|\bstop-computer\b|\brestart-computer\b"),
        R("kill-processes", "force-quits programs", @"\btaskkill\b.*[/-]f\b|\bstop-process\b.*-force\b|\bwmic\b.*\bprocess\b.*\bdelete\b"),
        R("services", "stops or deletes system services", @"\bsc(\.exe)?\s+(delete|stop|config)\b|\bstop-service\b|\bset-service\b.*disabled"),

        // Running code from elsewhere.
        R("ps-encoded", "runs hidden (encoded) PowerShell", @"(^|\s)-e(n|nc|nco|ncod|ncode|ncoded|ncodedc\w*|c)?\s+[a-z0-9+/]{20,}={0,2}(\s|$)"),
        R("ps-invoke-expression", "runs text as code", @"\biex\b|\binvoke-expression\b|\[scriptblock\]::create|\binvoke-command\b.*-scriptblock"),
        R("download-run", "downloads and runs code", @"\b(iwr|irm|curl|wget|invoke-webrequest|invoke-restmethod)\b[^|\n]*\|\s*(iex|invoke-expression|sh|bash|zsh|powershell|pwsh|python\d?|cmd|node|perl|ruby)\b|downloadstring\s*\(|downloadfile\s*\(.*start-process"),
        R("lolbins", "runs code through a Windows helper", @"\bmshta\b|\bcertutil\b.*-urlcache|\bbitsadmin\b.*/transfer|\brundll32\b.*(javascript|http)|\bregsvr32\b.*/i:\s*https?|\bwscript\b.*https?:|\bcscript\b.*https?:"),
        R("elevate", "asks for administrator rights", @"\bstart-process\b.*-verb\s+runas|\brunas(\.exe)?\s+/user"),
        R("execution-policy", "turns off script protection", @"\bset-executionpolicy\s+(unrestricted|bypass)|-executionpolicy\s+(bypass|unrestricted)|-ep\s+bypass"),

        // Defences and accounts.
        R("defender-off", "turns off Microsoft Defender", @"\bset-mppreference\b.*-disable\w*\s+(\$true|1)|\bset-mppreference\b.*-exclusion|\badd-mppreference\b.*-exclusion|\bmpcmdrun\b.*-removedefinitions|disableantispyware|disablerealtimemonitoring"),
        R("firewall-off", "turns off the firewall", @"\bnetsh\s+(adv)?firewall\b.*\b(off|disable)\b|\bset-netfirewallprofile\b.*-enabled\s+(false|0|\$false)"),
        R("uac-off", "turns off User Account Control", @"enablelua.*\b0\b"),
        R("new-admin", "creates or promotes an administrator account", @"\bnet\s+user\b.*/add|\bnet\s+localgroup\s+administrators\b.*/add|\badd-localgroupmember\b.*administrators"),
        R("clear-logs", "erases system logs", @"\bwevtutil\s+(cl|clear-log)\b|\bclear-eventlog\b"),
        R("scheduled-task", "sets up a program to run automatically", @"\bschtasks\b.*/create|\bregister-scheduledtask\b"),
        R("autorun-registry", "sets up a program to start with Windows", @"\\currentversion\\run(once)?\b.*\b(add|set|new)"),
    ];

    private static readonly Rule[] Ask =
    [
        R("char-codes", "text is spelled with character codes", @"\$'\\x[0-9a-f]{2}|\[char\]\s*0x|\[char\]\s*\d{2,3}\s*\+|\\x[0-9a-f]{2}\\x[0-9a-f]{2}|\\u00[0-9a-f]{2}\\u00"),
        R("terminal-command", "looks like a command for a terminal", @"^\s*(powershell|pwsh|cmd(\.exe)?\s+/c|wsl|bash|python\d?\s+-c|node\s+-e)\b"),
    ];

    /// <summary>The first deny rule the text breaks, or null.</summary>
    public static RuleHit? Denied(string text) => FirstHit(text, Deny);

    /// <summary>A rule that means "ask before typing this", or null.</summary>
    public static RuleHit? NeedsAsking(string text) => FirstHit(text, Ask);

    private static RuleHit? FirstHit(string text, Rule[] rules)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var variant in TextNormalizer.Variants(text))
            foreach (var rule in rules)
                if (rule.Pattern.IsMatch(variant))
                    return new RuleHit(rule.Id, rule.Reason);
        return null;
    }

    private static Rule R(string id, string reason, string pattern) => new(id, reason, new Regex(pattern, Opts, TimeSpan.FromMilliseconds(250)));
}
