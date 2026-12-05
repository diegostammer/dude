using System.Xml.Linq;

namespace Dude.Drivers.SqlServer.Tests;

/// <summary>Showplan XML into the plan model: parallel runtime counters, rebinds, warnings and missing indexes the live server rarely shows.</summary>
public sealed class PlanUnitTests
{
    private const string Ns = "http://schemas.microsoft.com/sqlserver/2004/07/showplan";

    private static string Document(string statements) =>
        $"<ShowPlanXML xmlns=\"{Ns}\" Version=\"1.564\"><BatchSequence><Batch><Statements>{statements}</Statements></Batch></BatchSequence></ShowPlanXML>";

    private const string ParallelStatement = """
        <StmtSimple StatementText="SELECT * FROM big" StatementType="SELECT" StatementSubTreeCost="12.5" StatementEstRows="1000">
          <QueryPlan DegreeOfParallelism="2" CompileTime="3" CachedPlanSize="40">
            <MemoryGrantInfo GrantedMemory="1024" />
            <Warnings NoJoinPredicate="1" UnmatchedIndexes="0">
              <PlanAffectingConvert ConvertIssue="Seek Plan" Expression="CONVERT_IMPLICIT(int,[b].[code],0)" />
              <ColumnsWithNoStatistics><ColumnReference Database="[db]" Schema="[dbo]" Table="[big]" Column="[code]" /></ColumnsWithNoStatistics>
              <SpillToTempDb />
            </Warnings>
            <MissingIndexes>
              <MissingIndexGroup Impact="88.5">
                <MissingIndex Database="[db]" Schema="[dbo]" Table="[big]">
                  <ColumnGroup Usage="EQUALITY"><Column Name="[a]" ColumnId="1" /></ColumnGroup>
                  <ColumnGroup Usage="INEQUALITY"><Column Name="[b]" ColumnId="2" /></ColumnGroup>
                  <ColumnGroup Usage="INCLUDE"><Column Name="[c]" ColumnId="3" /><Column Name="[d]" ColumnId="4" /></ColumnGroup>
                </MissingIndex>
              </MissingIndexGroup>
            </MissingIndexes>
            <QueryTimeStats CpuTime="40" ElapsedTime="25" />
            <RelOp NodeId="0" PhysicalOp="Parallelism" LogicalOp="Gather Streams" EstimateRows="1000" EstimatedTotalSubtreeCost="12.5" Parallel="true">
              <OutputList><ColumnReference Table="[big]" Column="[a]" /><ColumnReference Column="Expr1001" /></OutputList>
              <RunTimeInformation><RunTimeCountersPerThread Thread="0" ActualRows="900" ActualExecutions="1" ActualElapsedms="20" /></RunTimeInformation>
              <Parallelism>
                <RelOp NodeId="1" PhysicalOp="Index Seek" LogicalOp="Index Seek" EstimateRows="10" EstimateRebinds="3" EstimateRewinds="1" EstimatedTotalSubtreeCost="2.5" EstimateIO="0.1" EstimateCPU="bogus">
                  <OutputList />
                  <Warnings />
                  <RunTimeInformation>
                    <RunTimeCountersPerThread Thread="1" ActualRows="400" ActualExecutions="2" ActualElapsedms="16" ActualLogicalReads="10" ActualScans="1" />
                    <RunTimeCountersPerThread Thread="2" ActualRows="500" ActualExecutions="3" ActualElapsedms="18" ActualLogicalReads="12" />
                  </RunTimeInformation>
                  <IndexScan Ordered="1">
                    <Object Database="[db]" Schema="[dbo]" Table="[big]" Index="[ix_a]" />
                    <SeekPredicates><SeekPredicateNew><SeekKeys><Prefix ScanType="EQ"><RangeExpressions>
                      <ScalarOperator ScalarString="[db].[dbo].[big].[a]=(5)"><Const ConstValue="(5)" /></ScalarOperator>
                    </RangeExpressions></Prefix></SeekKeys></SeekPredicateNew></SeekPredicates>
                    <Predicate>
                      <ScalarOperator ScalarString="[b]&gt;(1)"><Compare><ScalarOperator ScalarString="[b]"/></Compare></ScalarOperator>
                    </Predicate>
                  </IndexScan>
                </RelOp>
              </Parallelism>
            </RelOp>
          </QueryPlan>
        </StmtSimple>
        """;

    [Fact]
    public void Parallel_plans_sum_their_threads_and_show_warnings_and_missing_indexes()
    {
        var plan = SqlServerSession.ParsePlans([Document(ParallelStatement)], analyzed: true);
        plan.Analyzed.ShouldBeTrue();
        plan.PlanningMs.ShouldBe(3);
        plan.ExecutionMs.ShouldBe(25);
        var statement = plan.Root;
        statement.Operation.ShouldBe("SELECT");
        statement.TotalCost.ShouldBe(12.5);
        statement.EstimatedRows.ShouldBe(1000);
        statement.Details["Degree of parallelism"].ShouldBe("2");
        statement.Details["Memory grant (KB)"].ShouldBe("1024");
        statement.Details["CPU time (ms)"].ShouldBe("40");
        statement.Details["Warnings"].ShouldBe("NoJoinPredicate\nPlanAffectingConvert: ConvertIssue=Seek Plan, Expression=CONVERT_IMPLICIT(int,[b].[code],0)\nColumnsWithNoStatistics (code)\nSpillToTempDb");
        statement.Details["Missing indexes"].ShouldBe("CREATE NONCLUSTERED INDEX [IX_suggested] ON [dbo].[big] ([a], [b]) INCLUDE ([c], [d]); -- impact 88.5%");

        var gather = statement.Children.Single();
        gather.Operation.ShouldBe("Parallelism");
        gather.Details["Logical operation"].ShouldBe("Gather Streams");
        gather.Details["Parallel"].ShouldBe("true");
        gather.Details["Output"].ShouldBe("big.a, Expr1001");
        gather.Relation.ShouldBeNull();
        gather.ActualRows.ShouldBe(900);

        var seek = gather.Children.Single();
        seek.Relation.ShouldBe("dbo.big");
        seek.Index.ShouldBe("ix_a");
        seek.EstimatedRows.ShouldBe(50, "10 rows per execution over 1 + 3 rebinds + 1 rewind");
        seek.Details["Estimated executions"].ShouldBe("5");
        seek.Details["Estimated I/O cost"].ShouldBe("0.1");
        seek.Details.ShouldNotContainKey("Logical operation");
        seek.Details.ShouldNotContainKey("Output");
        seek.Details.ShouldNotContainKey("Warnings");
        seek.Loops.ShouldBe(5);
        seek.ActualRows.ShouldBe(180, "900 rows over 5 executions");
        seek.ActualTotalMs!.Value.ShouldBe(3.6, 0.0001);
        seek.Details["Actual logical reads"].ShouldBe("22");
        seek.Details["Actual scans"].ShouldBe("1");
        seek.Details["Seek predicate"].ShouldBe("[db].[dbo].[big].[a]=(5)");
        seek.Details["Predicate"].ShouldBe("[b]>(1)");
        seek.Details["Ordered"].ShouldBe("1");
    }

    [Fact]
    public void Several_statements_hang_under_a_batch_and_statements_without_plans_show_their_kind()
    {
        const string use = """<StmtUseDb StatementText="USE shop" StatementId="1" />""";
        const string bare = """
            <StmtSimple StatementText="SELECT 1" StatementType="SELECT" StatementSubTreeCost="0.5">
              <QueryPlan><Warnings /><MissingIndexes /><RelOp NodeId="0" EstimateRows="1"><ConstantScan><Object Database="[db]" /></ConstantScan></RelOp></QueryPlan>
            </StmtSimple>
            """;
        var plan = SqlServerSession.ParsePlans([Document(use), Document(bare)], analyzed: false);
        plan.PlanningMs.ShouldBeNull();
        plan.ExecutionMs.ShouldBeNull();
        plan.Root.Operation.ShouldBe("Batch");
        plan.Root.TotalCost.ShouldBe(0.5);
        plan.Root.Children[0].Operation.ShouldBe("StmtUseDb");
        plan.Root.Children[0].Children.ShouldBeEmpty();
        var select = plan.Root.Children[1];
        select.Details.ShouldNotContainKey("Warnings");
        select.Details.ShouldNotContainKey("Missing indexes");
        var constant = select.Children.Single();
        constant.Operation.ShouldBe("Operator");
        constant.Relation.ShouldBeNull("an object without schema or table names none");
        constant.Index.ShouldBeNull();
        constant.Loops.ShouldBeNull();
        constant.ActualRows.ShouldBeNull();
        plan.RawText.ShouldContain("\n");
    }

    [Fact]
    public void Cached_and_live_plans_without_statement_text_are_read_and_their_kind_told_apart()
    {
        const string cached = """<StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Table Scan" LogicalOp="Table Scan" EstimateRows="1" /></QueryPlan></StmtSimple>""";
        const string empty = """<StmtSimple StatementType="SET" />""";
        var plan = SqlServerSession.ParseShowplan(Document(empty + cached));
        plan.Analyzed.ShouldBeFalse();
        plan.Root.Operation.ShouldBe("SELECT");
        plan.Root.Children.Single().Operation.ShouldBe("Table Scan");
        const string live = """
            <StmtSimple StatementType="SELECT"><QueryPlan><RelOp NodeId="0" PhysicalOp="Table Scan" LogicalOp="Table Scan" EstimateRows="1">
              <RunTimeInformation><RunTimeCountersPerThread Thread="0" ActualRows="3" ActualExecutions="1" /></RunTimeInformation>
            </RelOp></QueryPlan></StmtSimple>
            """;
        var actual = SqlServerSession.ParseShowplan(Document(live));
        actual.Analyzed.ShouldBeTrue();
        actual.Root.Children.Single().ActualRows.ShouldBe(3);
        Should.Throw<ArgumentNullException>(() => SqlServerSession.ParseShowplan(null!));
        Should.Throw<System.Xml.XmlException>(() => SqlServerSession.ParseShowplan("not xml"));
    }

    [Fact]
    public void A_batch_without_plans_is_an_error() =>
        Should.Throw<InvalidOperationException>(() => SqlServerSession.ParsePlans([Document(string.Empty)], analyzed: false));

    [Fact]
    public void Warning_and_index_helpers_skip_empty_elements()
    {
        XNamespace ns = Ns;
        SqlServerSession.Warnings(null).ShouldBeNull();
        SqlServerSession.Warnings(new XElement(ns + "Warnings", new XAttribute("NoJoinPredicate", "0"))).ShouldBeNull();
        SqlServerSession.MissingIndexes(null).ShouldBeNull();
        var keysOnly = new XElement(ns + "MissingIndexes", new XElement(ns + "MissingIndexGroup", new XAttribute("Impact", "10"),
            new XElement(ns + "MissingIndex", new XAttribute("Schema", "[s]"), new XAttribute("Table", "[t]"),
                new XElement(ns + "ColumnGroup", new XAttribute("Usage", "EQUALITY"), new XElement(ns + "Column", new XAttribute("Name", "[k]"))))));
        SqlServerSession.MissingIndexes(keysOnly).ShouldBe("CREATE NONCLUSTERED INDEX [IX_suggested] ON [s].[t] ([k]); -- impact 10%");
    }

    [Fact]
    public void Missing_attributes_and_operators_that_never_ran()
    {
        const string timed = """<StmtSimple StatementText="SELECT 1" StatementType="SELECT"><QueryPlan CompileTime="2"><QueryTimeStats ElapsedTime="4" /></QueryPlan></StmtSimple>""";
        const string untimed = """
            <StmtSimple StatementText="SELECT 2" StatementType="SELECT">
              <QueryPlan>
                <MissingIndexes><MissingIndexGroup><MissingIndex><ColumnGroup Usage="INEQUALITY"><Column Name="[k]" /></ColumnGroup></MissingIndex></MissingIndexGroup></MissingIndexes>
                <RelOp PhysicalOp="Filter" LogicalOp="Filter">
                  <RunTimeInformation><RunTimeCountersPerThread Thread="0" ActualRows="0" ActualExecutions="0" /></RunTimeInformation>
                </RelOp>
              </QueryPlan>
            </StmtSimple>
            """;
        var plan = SqlServerSession.ParsePlans([Document(timed + untimed)], analyzed: true);
        plan.PlanningMs.ShouldBe(2);
        plan.ExecutionMs.ShouldBe(4);
        SqlServerSession.ParsePlans([Document(timed + timed)], analyzed: true).PlanningMs.ShouldBe(4, "the compile times of a batch add up");
        var second = plan.Root.Children[1];
        second.Details["Missing indexes"].ShouldBe("CREATE NONCLUSTERED INDEX [IX_suggested] ON . ([k]); -- impact %");
        var filter = second.Children.Single();
        filter.Loops.ShouldBe(0);
        filter.ActualRows.ShouldBe(0);
        filter.ActualTotalMs.ShouldBeNull();
        filter.EstimatedRows.ShouldBeNull();
    }

    [Fact]
    public void A_saved_plan_is_actual_when_it_carries_run_time_counters()
    {
        SqlServerSession.ParseShowplan("  " + Document(ParallelStatement) + "\n").Analyzed.ShouldBeTrue();
        var estimated = SqlServerSession.ParseShowplan(Document(ParallelStatement.Replace("RunTimeInformation", "Ignored", StringComparison.Ordinal)));
        estimated.Analyzed.ShouldBeFalse();
        estimated.Root.Operation.ShouldBe("SELECT");
        Should.Throw<ArgumentNullException>(() => SqlServerSession.ParseShowplan(null!));
    }
}
