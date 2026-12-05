using Dude.Core.Settings;

namespace Dude.Core.Tests;

public class RecentModelTests
{
    [Fact]
    [Feature("UIUX-0084")]
    public void Recent_models_keep_the_newest_first_with_their_database()
    {
        var list = new List<RecentModel>();
        var start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var first = RecentModel.Remember(list, "a.dudemodel", start, "Shop");
        first.Path.ShouldBe(Path.GetFullPath("a.dudemodel"));
        RecentModel.Remember(list, "b.dudemodel", start.AddHours(1));
        var again = RecentModel.Remember(list, Path.GetFullPath("a.dudemodel"), start.AddHours(2));
        again.ShouldBeSameAs(first);
        (again.Opened, again.DataSource).ShouldBe((start.AddHours(2), "Shop"), "opening it again keeps its database");
        RecentModel.Remember(list, "a.dudemodel", start.AddHours(3), "Other").DataSource.ShouldBe("Other");
        list.Select(m => Path.GetFileName(m.Path)).ShouldBe(["a.dudemodel", "b.dudemodel"]);
        list[1].DataSource.ShouldBeNull();

        for (var i = 0; i < RecentModel.Limit + 3; i++)
        {
            RecentModel.Remember(list, $"m{i}.dudemodel", start.AddDays(1).AddMinutes(i));
        }

        list.Count.ShouldBe(RecentModel.Limit);
        Path.GetFileName(list[0].Path).ShouldBe($"m{RecentModel.Limit + 2}.dudemodel");
        Should.Throw<ArgumentNullException>(() => RecentModel.Remember(null!, "x", start));
        new AppSettings().RecentModels.ShouldBeEmpty();
    }
}
