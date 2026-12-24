using System.Text.RegularExpressions;

namespace Aeris.Core;

// Only a model decision made before disclosing the screen can bind a direct
// request. It expires on revision and cannot itself supply evidence from Windows.
public sealed record DirectRequest(string Kind, string Subject, string Content);

public static class RequestPolicy
{
    static bool Named(string goal, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Contains(Privacy.Hidden) ||
            value.Any(char.IsControl) || value.EndsWith('…')) return false;
        int at = goal.IndexOf(value, StringComparison.OrdinalIgnoreCase);
        int end = at + value.Length;
        bool Boundary(int i) => i < 0 || i >= goal.Length || char.IsWhiteSpace(goal[i]) || "«»“”\",!?;:".Contains(goal[i]);
        return at >= 0 && Boundary(at - 1) && (Boundary(end) || end == goal.Length - 1 && goal[end] == '.');
    }

    public static bool Grounded(string goal, DirectRequest request) =>
        Named(goal, request.Subject) && (request.Kind switch
        {
            "remove" => request.Content.Length == 0,
            "send" => Named(goal, request.Content),
            "pay" => Named(goal, request.Content) && request.Content.Any(char.IsDigit) &&
                (request.Content.Any(c => char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.CurrencySymbol) ||
                 Regex.IsMatch(Commands.Normalize(request.Content), @"\b(руб(?:л\w*)?|евро|доллар\w*|юан\w*|rub|usd|eur|cny|gbp)\b")),
            _ => false
        });

    // These are labels observed in the application, never the user's verbs.
    public static string? ConsequenceOf(Operation step)
    {
        if (step.Effect is Effect.Message or Effect.Send) return "send";
        if (step.Effect == Effect.Remove) return "remove";
        if (step.Effect is not (Effect.Press or Effect.Unknown or Effect.Select or Effect.Open)) return null;
        var label = Commands.Normalize(step.Target.Split(" — ")[^1]);
        if (Scope.Sending(label)) return "send";
        if (Regex.IsMatch(RiskPolicy.StripSafeClear(label), @"\b(удал\w*|стереть|очист\w*|уничтож\w*|delete|remove|erase)\b")) return "remove";
        if (Regex.IsMatch(label, @"\b(оплат\w*|платеж\w*|купить|перевести|pay|purchase|buy|checkout)\b")) return "pay";
        return null;
    }

    public static string? Blocked(string goal, Operation step, DirectRequest? direct = null)
    {
        const string uncertain = "Не удалось однозначно сверить действие с поручением. Ничего не изменил.";
        var decision = RiskPolicy.Review(step);
        if (decision.Clarify || string.IsNullOrWhiteSpace(goal)) return uncertain;
        if (ConsequenceOf(step) is { } effect)
        {
            bool bound = direct != null && direct.Kind == effect && Grounded(goal, direct) &&
                string.Equals(step.Subject, direct.Subject, StringComparison.OrdinalIgnoreCase);
            return effect switch
            {
                "send" => bound && step.Effect == Effect.Message && step.Content == direct!.Content
                    ? null : "Не отправил. Нужны прямое поручение, точный получатель и содержимое.",
                "remove" => bound && step.Effect is Effect.Remove or Effect.Press && step.Content == null
                    ? null : "Не удалил. Не удалось сверить названный объект с выбранным.",
                _ => bound && step.Effect == Effect.Press && step.Content == direct!.Content
                    ? null : "Не оплатил. Не удалось сверить получателя и сумму с поручением."
            };
        }
        if (step.Effect is Effect.Observe or Effect.Highlight) return null;
        if (step.Effect is Effect.Unknown or Effect.Post) return uncertain;
        if (step.Effect is Effect.Write or Effect.Replace or Effect.Drag or Effect.Device &&
            step.Model is { OthersAffected: true } or { Reversible: false }) return uncertain;
        if (step.Effect is Effect.Press or Effect.Open && (decision.Level == Risk.High ||
            RiskPolicy.MayChangeData(step.Target.Split(" — ")[^1]) ||
            step.Model is { OthersAffected: true } or { Reversible: false })) return uncertain;
        return null;
    }
}
