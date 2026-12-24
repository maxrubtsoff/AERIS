using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Aeris.Core;
using Aeris.Vision;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    // Do not key an attempted delivery on a status label which may change after a timeout.
    readonly HashSet<(Surface Surface, string Fingerprint)> deliveries = [];

    string DeliveryKey(Inspection state)
    {
        var fields = state.Elements.Where(e => e.Kind is "Edit" or "Document" or "ComboBox").Select(e =>
        {
            var value = attachments.FirstOrDefault(a => a.FullPath.Equals(e.Value, StringComparison.OrdinalIgnoreCase))?.Digest ?? e.Value;
            return $"{e.Label.Length}/{e.Label}{value.Length}/{value}";
        }).Order(StringComparer.Ordinal);
        string data = string.Join("", fields);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data == "" ? state.Relevant : data)));
    }

    static string? Recipient(Inspection state)
    {
        var matches = state.Elements.Where(e => e.Kind is "Edit" or "ComboBox" &&
            Commands.Normalize(e.Label) is "получатель" or "адресат" or "кому" or "recipient" or "to").ToArray();
        if (matches.Length != 1 || !matches[0].Enabled) return null;
        string value = matches[0].Value;
        return value.Length is > 0 and <= 200 && !value.Contains(Privacy.Hidden) && !string.IsNullOrWhiteSpace(value)
            ? value : null;
    }

    static readonly Regex attachmentMention = new(
        @"вложен|прикреп|файл|attachment|document|aeris-share|https?://|[a-z]:[\\/]|\\\\", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    static string? PlainMessage(Inspection state, string button)
    {
        if (Commands.Normalize(button) is not ("отправить сообщение" or "send message") ||
            Recipient(state) is not { } address || state.Elements.Count(e => e.Kind is "Edit" or "Document" or "ComboBox") != 2)
            return null;
        var body = state.Elements.SingleOrDefault(e => e.Kind == "Edit" && e.Enabled &&
            Commands.Normalize(e.Label) is "текст сообщения" or "сообщение" or "message" or "message text");
        if (body == null || string.IsNullOrWhiteSpace(body.Value) || body.Value.Length > 2500 || state.Elements.Any(e =>
            e.Kind is "Image" or "Hyperlink" || e.Label.Contains(Privacy.Hidden) || e.Value.Contains(Privacy.Hidden) ||
            e.Label.EndsWith('…') || e.Value.EndsWith('…') ||
            attachmentMention.IsMatch(e.Label + " " + e.Value))) return null;
        return $"Получатель · {address}\nТекст сообщения · {body.Value}";
    }

    static bool SelectedContent(Inspection state)
    {
        if (Recipient(state) == null) return false;
        var fields = state.Elements.Where(e => e.Kind is "Edit" or "Document" or "ComboBox").ToArray();
        if (fields.Any(f => f.Label.EndsWith('…') || f.Value.EndsWith('…') || f.Value.Contains(Privacy.Hidden))) return false;
        return fields.Any(f => !string.IsNullOrWhiteSpace(f.Value) &&
            (Scope.FileField(f.Label) || Commands.Normalize(f.Label) is "сообщение" or "текст сообщения" or
                "текст письма" or "содержание" or "текст" or "message" or "message text" or "message body" or "body"));
    }

    // Preserve punctuation in addresses. "ivan.petrov" and "ivan-petrov" can be different users.
    static readonly Regex receiptPrefix = new(
        @"^(?:(?:документ|файл|письмо|сообщение|message|file|document|email)\s+)?(?:(?:доставлен|отправлен)[оа]?|sent|delivered)[.!]?\s+(?:(?:получатель|recipient)\s*[:—-]\s*|to\s+)?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    static bool AddressedReceipt(string line, string recipient)
    {
        if (line.Contains(Privacy.Hidden) || recipient.Length < 2) return false;
        var prefix = receiptPrefix.Match(line);
        return prefix.Success && line[prefix.Length..].Trim() == recipient.Trim();
    }

    static string? NewReceipt(Inspection state, IEnumerable<string> before, IEnumerable<string> after)
    {
        var address = Recipient(state);
        if (address == null || before.Any(l => AddressedReceipt(l, address))) return null;
        var proof = after.Where(l => AddressedReceipt(l, address)).Take(2).ToArray();
        return proof.Length == 1 ? proof[0] : null;
    }

    static string? Receipt(Inspection before, Inspection now)
    {
        static IEnumerable<string> Evidence(Inspection window) =>
            window.Elements.Where(f => f.Kind is "Text" or "StatusBar" or "ListItem")
                .Select(f => $"{f.Label} {f.Value}".Trim());
        return Recipient(before) == Recipient(now) ? NewReceipt(before, Evidence(before), Evidence(now)) : null;
    }

    static string? ScreenReceipt(Inspection state, Reading before, Reading after) =>
        NewReceipt(state, before.Lines.Select(l => l.Text), after.Lines.Select(l => l.Text));
}
