using Aeris.Core;

namespace Aeris.Speech;

// Dispatcher only. Never retain audio, transcripts, target labels, user ids,
// provider output, windows or the Job itself in the diagnostic view.
internal sealed class VoiceTrace(Func<long>? clock = null)
{
    readonly Func<long> now = clock ?? (() => Environment.TickCount64);
    readonly record struct Owner(Guid Task, int Revision);
    sealed class Entry(long segment, long started)
    {
        internal long Segment => segment;
        internal long Started => started;
        internal Owner? Job;
        internal string Intake = "Обнаружена речь";
        internal string? Stream, Route, Planner, Result;
        internal bool Reviewed;
        internal long? Decoded, Input, Preview, End, FromEnd;
        internal int Updates;
        internal int? Frames;

        public override string ToString()
        {
            var fields = new List<string> { Decoded is { } time ? $"{Intake} ({time} мс)" : Intake };
            if (Preview is { } first) fields.Add($"Первый фрагмент через {first} мс, обновлений {Updates}");
            if (Frames is { } count) fields.Add($"Кадров во время речи в памяти {count}");
            if (Stream != null) fields.Add(Stream);
            if (Route != null) fields.Add(Route);
            if (Planner != null) fields.Add(Planner);
            if (Reviewed) fields.Add("Был запрос согласия");
            if (Input is { } at) fields.Add($"Попытка ввода через {at} мс");
            if (FromEnd is { } delay) fields.Add($"От конца фразы до ввода {delay} мс");
            if (Result != null) fields.Add(Result);
            return string.Join(" · ", fields);
        }
    }

    Entry? hearing, task;
    internal event Action? Changed;

    internal string Description
    {
        get
        {
            if (hearing == null) return "Речь пока не обнаружена.";
            return task == null || hearing == task ? hearing.ToString() :
                $"Последняя реплика — {hearing}\nПоследнее поручение — {task}";
        }
    }

    internal void Onset(long segment)
    {
        if (hearing != null && segment <= hearing.Segment) return;
        hearing = new(segment, now());
        Changed?.Invoke();
    }

    internal void Sample(long segment, int frames, bool preview)
    {
        if (hearing == null || hearing.Segment != segment || hearing.Decoded != null) return;
        hearing.Frames = frames;
        if (preview)
        {
            hearing.Preview ??= now() - hearing.Started;
            hearing.Updates++;
        }
        Changed?.Invoke();
    }

    internal void Endpoint(long segment, long through)
    {
        if (hearing?.Segment == segment && through >= segment && through <= now()) hearing.End = through;
    }

    internal void Heard(long segment, SpeechIntent intent, bool recognized, bool words)
    {
        if (hearing == null || hearing.Segment != segment || hearing.Decoded != null) return;
        hearing.Decoded = now() - hearing.Started;
        hearing.Intake = !words ? "Слова не распознаны" : !recognized ? "Голос не опознан" : intent switch
        {
            SpeechIntent.Task => "Голос опознан, реплика принята",
            SpeechIntent.Activate => "Голос опознан, сеанс открыт",
            SpeechIntent.Control => "Команда управления",
            SpeechIntent.Consent => "Ответ на запрос согласия",
            _ => "Голос опознан, реплика пропущена"
        };
        Changed?.Invoke();
    }

    internal void Begin(long? segment, Job job)
    {
        if (segment == null) return;
        task = hearing?.Segment == segment ? hearing : new(segment.Value, now()) { Intake = "Поручение принято" };
        hearing ??= task;
        task.Job = new(job.Id, job.Revision);
        Changed?.Invoke();
    }

    bool Matches(Job job) => task?.Job == new Owner(job.Id, job.Revision);

    internal void Stream(long segment, long voicedAt, long audio, long image, int frames)
    {
        var entry = hearing?.Segment == segment ? hearing : task?.Segment == segment ? task : null;
        if (entry == null) return;
        entry.Stream = audio == 0 ? "Qwen · отправка звука не завершена" :
            $"Qwen · первый звук через {audio - voicedAt} мс" +
            (image == 0 ? ", без кадра" : $", первый кадр через {image - voicedAt} мс, кадров {frames}");
        Changed?.Invoke();
    }

    internal void OmniRoute(Job job, bool direct)
    {
        if (!Matches(job)) return;
        task!.Route = direct ? "Предложение Qwen принято для проверки" : "Передано планировщику";
        Changed?.Invoke();
    }

    internal void Transcription(long segment, bool cloud, int? status)
    {
        if (hearing?.Segment != segment) return;
        hearing.Stream = cloud ? Aeris.Cloud.Inworld.Label : status is { } code
            ? $"Inworld · HTTP {code}, локальное распознавание" : "Локальное распознавание";
        Changed?.Invoke();
    }

    internal void Planning(Job job, string model, bool answered)
    {
        if (!Matches(job)) return;
        task!.Planner = $"{model} · " + (answered ? "ответ получен" : "запрос решения");
        Changed?.Invoke();
    }

    internal void Review(Job job)
    {
        if (!Matches(job)) return;
        task!.Reviewed = true;
        Changed?.Invoke();
    }

    internal void Dispatch(Job job)
    {
        if (!Matches(job) || task!.Input != null) return;
        long at = now();
        task.Input = at - task.Started;
        if (task.End is { } end) task.FromEnd = at - end;
        Changed?.Invoke();
    }

    internal void Finish(Job job, StepStatus status)
    {
        if (!Matches(job)) return;
        task!.Result = status switch
        {
            StepStatus.Applied or StepStatus.AlreadySatisfied => "Результат проверен",
            StepStatus.Question => "Нужно уточнение",
            StepStatus.Calculated or StepStatus.Answer => "Ответ на экране",
            StepStatus.Cancelled => "Отменено",
            StepStatus.NotStarted => "Ввода не было",
            StepStatus.MissingTarget => "Объект не найден",
            StepStatus.Unknown or StepStatus.NeedsVerification => "Итог не подтверждён",
            _ => "Завершено без подтверждения результата"
        };
        Changed?.Invoke();
    }

    internal void Gap(bool overloaded)
    {
        hearing = new(-1, now()) { Intake = overloaded ? "Распознавание не успело за речью" : "Пропуск звука микрофона" };
        Changed?.Invoke();
    }

    internal void Clear()
    {
        hearing = task = null;
        Changed?.Invoke();
    }
}
