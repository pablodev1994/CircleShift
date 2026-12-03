using System.Globalization;
using CircleShift.Domain.Availability;

namespace CircleShift.Infrastructure.Seeding;

/// <summary>
/// Weekly availability for a few demo members, chosen so the suggested slots
/// visibly move when Europe changes its clocks and Bogotá and Mexico City do
/// not (see <c>docs/exchanges/scheduling-walkthrough.md</c>). Times are each
/// member's own wall clock in their profile zone.
/// </summary>
public static class DemoAvailability
{
    public static IReadOnlyList<DemoWeek> All { get; } =
    [
        // Laura, America/Bogota (UTC−5 all year): early weekday mornings and Saturday morning.
        new("laura",
        [
            Window(DayOfWeek.Monday, "06:30", "08:30"),
            Window(DayOfWeek.Wednesday, "06:30", "08:30"),
            Window(DayOfWeek.Friday, "06:30", "08:30"),
            Window(DayOfWeek.Saturday, "09:00", "12:00"),
        ]),

        // Tomás, Europe/Madrid (UTC+1 in winter, UTC+2 in summer): lunch breaks and Saturday afternoon.
        new("tomas",
        [
            Window(DayOfWeek.Monday, "13:00", "15:00"),
            Window(DayOfWeek.Wednesday, "13:00", "15:00"),
            Window(DayOfWeek.Friday, "13:00", "15:00"),
            Window(DayOfWeek.Saturday, "15:00", "18:00"),
        ]),

        // Marisol, America/Mexico_City (UTC−6 all year since 2022): weekday evenings.
        new("marisol",
        [
            Window(DayOfWeek.Tuesday, "18:00", "20:00"),
            Window(DayOfWeek.Thursday, "18:00", "20:00"),
        ]),

        // Jonas, Europe/Berlin: one long Sunday window that crosses nobody's clock change at night.
        new("jonas",
        [
            Window(DayOfWeek.Sunday, "10:00", "13:00"),
            Window(DayOfWeek.Sunday, "14:00", "17:00"),
        ]),
    ];

    private static WindowTimes Window(DayOfWeek day, string start, string end) => new(day, Minutes(start), Minutes(end));

    private static int Minutes(string time) =>
        (int.Parse(time[..2], CultureInfo.InvariantCulture) * 60) + int.Parse(time[3..], CultureInfo.InvariantCulture);
}

public sealed record DemoWeek(string Handle, IReadOnlyList<WindowTimes> Windows);
