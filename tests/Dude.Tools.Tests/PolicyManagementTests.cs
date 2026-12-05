using Dude.Tools.SqlServer;

namespace Dude.Tools.Tests;

/// <summary>Policy-Based Management as DUDE writes and reads it: expression XML, T-SQL predicates, evaluations and fixes.</summary>
public sealed class PolicyManagementTests
{
    private static PolicyFacet Database => PolicyManagement.Facet("database")!;

    private static PolicyFacet Login => PolicyManagement.Facet("Login")!;

    [Fact]
    public void Conditions_round_trip_through_the_expression_xml()
    {
        PolicyCondition condition = new PolicyJunction("AND",
            new PolicyComparison("AutoClose", "EQ", "False"),
            new PolicyJunction("OR", new PolicyComparison("RecoveryModel", "EQ", "FULL"), new PolicyComparison("CompatibilityLevel", "GE", "140")));
        var xml = PolicyManagement.Expression(Database, condition);
        xml.ShouldStartWith("<Operator><TypeClass>Bool</TypeClass><OpType>AND</OpType><Count>2</Count><Operator>");
        xml.ShouldContain("<Attribute><TypeClass>Bool</TypeClass><Name>AutoClose</Name></Attribute><Function><TypeClass>Bool</TypeClass><FunctionType>False</FunctionType><ReturnType>Bool</ReturnType><Count>0</Count></Function>");
        xml.ShouldContain("<Constant><TypeClass>String</TypeClass><ObjType>System.String</ObjType><Value>FULL</Value></Constant>");
        xml.ShouldContain("<Constant><TypeClass>Numeric</TypeClass><ObjType>System.Double</ObjType><Value>140</Value></Constant>");
        PolicyManagement.Parse(xml).ShouldBe(condition);
        PolicyManagement.Expression(Database, new PolicyComparison("Unknown", "EQ", "x")).ShouldContain("<TypeClass>String</TypeClass><Name>Unknown</Name>");
        PolicyManagement.Expression(Database, new PolicyComparison("AutoShrink", "EQ", "on")).ShouldContain("<FunctionType>True</FunctionType>");
        Should.Throw<ArgumentNullException>(() => PolicyManagement.Expression(null!, condition));

        // What the server keeps for its own conditions: groups, and the shapes DUDE does not read.
        PolicyManagement.Parse("<Group><TypeClass>Bool</TypeClass><Count>1</Count>" + PolicyManagement.Expression(Database, new PolicyComparison("Trustworthy", "EQ", "1")) + "</Group>")
            .ShouldBe(new PolicyComparison("Trustworthy", "EQ", "True"));
        PolicyManagement.Parse("<Group><Count>2</Count><Operator/><Operator/></Group>").ShouldBeNull();
        PolicyManagement.Parse("<Attribute><Name>x</Name></Attribute>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>EQ</OpType><Attribute><Name>x</Name></Attribute></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><TypeClass>Bool</TypeClass><Count>2</Count><Attribute/><Constant/></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>AND</OpType><Operator/><Operator/></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>OR</OpType>" + PolicyManagement.Expression(Database, new PolicyComparison("AutoClose", "EQ", "0")) + "<Operator/></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>EQ</OpType><Attribute><Name>x</Name></Attribute><Function><FunctionType>DateAdd</FunctionType></Function></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>IN</OpType><Attribute><Name>x</Name></Attribute><Constant><Value>1</Value></Constant></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>EQ</OpType><Constant><Value>1</Value></Constant><Constant><Value>1</Value></Constant></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>EQ</OpType><Attribute><Name>x</Name></Attribute><Attribute><Name>y</Name></Attribute></Operator>").ShouldBeNull();
        PolicyManagement.Parse("<Operator><OpType>EQ</OpType><Attribute><Name>x</Name></Attribute><Group/></Operator>").ShouldBeNull();
        PolicyManagement.Parse("not xml").ShouldBeNull();
    }

    [Fact]
    public void Conditions_become_predicates_evaluations_and_fixes()
    {
        var condition = new PolicyJunction("AND", new PolicyComparison("AutoClose", "EQ", "false"), new PolicyComparison("PageVerify", "EQ", "checksum"));
        PolicyManagement.Predicate(Database, condition).ShouldBe("((d.is_auto_close_on = 0) AND (d.page_verify_option_desc = N'checksum'))");
        PolicyManagement.Predicate(Database, new PolicyComparison("CompatibilityLevel", "GE", "140.5")).ShouldBe("(d.compatibility_level >= 140.5)");
        PolicyManagement.Predicate(Database, new PolicyComparison("CompatibilityLevel", "LT", "high")).ShouldBe("(d.compatibility_level < NULL)");
        PolicyManagement.Predicate(Database, new PolicyComparison("Owner", "LIKE", "sa%")).ShouldBe("(SUSER_SNAME(d.owner_sid) LIKE N'sa%')");
        PolicyManagement.Predicate(Database, new PolicyComparison("AutoClose", "NE", "true")).ShouldBe("(d.is_auto_close_on <> 1)");
        PolicyManagement.Predicate(Database, new PolicyComparison("Nope", "EQ", "1")).ShouldBeNull();
        PolicyManagement.Predicate(Database, new PolicyJunction("OR", new PolicyComparison("Nope", "EQ", "1"), condition)).ShouldBeNull();
        PolicyManagement.Predicate(Database, new PolicyJunction("OR", condition, new PolicyComparison("Nope", "EQ", "1"))).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => PolicyManagement.Predicate(null!, condition));

        PolicyManagement.Attributes(new PolicyJunction("OR", condition, new PolicyComparison("autoclose", "NE", "1"))).ShouldBe(["AutoClose", "PageVerify"]);
        var evaluation = PolicyManagement.Evaluation(Database, condition, "shop")!;
        evaluation.ShouldBe("SELECT d.name AS target, CONCAT('AutoClose = ', CAST(d.is_auto_close_on AS nvarchar(256)), '; ', 'PageVerify = ', CAST(d.page_verify_option_desc AS nvarchar(256)), '') AS value, "
            + "CASE WHEN ((d.is_auto_close_on = 0) AND (d.page_verify_option_desc = N'checksum')) THEN 'PASS' ELSE 'FAIL' END AS result FROM sys.databases d WHERE d.state = 0 AND d.name = N'shop'");
        PolicyManagement.Evaluation(Login, new PolicyComparison("IsDisabled", "EQ", "0"))!.ShouldEndWith("WHERE p.type IN ('S', 'U', 'G') AND p.name NOT LIKE '##%'");
        PolicyManagement.Evaluation(Database, new PolicyComparison("Nope", "EQ", "1")).ShouldBeNull();
        Should.Throw<ArgumentNullException>(() => PolicyManagement.Evaluation(null!, condition));
        var logged = PolicyManagement.LoggedEvaluation(evaluation, 7, true);
        logged.ShouldContain("INSERT #evaluation SELECT d.name");
        logged.ShouldContain("@policy_id = 7, @is_full_run = 1,");
        PolicyManagement.LoggedEvaluation(evaluation, 7, false).ShouldContain("@is_full_run = 0,");

        PolicyManagement.Fixes(Database, condition, "shop").ShouldBe(["ALTER DATABASE [shop] SET AUTO_CLOSE OFF;", "ALTER DATABASE [shop] SET PAGE_VERIFY CHECKSUM;"]);
        PolicyManagement.Fixes(Database, new PolicyComparison("Owner", "EQ", "sa"), "shop").ShouldBe(["ALTER AUTHORIZATION ON DATABASE::[shop] TO [sa];"]);
        PolicyManagement.Fixes(Database, new PolicyComparison("CompatibilityLevel", "EQ", "150"), "shop").ShouldBe(["ALTER DATABASE [shop] SET COMPATIBILITY_LEVEL = 150;"]);
        PolicyManagement.Fixes(Login, new PolicyComparison("PasswordPolicyEnforced", "EQ", "True"), "app").ShouldBe(["ALTER LOGIN [app] WITH CHECK_POLICY = ON;"]);
        PolicyManagement.Fixes(Database, new PolicyComparison("ReadOnly", "EQ", "1"), "shop").ShouldBeEmpty();
        PolicyManagement.Fixes(Database, new PolicyComparison("AutoClose", "NE", "1"), "shop").ShouldBeEmpty();
        PolicyManagement.Fixes(Database, new PolicyJunction("OR", condition, condition), "shop").ShouldBeEmpty();
        Should.Throw<ArgumentNullException>(() => PolicyManagement.Fixes(null!, condition, "x"));

        PolicyManagement.Facet("Server").ShouldBeNull();
        PolicyManagement.Properties.ShouldContain("Login.DefaultDatabase");
        Should.Throw<ArgumentNullException>(() => PolicyManagement.Property(null!, "x"));
        Database.Level.ShouldBe("Database");
    }

    [Fact]
    public void Catalog_statements_name_the_object_sets()
    {
        PolicyManagement.AddCondition("c'1", Database, new PolicyComparison("AutoClose", "EQ", "0"), "no auto close")
            .ShouldContain("@name = N'c''1', @description = N'no auto close', @facet = N'Database',\n  @expression = N'<Operator>");
        var policy = PolicyManagement.AddPolicy("p", "c", Login, "", "d");
        policy.ShouldContain("@object_set_name = N'p_ObjectSet', @facet = N'Login'");
        policy.ShouldContain("@type_skeleton = N'Server/Login', @type = N'LOGIN', @enabled = 1");
        policy.ShouldContain("@level_name = N'Login'");
        Should.Throw<ArgumentNullException>(() => PolicyManagement.AddPolicy("p", "c", null!, "", ""));
        PolicyManagement.DropPolicy("p", "p_ObjectSet").ShouldBe(["EXEC msdb.dbo.sp_syspolicy_delete_policy @name = N'p';", "EXEC msdb.dbo.sp_syspolicy_delete_object_set @object_set_name = N'p_ObjectSet';"]);
        PolicyManagement.DropPolicy("p", "").ShouldHaveSingleItem();
        PolicyManagement.DropPolicy("p", null).ShouldHaveSingleItem();
        PolicyManagement.DropCondition("c").ShouldBe("EXEC msdb.dbo.sp_syspolicy_delete_condition @name = N'c';");
    }
}
