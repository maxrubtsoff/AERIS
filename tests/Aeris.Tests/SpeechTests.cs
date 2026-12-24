namespace Aeris.Tests;

public class SpeechTests
{
    [Theory]
    [InlineData("Не отправляй файл")]
    [InlineData("Пожалуйста, не отправляй")]
    [InlineData("Нет, ничего не меняй")]
    [InlineData("Не нажимай на кнопку")]
    [InlineData("Не включай фильтр")]
    [InlineData("Пожалуйста, не выключай фильтр")]
    [InlineData("Продолжу сам.")]
    [InlineData("Дальше я сама")]
    [InlineData("Я сделаю сам")]
    public void NegativeInstructionCanCancelButCannotAuthorize(string phrase)
    {
        var addressed = "Аэрис, " + phrase;
        AgentPlan.AssertRequest(addressed);
        Assert.Equal(SpeechIntent.Ignore, Route(addressed, verified: false, pending: true).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route(addressed, final: false, pending: true).Intent);
        Assert.Equal(SpeechIntent.Consent, Route(addressed, pending: true).Intent);
        AgentPlan.AssertRequest("Прочитай сообщение «" + phrase + "»");
    }

    static SpeechTurn Route(string s, bool active = false, bool verified = true, bool final = true, bool muted = false, bool pending = false) =>
        SpeechPolicy.Route(s, verified, final, active, muted, pending, "Аэрис", Commands.Defaults());

    [Fact]
    public void DoesNotConfuseWhoWillContinue()
    {
        foreach (var phrase in new[] { "сделай сам", "продолжи сам", "объясни как я сделаю сам", "я продолжу сама" })
            AgentPlan.AssertRequest(phrase);
    }

    [Fact]
    public void FirstPersonCommentsReachTheModelOrPendingReview()
    {
        foreach (var phrase in new[] { "Открою отчёт.", "Я открою отчёт.", "Сейчас я отправлю файл.",
            "Я сейчас поменяю фильтр.", "Покажу документ.", "Перефразирую выделенный текст.",
            "Я скопирую эту строку.", "Сейчас отредактирую её.", "Экспортирую." })
        {
            Assert.Equal(SpeechIntent.Task, Route(phrase, true).Intent);
            Assert.Equal(SpeechIntent.Consent, Route(phrase, true, pending: true).Intent);
        }
        foreach (var phrase in new[] { "Открой отчёт.", "Я открою документ, а ты включи фильтр.",
            "Я отправлю файл?", "Я продолжу сам.", "Аэрис, я открою отчёт", "Открой тот вариант",
            "Я открою сам, не нажимай на кнопку", "Перефразируй выделенный текст.",
            "Скопируй эту строку.", "Я скопирую текст, а ты открой документ.", "Вторую строку вправо." })
            Assert.Equal(SpeechIntent.Task, Route(phrase, true).Intent);
    }

    [Fact]
    public void ADisplayChangeIsAnInstructionEvenDuringConsent()
    {
        AgentPlan.AssertRequest("Перейди на второй монитор");
        AgentPlan.AssertRequest("Не перееди на второй монитор.");
        AgentPlan.AssertRequest("Перейди на второй монитор и подтверди");
        Assert.Equal(SpeechIntent.Consent, Route("Аэрис перейди на второй монитор", true, pending: true).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route("Перейди на второй монитор", true, pending: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route("Перейди на второй монитор", true, verified: false, pending: true).Intent);
    }

    [Fact]
    public void WakeAndInterruption()
    {
        Assert.Equal(SpeechIntent.Ignore, Route("Открой браузер").Intent);
        Assert.Equal(SpeechIntent.Ignore, Route("Аэрис, открой браузер", verified: false).Intent);
        Assert.Equal(SpeechIntent.Activate, Route("Аэрис!").Intent);
        Assert.Equal(SpeechIntent.Task, Route("Открой браузер", active: true).Intent);
        Assert.Equal("не отправляй файл.", Route("Аэрис, не отправляй файл.").Body);
        Assert.Equal(SpeechIntent.Task, Route("Угу", true).Intent);
        Assert.Equal(SpeechIntent.Task, Route("Не объясняй, просто делай", true).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route("Открой браузер", true, muted: true).Intent);
        Assert.Equal(LocalCommand.Stop, Route("Стоп", true, muted: true).Control);
        Assert.Equal(SpeechIntent.Ignore, Route("Аэрис, подтверждаю", true, pending: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Аэрис открой браузер и найди", final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Аэрис не открывай браузер", final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Аэрис отправляй", final: false).Intent);
    }

    [Fact]
    public void SwitchPreparationIsReadOnlyAndFollowsTheSameSpeechGates()
    {
        Assert.Equal(SpeechIntent.Prepare, Route("интересно почему", active: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route("интересно почему", final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("выделенный фрагмент", active: true, final: false).Intent);
        const string prefix = "Аэрис, включи";
        Assert.Equal(SpeechIntent.Prepare, Route(prefix, final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Выключи фильтр", active: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Включи ночную палитру", active: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Аэрис, покажи панель оптики", final: false).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route("Выключи фильтр", final: false).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route(prefix, verified: false, final: false).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route(prefix, muted: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Ignore, Route(prefix, pending: true, final: false).Intent);
        Assert.Equal(SpeechIntent.Prepare, Route("Аэрис, не включи фильтр", final: false).Intent);
        Assert.Equal(SpeechIntent.Task, Route(prefix + " фильтр").Intent);
    }

    [Fact]
    public void ProfilesMustBeConsistentAndFinite()
    {
        var a = new float[256]; a[0] = 1;
        var b = new float[256]; b[1] = 1;
        var c = new float[256]; c[1] = float.NaN;
        Assert.Throws<ArgumentException>(() => Speakers.Profile([a, a, b]));
        Assert.Throws<ArgumentException>(() => Speakers.Unit(c));
        var voices = new Dictionary<Guid, Voice> { [Guid.NewGuid()] = new("A", Speakers.Profile([a, a, a]), null) };
        Assert.NotNull(Speakers.Identify(voices, a, true));
        Assert.Null(Speakers.Identify(voices, b, false));
        Assert.Null(Speakers.Identify(voices, c, false));
        var profile = new Voice("B", a, null, b);
        Assert.True(Speakers.RecognizesStop([profile], b, LocalCommand.Stop));
        Assert.False(Speakers.RecognizesStop([profile], b, LocalCommand.End));
        Assert.False(Speakers.RecognizesStop([profile], b, LocalCommand.Grant));
        Assert.Null(Speakers.Identify(new Dictionary<Guid, Voice> { [Guid.NewGuid()] = profile }, b, true));
    }

    [Fact]
    public void ShortTemplateIsBoundToOneProfileAndPurpose()
    {
        var known = new float[Speakers.Dimension];
        known[0] = 1;
        var brief = new float[Speakers.Dimension];
        brief[0] = .42f;
        brief[1] = MathF.Sqrt(1 - brief[0] * brief[0]);
        var other = new float[Speakers.Dimension];
        other[2] = 1;
        var entry = new Voice("Первый", known, null,
            Controls: new() { [LocalCommand.Listen] = new("слушай", brief) },
            Confirmation: new("подтверждаю", brief));
        var second = new Voice("Второй", other, null, Confirmation: new("подтверждаю", brief));
        var list = new Dictionary<Guid, Voice> { [Guid.NewGuid()] = entry };
        Assert.Null(Speakers.Identify(list, brief, false));
        Assert.Null(Speakers.Identify(list, brief, true));
        Assert.True(Speakers.RecognizesPhrase([entry], brief, "Слушай!", LocalCommand.Listen));
        Assert.True(Speakers.RecognizesPhrase([entry], brief, "Подтверждаю.", null));
        Assert.False(Speakers.RecognizesPhrase([entry], brief, "Отправляй", null));
        Assert.False(Speakers.RecognizesPhrase([entry], brief, "Слушай", null));
        Assert.False(Speakers.RecognizesPhrase([entry], brief, "Слушай", LocalCommand.Pause));
        Assert.False(Speakers.RecognizesPhrase([entry], brief, "Подтверждаю", LocalCommand.Listen));
        Assert.False(Speakers.RecognizesPhrase([entry], known, "Подтверждаю", null));
        Assert.False(Speakers.RecognizesPhrase([entry with { Confirmation = null }, second], brief, "Подтверждаю", null));
        var phrases = Speakers.EnrollmentPhrases("Алиса", Commands.Defaults(), new(Standard: "Действуй"));
        Assert.Equal(9, phrases.Length);
        Assert.StartsWith("Алиса,", phrases[0]);
        Assert.Equal("Действуй.", phrases[6]);
    }

    [Fact]
    public void TwoWordCentersResolveToEarlierPoints()
    {
        var memory = new VisualMemory();
        var window = new Surface("canvas", "1");
        memory.Point(new(500, 101, 202, 1, window), new());
        memory.Point(new(950, 202, 303, 1, window), new());
        memory.Point(new(1500, 0, 0, 1), new());
        SpokenWord[] words = [new("это", 400, 650), new("сюда", 800, 1150)];
        const string goal = "Перетащи вот это сюда";
        var gesture = new Pointing(PointerAction.Drag, "это", "сюда");
        var match = gesture.Bind(goal, words, memory, 1);
        Assert.Equal(101, match?.From.Position.X);
        Assert.Equal(303, match?.To?.Position.Y);
        Assert.Null(gesture.Bind(goal, words, memory, 2));
    }
}
