using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Aeris.Cloud;

public sealed record Query(Guid Session, Guid TaskId, Model Model, string Text, int MaxOutput = 1200,
    byte[]? Image = null, bool Structured = false)
{
    // The observer receives text only. It never owns the HTTP operation or the receipt.
    public Action<string>? TextDelta { get; init; }
    // Optional callback fired during SSE as soon as a complete function_call item arrives.
    public Action<AgentToolCall>? OnToolCall { get; init; }
    // Optional telemetry mark fired when HTTP response headers arrive.
    public Action? OnHeaders { get; init; }
    public ModelProfile? Profile { get; init; }
    public string ModelId => Profile?.Id ?? Model.Id();
    public OmniInput? Omni { get; init; }
    public Video? Video { get; init; }
    public string? Instructions { get; init; }
    public AgentTurn? Agent { get; init; }
    internal int TextBytes => Encoding.UTF8.GetByteCount(Text) +
        (Instructions == null ? 0 : Encoding.UTF8.GetByteCount(Instructions)) +
        (Agent == null ? 0 : Agent.TotalTextBytes);
    internal int AgentImageCount => Agent?.ImageCount ?? 0;
    public JsonElement? ResponseSchema { get; init; }
    internal int SchemaBytes => ResponseSchema is { } schema ? Encoding.UTF8.GetByteCount(schema.GetRawText()) : 0;

    public void Validate()
    {
        Profile?.Validate();
        if ((Model == Model.Custom) != (Profile != null) ||
            Profile != null && ((Profile.Api == ModelApi.GeminiLive) != (Video != null) ||
                                (Image != null || AgentImageCount > 0) && !Profile.Vision) ||
            !Enum.IsDefined(Model) || Session == Guid.Empty || TaskId == Guid.Empty ||
            Agent == null && (string.IsNullOrWhiteSpace(Text) || Text.Length > 96_000 || TextBytes > 96_000 ||
                Instructions != null && (!Structured || string.IsNullOrWhiteSpace(Instructions) || Instructions.Length > 96_000)) ||
            Agent != null && (Agent.Messages.Count == 0 || TextBytes > 360_000 || AgentImageCount > 12 ||
                Agent.Messages.Any(m => m.Image is { Length: 0 or > 4_194_304 }) ||
                Instructions is { Length: > 96_000 }) ||
            ResponseSchema is { } schema && (!Structured || !Model.SupportsSchema(Profile) ||
                schema.ValueKind != JsonValueKind.Object || SchemaBytes > 16_384) ||
            (Model == Model.Qwen) != (Omni != null) ||
            Omni != null && (Structured || Image != null || Agent != null) ||
            Video != null && (Model is not (Model.Live or Model.Custom) || Structured || Image != null || Agent != null) ||
            MaxOutput is < 16 or > 8192 || Image is { Length: 0 or > 4_194_304 })
            throw new ArgumentException("Недопустимый запрос модели.");
    }
}

public sealed record Reply(string Text, Usage? Usage)
{
    public AgentToolCall[]? ToolCalls { get; init; }
    public string? ResponseId { get; init; }
}
public enum ChargeStatus { Reserved, Received, Incomplete, Cancelled, Failed }
public sealed record Ticket(Guid Id, Model Model, DateTimeOffset At, decimal Reserve)
{
    internal ModelProfile? Profile { get; init; }
}

public interface IAccounting
{
    Ticket Reserve(Query query);
    void Complete(Ticket ticket, ChargeStatus result, Usage? usage, long milliseconds);
}

public interface IModelClient
{
    Task<Reply> AskAsync(Query query, CancellationToken token);
}

public sealed class AccountingException(string message, Exception? inner = null) : Exception(message, inner);
public sealed class LimitException(string message, decimal requested) : Exception(message)
{
    public decimal Requested { get; } = requested;
}

public sealed class MeteredClient : IModelClient
{
    private readonly IAccounting accounting;
    private readonly Func<Query, CancellationToken, Task<Reply>> send;

    internal MeteredClient(IAccounting accounting, Func<Query, CancellationToken, Task<Reply>> send)
    {
        this.accounting = accounting;
        this.send = send;
    }

    public async Task<Reply> AskAsync(Query query, CancellationToken token)
    {
        query.Validate();
        token.ThrowIfCancellationRequested();
        Ticket ticket;
        try { ticket = accounting.Reserve(query); }
        catch (LimitException) { throw; }
        catch (Exception ex) { throw new AccountingException("Не удалось зарезервировать расходы.", ex); }

        var clock = Stopwatch.StartNew();
        var result = ChargeStatus.Failed;
        Usage? usage = null;
        try
        {
            token.ThrowIfCancellationRequested();
            var reply = await send(query, token).ConfigureAwait(false);
            usage = reply.Usage is { Valid: true } ? reply.Usage : null;
            result = usage == null ? ChargeStatus.Incomplete : ChargeStatus.Received;
            token.ThrowIfCancellationRequested();
            return reply;
        }
        catch (OperationCanceledException)
        {
            result = ChargeStatus.Cancelled;
            throw;
        }
        finally
        {
            // Complete never releases a reservation on an ambiguous outcome.
            try { accounting.Complete(ticket, result, usage, clock.ElapsedMilliseconds); }
            catch (Exception ex) { throw new AccountingException("Не удалось проверить журнал расходов.", ex); }
        }
    }
}
