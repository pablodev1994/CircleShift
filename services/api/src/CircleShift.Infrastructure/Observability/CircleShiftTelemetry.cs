using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CircleShift.Infrastructure.Observability;

/// <summary>
/// The API's own meter and activity source, both named <see cref="Name"/>.
/// Any OpenTelemetry (or <c>dotnet-counters</c>) listener can subscribe;
/// nothing is exported unless one does. Tags carry fixed codes only — never
/// member ids, names or message text.
/// </summary>
public static class CircleShiftTelemetry
{
    public const string Name = "CircleShift";

    /// <summary>Every place a block between two members stops an action, as recorded in the <c>surface</c> tag.</summary>
    public static class Surfaces
    {
        public const string ExchangeAccept = "exchange.accept";
        public const string ExchangeSlots = "exchange.slots";
        public const string SessionBook = "session.book";
        public const string ConversationOpen = "conversation.open";
        public const string ConversationSend = "conversation.send";

        public static readonly IReadOnlyList<string> All = [ExchangeAccept, ExchangeSlots, SessionBook, ConversationOpen, ConversationSend];
    }

    public static readonly ActivitySource Activities = new(Name);

    private static readonly Meter Meter = new(Name);

    /// <summary>Actions refused because one member blocked the other, by <c>surface</c>.</summary>
    public static readonly Counter<long> BlockRefusals = Meter.CreateCounter<long>(
        "circleshift.block.refusals",
        unit: "{refusal}",
        description: "Actions between two members refused because of a block.");

    /// <summary>Messages stored for the first time (replays of a delivery id are not counted).</summary>
    public static readonly Counter<long> MessagesStored = Meter.CreateCounter<long>(
        "circleshift.messages.stored",
        unit: "{message}",
        description: "Conversation messages stored for the first time.");

    /// <summary>Message sends refused, by error <c>code</c>.</summary>
    public static readonly Counter<long> MessagesRefused = Meter.CreateCounter<long>(
        "circleshift.messages.refused",
        unit: "{message}",
        description: "Conversation message sends refused, by error code.");

    public static void BlockRefused(string surface) =>
        BlockRefusals.Add(1, new KeyValuePair<string, object?>("surface", surface));
}
