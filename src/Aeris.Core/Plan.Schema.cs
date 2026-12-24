using System.Text.Json;

namespace Aeris.Core;

public sealed partial record Plan
{
    // One description for both the decoder and the optional fields accepted
    // by the executor. A schema never contains screen content or program names.
    readonly record struct Argument(string Name, string Type, bool Optional = true);
    static readonly Dictionary<ActionKind, Argument[]> arguments = new()
    {
        [ActionKind.Annotate] = [new("x", "integer"), new("y", "integer"), new("dx", "integer"), new("dy", "integer"),
            new("size", "integer"), new("scale", "integer"), new("width", "integer"), new("opacity", "integer"),
            new("color", "string"), new("bold", "boolean"), new("align", "string"), new("shape", "string"), new("caption", "string")],
        [ActionKind.Read] = [new("subject", "string"), new("content", "string"), new("launch", "string"), new("newWindow", "boolean"), new("observation", "string")],
        [ActionKind.Document] = [new("reference", "string"), new("amount", "integer")],
        [ActionKind.Source] = [new("ids", "array", false)],
        [ActionKind.Click] = [new("independent", "boolean", false)],
        [ActionKind.Stroke] = [new("motion", "string", false), new("coordinates", "string", false)],
        [ActionKind.Attachment] = [new("fileName", "string", false)],
        [ActionKind.Window] = [new("pixels", "integer"), new("reference", "string"), new("percent", "integer")],
        [ActionKind.Scroll] = [new("reference", "string")],
        [ActionKind.Find] = [new("reference", "string")],
        [ActionKind.Gesture] = [new("reference", "string")],
        [ActionKind.Range] = [new("amount", "integer"), new("reference", "string")],
        [ActionKind.Control] = [new("amount", "number")],
        [ActionKind.Device] = [new("amount", "integer")],
        [ActionKind.Files] = [new("extension", "string"), new("reference", "string"), new("destination", "string")]
    };

    static bool CanComplete(ActionKind action) => action is not (ActionKind.Look or ActionKind.Note or ActionKind.Ask or
        ActionKind.Answer or ActionKind.Aside or ActionKind.Redisplay or ActionKind.Annotate or ActionKind.Layout or ActionKind.Windows or ActionKind.Programs or
        ActionKind.Sources or ActionKind.Source or ActionKind.Calculate);

    static readonly HashSet<string> allFlatExtras = arguments.Values
        .SelectMany(list => list.Select(a => a.Name))
        .Append("order")
        .Append("newWindow")
        .ToHashSet(StringComparer.Ordinal);

    static JsonElement CheckFields(JsonElement item, ActionKind action, bool constrained, bool compact = false, bool unrestricted = false)
    {
        var extra = arguments.GetValueOrDefault(action, []);
        HashSet<string>? dropped = null;
        foreach (var field in item.EnumerateObject())
        {
            if (field.Name is "action" or "target" or "value" or "expect" or "risk" or "confirm"
                or "reversible" or "others" or "reason" or "complete" ||
                field.Name == "order" && action is ActionKind.Select or ActionKind.Click)
            {
                if (field.Value.ValueKind == JsonValueKind.Null)
                {
                    if (unrestricted && field.Name is "target" or "value" or "expect" or "reason" or "complete" or "order")
                    {
                        (dropped ??= new(StringComparer.Ordinal)).Add(field.Name);
                        continue;
                    }
                    throw new JsonException($"null-core:{field.Name}");
                }
                continue;
            }
            bool emptyString = compact && field.Value.ValueKind == JsonValueKind.String &&
                string.IsNullOrWhiteSpace(field.Value.GetString());
            var argument = extra.FirstOrDefault(a => a.Name == field.Name);
            if (argument == default)
            {
                if (unrestricted || constrained && compact && (field.Value.ValueKind == JsonValueKind.Null || emptyString) &&
                    allFlatExtras.Contains(field.Name))
                {
                    (dropped ??= new(StringComparer.Ordinal)).Add(field.Name);
                    continue;
                }
                throw new JsonException($"unexpected-field:{field.Name}");
            }
            if (field.Value.ValueKind != JsonValueKind.Null && !emptyString) continue;
            // Strict providers require every key. Only nullable arguments
            // of this particular action (or flat compact schema extras) can stand for an absent argument.
            if (!unrestricted && (!constrained || !argument.Optional && !compact)) throw new JsonException($"missing-field:{field.Name}");
            (dropped ??= new(StringComparer.Ordinal)).Add(field.Name);
        }
        if (dropped == null) return item;
        return JsonSerializer.SerializeToElement(item.EnumerateObject()
            .Where(p => !dropped.Contains(p.Name)).ToDictionary(p => p.Name, p => p.Value));
    }

    // Group actions that have identical fields so shared instructions are sent once.
    readonly record struct Shape(Type? Target, Type? Value, bool Expect, bool Complete, Argument[] Extra)
    {
        public bool Compare { get; init; }
        public string[]? Identifiers { get; init; }
    }

    static Shape FieldsFor(ActionKind action) => new(
        action switch
        {
            ActionKind.Annotate => typeof(AnnotationTarget),
            ActionKind.Range => typeof(TextPart),
            ActionKind.Status => typeof(SystemMetric),
            ActionKind.Scroll => typeof(ScrollDirection),
            _ => Targetless(action) ? null : typeof(string)
        },
        action switch
        {
            ActionKind.Annotate => typeof(AnnotationAction),
            ActionKind.Calculate => typeof(Calculation),
            ActionKind.Window => typeof(Placement),
            ActionKind.Control => typeof(WidgetAction),
            ActionKind.Device => typeof(DeviceAction),
            ActionKind.Gesture => typeof(PointerAction),
            ActionKind.Mouse => typeof(MouseOperation),
            ActionKind.Watch => typeof(WatchedState),
            ActionKind.Clipboard => typeof(ClipboardOperation),
            ActionKind.Files => typeof(FileChoice),
            ActionKind.Range => typeof(TextPosition),
            _ => RequiresValue(action) || action is ActionKind.Status or ActionKind.Recall or ActionKind.Document or ActionKind.Look ? typeof(string) : null
        },
        SupportsExpectation(action, "target"), CanComplete(action), arguments.GetValueOrDefault(action, []));

    static object Closed(Dictionary<string, object> properties) => new
    {
        type = "object", properties, additionalProperties = false, required = properties.Keys
    };

    static object AllowedNames(IEnumerable<string> names) => new
    {
        type = "string", @enum = names.Select(JsonNamingPolicy.CamelCase.ConvertName)
    };

    static object Field(Type type) => type.IsEnum ? AllowedNames(Enum.GetNames(type)) : new { type = "string" };

    // Short wire spelling for the three independent consequence flags.
    static readonly string[] effects = ["local", "external", "permanent", "permanentExternal",
        "reviewLocal", "reviewExternal", "reviewPermanent", "reviewPermanentExternal"];

    static JsonElement ExpandEffect(JsonElement item)
    {
        if (!item.TryGetProperty("effect", out var value)) return item;
        int n = Array.IndexOf(effects, value.GetString());
        if (n < 0) throw new JsonException($"bad-effect:{value.GetString()}");
        var fields = item.EnumerateObject().Where(p => p.Name != "effect").ToDictionary(p => p.Name, p => p.Value);
        fields.Add("confirm", JsonSerializer.SerializeToElement((n & 4) != 0));
        fields.Add("reversible", JsonSerializer.SerializeToElement((n & 2) == 0));
        fields.Add("others", JsonSerializer.SerializeToElement((n & 1) != 0));
        return JsonSerializer.SerializeToElement(fields);
    }

    static object Alternative(IGrouping<Shape, ActionKind> group, bool compact)
    {
        var shape = group.Key;
        var properties = new Dictionary<string, object> { ["action"] = AllowedNames(group.Select(a => a.ToString())) };
        if (group.Contains(ActionKind.Stroke))
        {
            properties["motion"] = Field(typeof(StrokeMotion));
            properties["coordinates"] = Field(typeof(PathCoordinates));
        }
        if (shape.Compare) properties["order"] = Field(typeof(ChoiceOrder));
        if (shape.Identifiers != null && shape.Target != null) properties["target"] = new { type = "string", @enum = shape.Identifiers };
        else if (shape.Target != null) properties["target"] = Field(shape.Target);
        // A second window can only be referenced after a layout was observed.
        bool singleWindow = shape.Value == typeof(Placement) && shape.Identifiers is ["active"];
        if (singleWindow)
            properties["value"] = AllowedNames(Enum.GetValues<Placement>()
                .Where(kind => new WindowChange(kind).Valid).Select(kind => kind.ToString()));
        else if (shape.Value != null) properties["value"] = Field(shape.Value);
        if (shape.Expect) properties["expect"] = Field(typeof(string));
        if (shape.Complete) properties["complete"] = new { type = "boolean" };
        foreach (var field in shape.Extra)
        {
            if (singleWindow && field.Name is "reference" or "percent") continue;
            if (field.Name is "motion" or "coordinates") continue;
            if (field.Name == "observation")
            {
                properties[field.Name] = Field(typeof(PlanEvidence));
                continue;
            }
            if (field.Name == "ids")
            {
                object items = shape.Identifiers == null ? Field(typeof(string)) :
                    new { type = "string", @enum = shape.Identifiers };
                properties["ids"] = new { type = "array", items, minItems = 2 };
                continue;
            }
            properties[field.Name] = field.Optional ? new { type = new[] { field.Type, "null" } } : new { type = field.Type };
        }
        properties["risk"] = Field(typeof(Risk));
        if (compact) properties["effect"] = new { type = "string", @enum = effects };
        else
        {
            properties["confirm"] = new { type = "boolean" };
            properties["reversible"] = new { type = "boolean" };
            properties["others"] = new { type = "boolean" };
        }
        properties["reason"] = Field(typeof(string));
        return Closed(properties);
    }

    static object FlatCompactCore(ActionKind[] actions, bool includeCompare)
    {
        var properties = new Dictionary<string, object>
        {
            ["action"] = AllowedNames(actions.Select(a => a.ToString())),
            ["target"] = Field(typeof(string)),
            ["value"] = Field(typeof(string)),
            ["expect"] = Field(typeof(string)),
            ["complete"] = new { type = "boolean" },
            ["risk"] = Field(typeof(Risk)),
            ["effect"] = new { type = "string", @enum = effects },
            ["reason"] = Field(typeof(string))
        };
        if (includeCompare) properties["order"] = new { type = new[] { "string", "null" } };
        return Closed(properties);
    }

    static object FlatCompactStroke() => Closed(new()
    {
        ["action"] = AllowedNames(["Stroke"]),
        ["target"] = Field(typeof(string)),
        ["value"] = Field(typeof(string)),
        ["motion"] = Field(typeof(StrokeMotion)),
        ["coordinates"] = Field(typeof(PathCoordinates)),
        ["expect"] = Field(typeof(string)),
        ["complete"] = new { type = "boolean" },
        ["risk"] = Field(typeof(Risk)),
        ["effect"] = new { type = "string", @enum = effects },
        ["reason"] = Field(typeof(string))
    });

    static bool HasExtraFields(ActionKind action) =>
        action is ActionKind.Stroke or ActionKind.Scroll or ActionKind.Find or ActionKind.Window or ActionKind.Range
            or ActionKind.Gesture or ActionKind.Document or ActionKind.Files or ActionKind.Control
            or ActionKind.Device or ActionKind.Attachment or ActionKind.Annotate;

    static object FlatCompactExtra(ActionKind[] actions)
    {
        var properties = new Dictionary<string, object>
        {
            ["action"] = AllowedNames(actions.Select(a => a.ToString())),
            ["target"] = Field(typeof(string)),
            ["value"] = Field(typeof(string)),
            ["expect"] = Field(typeof(string)),
            ["complete"] = new { type = "boolean" },
            ["risk"] = Field(typeof(Risk)),
            ["effect"] = new { type = "string", @enum = effects },
            ["reason"] = Field(typeof(string))
        };
        var set = actions.ToHashSet();
        void Nullable(string name, string type) => properties.TryAdd(name, new { type = new[] { type, "null" } });
        if (set.Overlaps([ActionKind.Scroll, ActionKind.Find, ActionKind.Window, ActionKind.Range, ActionKind.Gesture, ActionKind.Document, ActionKind.Files]))
            Nullable("reference", "string");
        if (set.Overlaps([ActionKind.Control, ActionKind.Device, ActionKind.Range, ActionKind.Document]))
            Nullable("amount", "number");
        if (set.Contains(ActionKind.Window))
        {
            Nullable("pixels", "integer");
            Nullable("percent", "integer");
        }
        if (set.Contains(ActionKind.Attachment)) Nullable("fileName", "string");
        if (set.Contains(ActionKind.Files))
        {
            Nullable("extension", "string");
            Nullable("destination", "string");
        }
        return Closed(properties);
    }

    public static JsonElement ResponseSchema(IReadOnlyList<PlanTool> tools, bool bounded = false, bool compact = false)
    {
        var actions = tools.Select(t => t.Action).Distinct().ToArray();
        if (actions.Length == 0 || actions.Any(a => !Enum.IsDefined(a))) throw new ArgumentException(nameof(tools));
        object items;
        if (compact && actions.Length > 1 && !actions.Contains(ActionKind.Read) && !actions.Contains(ActionKind.Source))
        {
            // Keep common UI/control/navigation actions in a lean 8-field object and give Stroke its own
            // lean 10-field object with enum motion/coordinates so drawing never carries unrelated fields.
            var core = actions.Where(a => !HasExtraFields(a)).ToArray();
            bool hasStroke = actions.Contains(ActionKind.Stroke);
            var extra = actions.Where(a => HasExtraFields(a) && a is not (ActionKind.Annotate or ActionKind.Stroke)).ToArray();
            bool hasAnnotate = actions.Contains(ActionKind.Annotate);
            bool hasCompare = tools.Any(t => t.Action is ActionKind.Click or ActionKind.Select && t.Comparison != null);
            var branches = new List<object>();
            if (core.Length > 0) branches.Add(FlatCompactCore(core, hasCompare));
            if (hasStroke) branches.Add(FlatCompactStroke());
            if (extra.Length > 0) branches.Add(FlatCompactExtra(extra));
            if (hasAnnotate)
            {
                var ann = new Dictionary<string, object>
                {
                    ["action"] = AllowedNames(["Annotate"]),
                    ["target"] = Field(typeof(AnnotationTarget)),
                    ["value"] = Field(typeof(AnnotationAction)),
                    ["risk"] = Field(typeof(Risk)),
                    ["effect"] = new { type = "string", @enum = effects },
                    ["reason"] = Field(typeof(string))
                };
                foreach (var field in arguments[ActionKind.Annotate])
                    ann[field.Name] = new { type = new[] { field.Type, "null" } };
                branches.Add(Closed(ann));
            }
            items = branches.Count == 1 ? branches[0] : new { anyOf = branches };
        }
        else
        {
            var variants = actions.GroupBy(action => FieldsFor(action) with
            {
                Identifiers = tools.First(t => t.Action == action).Identifiers,
                Compare = action is ActionKind.Click or ActionKind.Select &&
                    tools.Any(t => t.Action == action && t.Comparison != null)
            }).Select(group => Alternative(group, compact)).ToArray();
            items = variants.Length == 1 ? variants[0] : new { anyOf = variants };
        }
        int limit = actions.Contains(ActionKind.Read) || tools.Contains(PlanTool.SelectedWindow) ? 1 : 4;
        return JsonSerializer.SerializeToElement(Closed(new()
        {
            ["steps"] = bounded ? new { type = "array", items, minItems = 1, maxItems = limit }
                : new { type = "array", items, minItems = 1 }
        }));
    }
}
