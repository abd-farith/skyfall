using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Skyfall.Core.Safety;

/// <summary>Words that mark an action as one you cannot easily undo, in several languages.</summary>
public static partial class RiskVocabulary
{
    // Stems, matched at word starts. Kept short so inflections match (delet → delete, deleting).
    private static readonly string[] RiskStems =
    [
        // English
        "send", "submit", "save$", "save as", "save changes", "don't save", "dont save", "do not save", "delet", "remov", "erase", "wipe", "destroy", "discard", "trash", "purge",
        "guardar", "enregistrer", "speichern", "salva", "opslaan",
        "pay$", "pay now", "payment", "purchas", "buy$", "buy now", "checkout", "check out", "place order", "order now",
        "submit order", "transfer", "donat", "subscrib", "unsubscrib", "confirm", "publish", "post$", "tweet", "share$", "invite",
        "sign in", "log in", "login", "signin", "sign up", "authoriz", "approv", "accept", "agree", "grant",
        "uninstall", "format disk", "format drive", "reset", "factory", "overwrite", "replace all", "empty trash",
        "empty recycle", "revoke", "cancel subscription",
        "close account", "deactivat", "terminat", "withdraw", "sell", "trade", "book now", "reserve",
        // Spanish / Portuguese
        "enviar", "eliminar", "borrar", "pagar", "comprar", "publicar", "confirmar", "transferir", "suprimir", "excluir", "apagar",
        // French
        "envoyer", "supprimer", "effacer", "payer", "acheter", "commander", "publier", "valider",
        // German
        "senden", "absenden", "löschen", "loschen", "entfernen", "bezahlen", "kaufen", "bestellen", "veröffentlichen", "bestätigen",
        // Italian / Dutch
        "invia", "elimina", "cancella", "paga", "acquista", "verzenden", "verwijderen", "betalen", "kopen",
        // Hindi / Arabic / CJK / Russian (common words)
        "भेजें", "हटाएं", "भुगतान", "إرسال", "حذف", "دفع", "شراء", "送信", "削除", "支払", "购买", "发送", "删除", "支付",
        "отправ", "удал", "оплат", "купить",
    ];

    /// <summary>Stems that mark a field as holding a secret or sensitive personal data.</summary>
    private static readonly string[] SensitiveStems =
    [
        "password", "passwd", "passcode", "passphrase", "pin$", "pin code", "otp$", "one-time", "one time", "verification code",
        "security code", "2fa$", "mfa$", "auth code", "card number", "credit card", "debit card", "cvv$", "cvc$", "csc$",
        "expiry", "expiration", "iban$", "swift code", "routing", "account number", "sort code", "ssn$", "social security",
        "tax id", "passport", "aadhaar", "pan number", "secret", "api key", "token", "private key", "seed phrase", "recovery phrase",
        "contraseña", "clave", "mot de passe", "passwort", "kennwort", "senha", "parola", "wachtwoord", "пароль", "パスワード", "密码", "पासवर्ड",
    ];

    /// <summary>Button names that back out of a dialog rather than committing to it.</summary>
    private static readonly string[] BackOutWords =
    [
        "cancel", "close", "no", "not now", "back", "dismiss", "keep", "don't", "do not", "later", "skip", "never",
        "cancelar", "cerrar", "annuler", "fermer", "non", "abbrechen", "schließen", "nein", "annulla", "chiudi", "não",
    ];

    /// <summary>
    /// What a risk word means. Sending, deleting, spending, signing in and ending an account or subscription are
    /// critical (they wait for an explicit Allow). Saving and ordinary commits ("Confirm", "Accept") just go: the
    /// user wants to be asked only before destructive or sensitive actions.
    /// </summary>
    public enum RiskKind { Sends, Deletes, Spends, SignsIn, Ends, Saves, Commits }

    private static readonly HashSet<string> SaveStems = ["save", "save as", "save changes", "guardar", "enregistrer", "speichern", "salva", "opslaan"];

    // Stems that commit something but can usually be walked back: these just go.
    // Inside a dialog about a critical word they are critical anyway (see SafetyGate).
    private static readonly HashSet<string> CommitStems = ["confirm", "approv", "accept", "agree", "confirmar", "valider", "bestätigen"];

    private static readonly HashSet<string> SendStems =
    [
        "send", "submit", "publish", "post", "tweet", "share", "invite",
        "enviar", "publicar", "envoyer", "publier", "senden", "absenden", "veröffentlichen", "invia", "verzenden",
        "भेजें", "إرسال", "送信", "发送", "отправ",
    ];

    private static readonly HashSet<string> DeleteStems =
    [
        "delet", "remov", "erase", "wipe", "destroy", "discard", "trash", "purge", "uninstall", "format disk", "format drive",
        "don't save", "dont save", "do not save", // throws away unsaved work
        "reset", "factory", "overwrite", "replace all", "empty trash", "empty recycle",
        "eliminar", "borrar", "suprimir", "excluir", "apagar", "supprimer", "effacer", "löschen", "loschen", "entfernen",
        "elimina", "cancella", "verwijderen", "हटाएं", "حذف", "削除", "删除", "удал",
    ];

    private static readonly HashSet<string> SignInStems = ["sign in", "log in", "login", "signin", "sign up", "authoriz", "grant"];

    private static readonly HashSet<string> EndStems =
        ["revoke", "cancel subscription", "close account", "deactivat", "terminat", "unsubscrib"];

    /// <summary>Sorts a stem returned by <see cref="FirstRiskWord"/>. Unknown stems count as spending money, the safe side.</summary>
    public static RiskKind KindOf(string stem)
    {
        if (CommitStems.Contains(stem)) return RiskKind.Commits;
        if (SendStems.Contains(stem)) return RiskKind.Sends;
        if (DeleteStems.Contains(stem)) return RiskKind.Deletes;
        if (SignInStems.Contains(stem)) return RiskKind.SignsIn;
        if (EndStems.Contains(stem)) return RiskKind.Ends;
        if (SaveStems.Contains(stem)) return RiskKind.Saves;
        return RiskKind.Spends;
    }

    /// <summary>True when the word means sending, deleting, paying, signing in or ending something for good.</summary>
    public static bool IsCritical(string stem) => KindOf(stem) is not (RiskKind.Commits or RiskKind.Saves);

    /// <summary>True when any risk word in the text is critical ("Confirm and publish" is, though it starts with "Confirm").</summary>
    public static bool HasCriticalWord(string? text) => AllMatches(text, RiskStems).Any(IsCritical);

    /// <summary>Every risk stem, as <see cref="FirstRiskWord"/> returns them (for tests).</summary>
    internal static IEnumerable<string> AllStems => RiskStems.Select(s => s.TrimEnd('$'));

    /// <summary>The spend stems listed explicitly, so tests can check nothing falls to <see cref="RiskKind.Spends"/> by accident.</summary>
    internal static readonly HashSet<string> SpendStems =
    [
        "pay", "pay now", "payment", "purchas", "buy", "buy now", "checkout", "check out", "place order", "order now", "submit order",
        "transfer", "donat", "subscrib", "withdraw", "sell", "trade", "book now", "reserve",
        "pagar", "comprar", "transferir", "payer", "acheter", "commander", "bezahlen", "kaufen", "bestellen", "paga", "acquista",
        "betalen", "kopen", "भुगतान", "دفع", "شراء", "支払", "购买", "支付", "оплат", "купить",
    ];

    public static bool HasRiskWord(string? text) => MatchesAny(text, RiskStems);

    public static string? FirstRiskWord(string? text) => FirstMatch(text, RiskStems);

    /// <summary>The first critical risk word in the text, else the first risk word ("Don't save" → "don't save", not "save").</summary>
    public static string? WorstRiskWord(string? text) => AllMatches(text, RiskStems).FirstOrDefault(IsCritical) ?? FirstRiskWord(text);

    public static bool HasSensitiveWord(string? text) => MatchesAny(text, SensitiveStems);

    public static bool IsBackOut(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var n = Fold(name);
        // "Close account" and "Cancel subscription" start like a back-out but commit to something.
        if (AllMatches(name, RiskStems).Any(risk => BackOutWords.Any(w => risk.StartsWith(w + " ", StringComparison.Ordinal)))) return false;
        return BackOutWords.Any(w => n == w || n.StartsWith(w + " ", StringComparison.Ordinal));
    }

    private static bool MatchesAny(string? text, string[] stems) => FirstMatch(text, stems) is not null;

    private static string? FirstMatch(string? text, string[] stems) => AllMatches(text, stems).FirstOrDefault();

    /// <summary>Every stem found in the text, in list order.</summary>
    private static IEnumerable<string> AllMatches(string? text, string[] stems)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        var t = " " + Fold(text) + " ";
        foreach (var entry in stems)
        {
            var whole = entry.EndsWith('$');
            var stem = whole ? entry[..^1] : entry;
            var idx = 0;
            while ((idx = t.IndexOf(stem, idx, StringComparison.Ordinal)) >= 0)
            {
                var before = t[idx - 1];
                var after = t[idx + stem.Length];
                // A stem must start a word (non-Latin scripts have no spaces, so they match anywhere).
                var startsWord = !char.IsLetterOrDigit(before) || !IsLatin(stem[0]);
                var endsWord = !whole || !char.IsLetterOrDigit(after);
                if (startsWord && endsWord)
                {
                    yield return stem;
                    break;
                }
                idx += stem.Length;
            }
        }
    }

    private static bool IsLatin(char c) => c < 0x250;

    /// <summary>Lowercase, split camelCase and snake_case, collapse spaces.</summary>
    public static string Fold(string text)
    {
        var s = CamelRegex().Replace(text, "$1 $2");
        s = s.Replace('_', ' ').Replace('-', ' ').ToLower(CultureInfo.InvariantCulture);
        return SpaceRegex().Replace(s, " ").Trim();
    }

    [GeneratedRegex(@"([a-z])([A-Z])")]
    private static partial Regex CamelRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}

/// <summary>Normalizes text before deny-rule matching so obfuscation does not slip through.</summary>
public static partial class TextNormalizer
{
    /// <summary>Variants of the text to check: plain normalized, and with shell escape tricks removed.</summary>
    public static IEnumerable<string> Variants(string text)
    {
        var plain = Basic(text);
        yield return plain;
        // cmd caret escapes, PowerShell backtick escapes, quote splitting (r""m), %var:~0,1% slicing.
        var stripped = plain.Replace("^", "").Replace("`", "").Replace("\"", "").Replace("'", "");
        stripped = EnvSliceRegex().Replace(stripped, "");
        stripped = SpaceRegex().Replace(stripped, " ");
        if (stripped != plain) yield return stripped;
    }

    public static string Basic(string text)
    {
        var s = text.Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == UnicodeCategory.Format) continue; // zero-width and direction marks
            if (c == '­') continue; // soft hyphen
            sb.Append(char.IsWhiteSpace(c) ? ' ' : c);
        }
        return SpaceRegex().Replace(sb.ToString().ToLowerInvariant(), " ").Trim();
    }

    [GeneratedRegex(@"%[^%\s]{1,40}:~[^%]{1,20}%")]
    private static partial Regex EnvSliceRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
