using IndustrialSimLib;
using Xunit;

namespace IndustrialSim.Tests;

public sealed class AlarmBookTests
{
    private static AlarmBook Book() => new([new("Low", 300, "low"), new("High", 900, "high")]);

    private static IReadOnlySet<string> Active(params string[] names) => names.ToHashSet();

    [Fact]
    public void AnAlarmStaysOpenUntilItIsClearedAndAcknowledged()
    {
        AlarmBook book = Book();
        book.Update(Active("Low", "High"), 1);
        Assert.Equal(["High", "Low"], book.Open().Select(s => s.Alarm.Name));

        Assert.True(book.Acknowledge("High", "test"));
        Assert.False(book.Acknowledge("High", "test"));
        book.Update(Active(), 2);
        AlarmState gone = Assert.Single(book.Open()); // Low went away unacknowledged
        Assert.Equal(("Low", false, false), (gone.Alarm.Name, gone.Active, gone.Acknowledged));

        Assert.True(book.Acknowledge("Low", "test"));
        Assert.Empty(book.Open());
        Assert.False(book.Acknowledge("Unknown", "test"));
    }

    [Fact]
    public void ANewOccurrenceMustBeAcknowledgedAgain()
    {
        AlarmBook book = Book();
        book.Update(Active("Low"), 1);
        book.Acknowledge("Low", "test");
        book.Update(Active(), 2);
        book.Update(Active("Low"), 3);
        Assert.False(book.Find("Low")!.Acknowledged);
        Assert.Equal(["raised", "acknowledged (test)", "cleared", "raised"], book.Journal().Reverse().Select(e => e.What));
    }

    [Fact]
    public void TheJournalKeepsTheLastEntries()
    {
        AlarmBook book = Book();
        for (int i = 0; i < 500; i++) book.Update(i % 2 == 0 ? Active("Low") : Active(), i);
        Assert.Equal(200, book.Journal().Count);
        Assert.Equal(499, book.Journal()[0].Time);
    }
}
