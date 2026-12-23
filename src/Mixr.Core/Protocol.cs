using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mixr.Core.Routing;

namespace Mixr.Core;

/// <summary>A message from the UI.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(Ready), "ready")]
[JsonDerivedType(typeof(FollowWindows), "followWindows")]
[JsonDerivedType(typeof(SetAutostart), "setAutostart")]
[JsonDerivedType(typeof(Edit.PutRoute), "putRoute")]
[JsonDerivedType(typeof(Edit.DeleteRoute), "deleteRoute")]
[JsonDerivedType(typeof(Edit.MoveRoute), "moveRoute")]
[JsonDerivedType(typeof(Edit.SetPaused), "setPaused")]
[JsonDerivedType(typeof(Edit.RenameDevice), "renameDevice")]
[JsonDerivedType(typeof(Edit.SetQuietDevice), "setQuietDevice")]
[JsonDerivedType(typeof(Edit.Undo), "undo")]
public abstract record UiMessage
{
    /// <summary>Counts the window's messages. The tray leaves it at zero.</summary>
    public int Seq { get; init; }

    /// <summary>Asks for a first state message.</summary>
    public sealed record Ready : UiMessage;

    /// <summary>Clears the output chosen for an app in Windows settings, so it follows the default again.</summary>
    public sealed record FollowWindows(string App) : UiMessage;

    public sealed record SetAutostart(bool On) : UiMessage;
}

/// <summary>Everything the UI draws. Always sent whole, so a missed message is repaired by the next.</summary>
/// <param name="Seq">The last window message this state includes. The window skips states older than its own edits.</param>
public sealed record StateMessage(Config Config, World World, Plan Plan, bool CanUndo, bool Autostart, int Seq, string Type = "state");

/// <summary>Loudness by source key and by output key, 0 to 1.</summary>
public sealed record MetersMessage(ImmutableDictionary<string, float> Sources, ImmutableDictionary<string, float> Outputs, string Type = "meters");

public static class Wire
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
        AllowOutOfOrderMetadataProperties = true,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    /// <summary>Reads a UI message. Throws <see cref="JsonException"/> when it is malformed.</summary>
    public static UiMessage Read(string json) =>
        JsonSerializer.Deserialize<UiMessage>(json, Options) ?? throw new JsonException("Empty message.");
}
