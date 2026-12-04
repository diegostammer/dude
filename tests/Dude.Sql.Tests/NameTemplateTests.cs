using Dude.Sql.Formatting;

namespace Dude.Sql.Tests;

public class NameTemplateTests
{
    [Fact]
    [Feature("EDIT-0042")]
    public void Generated_names_follow_the_templates()
    {
        NameTemplates.Expand("ix_{table}_{columns}", "orders", ["customer_id", "created at"]).ShouldBe("ix_orders_customer_id_created_at");
        NameTemplates.Expand("FK_{Schema}_{table}_{referenced}", "orders", [], "customers", "sales").ShouldBe("FK_sales_orders_customers");
        NameTemplates.Expand("pk_{table}_{referenced}", "t", []).ShouldBe("pk_t");
        NameTemplates.Expand("{table}", new string('x', 80), []).Length.ShouldBe(63);
        Should.Throw<ArgumentNullException>(() => NameTemplates.Expand(null!, "t", []));
        Should.Throw<ArgumentNullException>(() => NameTemplates.Expand("x", "t", null!));
    }
}
