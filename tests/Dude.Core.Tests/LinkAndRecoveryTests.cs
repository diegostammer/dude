using Dude.Core.Connections;
using Dude.Core.Secrets;
using Dude.Core.Settings;
using Dude.Core.Text;

namespace Dude.Core.Tests;

public class LinkAndRecoveryTests
{
    [Fact]
    [Feature("UIUX-0092", "UIUX-0093")]
    public void Links_round_trip_and_can_leave_the_host_out()
    {
        var shop = new DataSource { Name = "Shop & co", Host = "db.internal", Port = 5433, Database = "shop" };
        var link = ObjectLink.For(shop, "table", "sales", "order items");
        var uri = link.ToUri();
        uri.ShouldBe("dude://open?kind=table&source=Shop%20%26%20co&host=db.internal&port=5433&database=shop&schema=sales&name=order%20items");
        ObjectLink.Parse(uri).ShouldBe(link);
        var bare = ObjectLink.Parse(link.ToUri(includeHost: false)).ShouldNotBeNull();
        bare.Host.ShouldBeNull();
        bare.Port.ShouldBeNull();
        bare.Name.ShouldBe("order items");
        ObjectLink.For(shop).Kind.ShouldBe(ObjectLink.DataSourceKind);
        ObjectLink.For(new DataSource { Name = "n", Host = "h" }).ToUri().ShouldBe("dude://open?kind=datasource&source=n&host=h", "a data source without a port leaves it out");
        ObjectLink.Parse("dude://open?kind=datasource&source=x&port=abc&bad&kind=table").ShouldBe(new ObjectLink("table", "x"));
        ObjectLink.Parse(null).ShouldBeNull();
        ObjectLink.Parse("not a link").ShouldBeNull();
        ObjectLink.Parse("https://open?kind=table&source=x").ShouldBeNull();
        ObjectLink.Parse("dude://other?kind=table&source=x").ShouldBeNull();
        ObjectLink.Parse("dude://open?kind=table").ShouldBeNull();
        ObjectLink.Parse("dude://open?source=x").ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => ObjectLink.For(null!));
    }

    [Fact]
    [Feature("UIUX-0093")]
    public void A_link_finds_the_most_similar_local_data_source()
    {
        var link = new ObjectLink("table", "Shop") { Host = "db.internal", Port = 5432, Database = "shop" };
        var sameServer = new DataSource { Name = "Production shop", Host = "DB.internal", Port = 5432, Database = "shop" };
        var sameName = new DataSource { Name = "shop", Host = "localhost" };
        var otherPort = new DataSource { Name = "x", Host = "db.internal", Port = 6000 };
        var unrelated = new DataSource { Name = "crm", Host = "crm" };
        link.Similarity(sameServer).ShouldBe(6);
        link.Similarity(sameName).ShouldBe(1);
        link.Similarity(otherPort).ShouldBe(0);
        link.BestMatch([unrelated, sameName, sameServer]).ShouldBe(sameServer);
        link.BestMatch([unrelated, otherPort]).ShouldBeNull();
        (link with { Port = null }).Similarity(otherPort).ShouldBe(4);
        new ObjectLink("table", "Shop").Similarity(sameServer).ShouldBe(0);
        Should.Throw<ArgumentNullException>(() => link.Similarity(null!));
    }

    [Fact]
    [Feature("UIUX-0126")]
    public void Unsaved_texts_are_kept_and_recovered()
    {
        using var dir = new TempDir();
        var store = new RecoveryStore(dir.Combine("recovery"));
        store.Directory.ShouldBe(dir.Combine("recovery"));
        store.Load().ShouldBeEmpty();
        store.Delete("nothing");
        store.Save(new RecoveredText("file-1", null, "utf-8", "select 1;"));
        store.Save(new RecoveredText("file:2/x", "/tmp/a.sql", "windows-1252", "café"));
        File.WriteAllText(Path.Combine(store.Directory, "broken.json"), "{ not json");
        File.WriteAllText(Path.Combine(store.Directory, "null.json"), "null");
        store.Load().Select(t => t.Id).ShouldBe(["file-1", "file:2/x"]);
        store.Delete("file-1");
        store.Load().Single().Text.ShouldBe("café");
        store.Clear();
        store.Load().ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => store.Save(null!));
    }

    [Fact]
    public void New_settings_have_their_defaults()
    {
        var s = new AppSettings();
        s.Tabs.LabelPattern.ShouldBe("{title}");
        s.Tabs.MiddleClickCloses.ShouldBeTrue();
        s.Tabs.DoubleClick.ShouldBe(TabDoubleClick.Nothing);
        s.Tabs.OpenIn.ShouldBe(TabTarget.CurrentWindow);
        s.Text.RecoverySeconds.ShouldBe(30);
        s.Startup.Tabs.ShouldBe(StartupTabs.LastSession);
        s.Favorites.ShouldBeEmpty();
        new Favorite().Name.ShouldBeEmpty();
        new Favorite().Target.ShouldBeEmpty();
    }

    [Fact]
    [Feature("ADMN-0007")]
    public void A_pin_is_kept_as_a_salted_hash_and_verified()
    {
        var stored = PinLock.Hash("1234");
        stored.ShouldStartWith("pbkdf2-sha256$100000$");
        stored.ShouldNotContain("1234");
        PinLock.Hash("1234").ShouldNotBe(stored, "a new salt each time");
        PinLock.Verify("1234", stored).ShouldBeTrue();
        PinLock.Verify("4321", stored).ShouldBeFalse();
        PinLock.Verify("1234", null).ShouldBeFalse();
        PinLock.Verify("1234", "md5$1$a$b").ShouldBeFalse();
        PinLock.Verify("1234", "pbkdf2-sha256$x$a$b").ShouldBeFalse();
        PinLock.Verify("1234", "pbkdf2-sha256$1$***$b").ShouldBeFalse();
        Should.Throw<ArgumentNullException>(() => PinLock.Hash(null!));
        Should.Throw<ArgumentNullException>(() => PinLock.Verify(null!, stored));
        new SecuritySettings().PinMinLength.ShouldBe(4);
        new SecuritySettings().RequirePin.ShouldBeFalse();
        new SecuritySettings().PinHash.ShouldBeNull();
    }
}
