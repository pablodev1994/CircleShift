using System.Globalization;
using System.Reflection;
using CircleShift.Api.Realtime;
using CircleShift.Infrastructure.Messaging;

namespace CircleShift.Tests.Docs;

/// <summary>Keeps docs/realtime/delivery-guarantees.md equal to the hub and the messaging settings.</summary>
public sealed class RealtimeDocTests
{
    private const string Doc = "docs/realtime/delivery-guarantees.md";

    private static List<string> FirstCells(string table) =>
        [.. DocTables.Rows(Doc, table).Select(row => row.Split(" | ")[0])];

    [Fact]
    public void Hub_method_table_lists_exactly_the_hub_methods_with_their_arguments()
    {
        var methods = typeof(ConversationHub)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .ToDictionary(method => method.Name, method => string.Join(", ", method.GetParameters().Select(parameter => parameter.Name)));

        var rows = DocTables.Rows(Doc, "hub-methods").Select(row => row.Split(" | ")).ToList();

        Assert.Equal(methods.Keys.Order(), rows.Select(cells => cells[0]).Order());
        Assert.All(rows, cells => Assert.Equal(methods[cells[0]], cells[1]));
    }

    [Fact]
    public void Hub_event_table_lists_exactly_the_client_events()
    {
        var events = typeof(IConversationClient).GetMethods().Select(method => method.Name).Order();

        Assert.Equal(events, FirstCells("hub-events").Order());
    }

    [Fact]
    public void Settings_table_matches_the_messaging_option_defaults()
    {
        var defaults = new MessagingOptions();
        var expected = typeof(MessagingOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => $"{property.Name} | {Convert.ToString(property.GetValue(defaults), CultureInfo.InvariantCulture)}")
            .Order()
            .ToList();

        var documented = DocTables.Rows(Doc, "messaging-settings")
            .Select(row => string.Join(" | ", row.Split(" | ").Take(2)))
            .Order()
            .ToList();

        Assert.Equal(expected, documented);
    }
}
