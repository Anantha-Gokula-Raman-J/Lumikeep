using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lumikeep.Core.Engine;

namespace Lumikeep.Core.Commands;

public sealed class ValidationException(string message) : Exception(message);

/// <summary>A typed tool parameter. Validates and coerces raw JSON values and emits JSON schema.</summary>
public abstract record Param(string Name, string Description, bool Required = false)
{
    public abstract object? Validate(JsonNode? value);
    public abstract object? Default { get; }
    public abstract JsonObject ToJsonSchema();

    protected ValidationException Fail(string why) => new($"Parameter '{Name}' {why}.");

    protected static string? AsString(JsonNode? v) => v switch
    {
        JsonValue jv when jv.TryGetValue<string>(out var s) => s,
        JsonValue jv => jv.ToJsonString(),
        _ => null,
    };
}

public sealed record NumberParam(string Name, string Description, double Min, double Max, double? DefaultValue = null, bool Integer = false, bool Required = false)
    : Param(Name, Description, Required)
{
    public override object? Default => DefaultValue;

    public override object? Validate(JsonNode? value)
    {
        double d;
        // Read the JSON number text: GetValue<double>() throws for in-memory ints (the app's "Rotate left" button passes -90).
        if (value is JsonValue jv && jv.GetValueKind() == JsonValueKind.Number) d = double.Parse(jv.ToJsonString(), CultureInfo.InvariantCulture);
        else if (AsString(value) is { } s && double.TryParse(s.Trim().TrimEnd('%', '°'), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) d = parsed;
        else throw Fail("must be a number");
        if (double.IsNaN(d) || double.IsInfinity(d)) throw Fail("must be a finite number");
        if (Integer && Math.Abs(d - Math.Round(d)) > 1e-9) throw Fail("must be a whole number");
        if (d < Min - 1e-9 || d > Max + 1e-9) throw Fail($"must be between {Min.ToString(CultureInfo.InvariantCulture)} and {Max.ToString(CultureInfo.InvariantCulture)} (got {d.ToString(CultureInfo.InvariantCulture)})");
        return d;
    }

    public override JsonObject ToJsonSchema()
    {
        var o = new JsonObject { ["type"] = Integer ? "integer" : "number", ["description"] = Description, ["minimum"] = Min, ["maximum"] = Max };
        if (DefaultValue is { } dv) o["default"] = dv;
        return o;
    }
}

public sealed record EnumParam(string Name, string Description, string[] Values, string? DefaultValue = null, bool Required = false)
    : Param(Name, Description, Required)
{
    public override object? Default => DefaultValue;

    public override object? Validate(JsonNode? value)
    {
        var s = AsString(value)?.Trim().ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        if (s is null || !Values.Contains(s)) throw Fail($"must be one of: {string.Join(", ", Values)}");
        return s;
    }

    public override JsonObject ToJsonSchema()
    {
        var o = new JsonObject { ["type"] = "string", ["description"] = Description, ["enum"] = new JsonArray(Values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) };
        if (DefaultValue is not null) o["default"] = DefaultValue;
        return o;
    }
}

public sealed record StringParam(string Name, string Description, int MaxLength = 200, string? DefaultValue = null, bool Required = false, bool IsColor = false)
    : Param(Name, Description, Required)
{
    public override object? Default => DefaultValue;

    public override object? Validate(JsonNode? value)
    {
        var s = AsString(value);
        if (s is null) throw Fail("must be a string");
        s = s.Trim();
        if (s.Length == 0) throw Fail("must not be empty");
        if (s.Length > MaxLength) throw Fail($"must be at most {MaxLength} characters");
        if (IsColor && !Rgba.TryParse(s, out _)) throw Fail("must be a colour like #RRGGBB or a basic colour name");
        return s;
    }

    public override JsonObject ToJsonSchema()
    {
        var o = new JsonObject { ["type"] = "string", ["description"] = Description, ["maxLength"] = MaxLength };
        if (DefaultValue is not null) o["default"] = DefaultValue;
        return o;
    }
}

public sealed record BoolParam(string Name, string Description, bool? DefaultValue = null, bool Required = false)
    : Param(Name, Description, Required)
{
    public override object? Default => DefaultValue;

    public override object? Validate(JsonNode? value)
    {
        if (value is JsonValue jv && jv.GetValueKind() is JsonValueKind.True or JsonValueKind.False) return jv.GetValue<bool>();
        return AsString(value)?.Trim().ToLowerInvariant() switch
        {
            "true" or "yes" or "1" or "on" => true,
            "false" or "no" or "0" or "off" => false,
            _ => throw Fail("must be true or false"),
        };
    }

    public override JsonObject ToJsonSchema()
    {
        var o = new JsonObject { ["type"] = "boolean", ["description"] = Description };
        if (DefaultValue is { } dv) o["default"] = dv;
        return o;
    }
}

/// <summary>A pixel target: a layer id or one of the allowed region keywords (active, subject, background).</summary>
public sealed record TargetParam(string Name, string Description, string[] Keywords, string? DefaultValue = "active", bool Required = false)
    : Param(Name, Description, Required)
{
    public override object? Default => DefaultValue;

    public override object? Validate(JsonNode? value)
    {
        var s = AsString(value)?.Trim();
        if (string.IsNullOrEmpty(s)) throw Fail("must be a layer id or one of: " + string.Join(", ", Keywords));
        var lower = s.ToLowerInvariant();
        if (lower is "foreground" or "person" or "main_subject") lower = "subject";
        if (lower is "bg") lower = "background";
        if (lower is "image" or "photo" or "current" or "selected" or "all") lower = "active";
        return Keywords.Contains(lower) ? lower : s; // layer id existence is checked by the registry
    }

    public override JsonObject ToJsonSchema() => new()
    {
        ["type"] = "string",
        ["description"] = $"{Description} Use a layer id from the document context, or one of: {string.Join(", ", Keywords)}.",
        ["default"] = DefaultValue,
    };
}

/// <summary>A command the editor can run, shared by the AI, the manual UI and the offline planner.</summary>
public sealed record ToolDefinition(
    string Name,
    string Description,
    Param[] Params,
    bool Destructive = false,
    bool MutatesDocument = true,
    bool RequiresDocument = true)
{
    public JsonObject ToOpenAiTool()
    {
        var props = new JsonObject();
        var required = new JsonArray();
        foreach (var p in Params)
        {
            props[p.Name] = p.ToJsonSchema();
            if (p.Required) required.Add(p.Name);
        }
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject
            {
                ["name"] = Name,
                ["description"] = Description + (Destructive ? " (Destructive: the user is asked to confirm.)" : ""),
                ["parameters"] = new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = props,
                    ["required"] = required,
                    ["additionalProperties"] = false,
                },
            },
        };
    }
}
