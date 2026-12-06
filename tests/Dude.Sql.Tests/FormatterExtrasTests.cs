using Dude.Sql.Formatting;

namespace Dude.Sql.Tests;

public class FormatterExtrasTests
{
    private static string F(string sql, FormatOptions options) => SqlFormatter.Format(sql, Dialects.Pg, options).TrimEnd();

    [Fact]
    [Feature("EDIT-0075")]
    public void Multi_row_inserts_align_their_values_except_very_long_ones()
    {
        var options = new FormatOptions { AlignInsertValues = true, AlignedValueMaxWidth = 12 };
        F("insert into t (a, b, c) values (1, 'x', null), (200, 'yy', now()) on conflict do nothing;", options).ShouldBe(
            "INSERT INTO t (a, b, c)\nVALUES (1,   'x',  NULL),\n       (200, 'yy', now())\nON CONFLICT DO NOTHING;");
        F("insert into t values (1, 'a very long value indeed'), (22, 'b');", options).ShouldBe(
            "INSERT INTO t\nVALUES (1,  'a very long value indeed'),\n       (22, 'b');");
        F("insert into s.t(x) values (f(1, 2)), (3)", options).ShouldBe("INSERT INTO s.t (x)\nVALUES (f(1, 2)),\n       (3)");
        F("insert into t values (1::int), (2)", options).ShouldBe("INSERT INTO t\nVALUES (1::INT),\n       (2)");

        // One row, comments, SELECT sources, broken input, and the option off keep the usual layout.
        F("insert into t values (1);", options).ShouldBe(F("insert into t values (1);", new FormatOptions()));
        F("insert into t values (1), -- c\n(2);", options).ShouldContain("-- c");
        F("insert into t select 1;", options).ShouldBe(F("insert into t select 1;", new FormatOptions()));
        F("insert into t values (1), (2", options).ShouldStartWith("INSERT INTO t");
        F("select 1;", options).ShouldBe("SELECT 1;");
        F("insert into t values (1), (2);", new FormatOptions()).ShouldNotContain("       (2)");
    }

    [Fact]
    [Feature("EDIT-0039")]
    public void Procedural_bodies_are_indented_and_aligned_and_parameters_go_one_per_line()
    {
        const string sql = """
            create or replace function f(p_id bigint, p_name text, p_flags int[] default '{}') returns int language plpgsql as $fn$
            declare
            total int := 0;
            name_of_it text;
            begin
            if p_id > 0 then
            total := 1;
            name_of_it := p_name;
            elsif p_id < 0 then
            total := -1;
            else
            for i in 1..3 loop
            total := total + i;
            end loop;
            end if;
            begin
            perform 1;
            exception
            when others then
            raise notice 'x';
            end;
            return total;
            end;
            $fn$;
            """;
        var options = new FormatOptions { FormatProceduralBodies = true, ParametersOnePerLine = true };
        F(sql, options).TrimEnd().ShouldBe("""
            CREATE OR REPLACE FUNCTION f(
                p_id    BIGINT,
                p_name  TEXT,
                p_flags INT[] DEFAULT '{}'
            ) RETURNS INT LANGUAGE plpgsql AS $fn$
            DECLARE
                total      INT := 0;
                name_of_it TEXT;
            BEGIN
                IF p_id > 0 THEN
                    total      := 1;
                    name_of_it := p_name;
                ELSIF p_id < 0 THEN
                    total := -1;
                ELSE
                    FOR i IN 1..3 LOOP
                        total := total + i;
                    END LOOP;
                END IF;
                BEGIN
                    PERFORM 1;
                EXCEPTION
                    WHEN OTHERS THEN
                        RAISE NOTICE 'x';
                END;
                RETURN total;
            END;
            $fn$;
            """.Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    [Feature("EDIT-0039", "EDIT-0075")]
    public void Procedural_layout_handles_do_blocks_tabs_lower_case_and_odd_parameters()
    {
        var lower = new FormatOptions { FormatProceduralBodies = true, KeywordCase = WordCase.Lower, UseTabs = true };
        F("DO $$\n\nBEGIN\nPERFORM 1;\nEXCEPTION\nWHEN no_data_found THEN\nNULL;\nWHEN others THEN\nRAISE;\nEND;\n\n$$;", lower).ShouldBe(
            "do $$\nbegin\n\tperform 1;\nexception\n\twhen no_data_found then\n\t\tnull;\n\twhen others then\n\t\traise;\nend;\n$$;");
        F("do $$ $$", lower).ShouldBe("do $$\n\n$$");
        F("do $$\nbegin\ncase a\nwhen 1 then\nnull;\nend case;\nend\n$$", lower).ShouldBe("do $$\nbegin\n\tcase a\n\twhen 1 then\n\t\tnull;\n\tend case;\nend\n$$");
        var asIs = new FormatOptions { FormatProceduralBodies = true, KeywordCase = WordCase.AsIs, AlignAssignments = false, AlignDeclarations = false };
        F("do $x$\ndeclare\na int;\nbb text;\nbegin\na := 1;\nbb := 'x';\nend\n$x$", asIs).ShouldBe("do $x$\ndeclare\n    a int;\n    bb text;\nbegin\n    a := 1;\n    bb := 'x';\nend\n$x$");
        F("end; end;", new FormatOptions { FormatProceduralBodies = true }).ShouldBe("END;\n\nEND;");
        var parameters = new FormatOptions { ParametersOnePerLine = true, UseTabs = true };
        F("create function f() returns int as 'select 1' language sql", parameters).ShouldStartWith("CREATE FUNCTION f() RETURNS");
        F("create function g(a numeric(10, 2), b int) returns int as 'select 1' language sql", parameters).ShouldStartWith("CREATE FUNCTION g(\n\ta NUMERIC(10, 2),\n\tb INT\n)");
        F("create procedure p(inout x int) as $$ begin end $$ language plpgsql", parameters).ShouldContain("$$ begin end $$");
        F("create table t (a int)", parameters).ShouldBe("CREATE TABLE t (a INT)");
        F("select 1", new FormatOptions()).ShouldBe("SELECT 1");
        F("insert into t values ('a very long value indeed', 1), ('b', 22);", new FormatOptions { AlignInsertValues = true, AlignedValueMaxWidth = 5 })
            .ShouldBe("INSERT INTO t\nVALUES ('a very long value indeed', 1),\n       ('b', 22);");
        F("insert into t values (a[1]), (b.c)", new FormatOptions { AlignInsertValues = true }).ShouldBe("INSERT INTO t\nVALUES (a[1]),\n       (b.c)");
        F("insert into t values (1, 2), (33)", new FormatOptions { AlignInsertValues = true }).ShouldBe("INSERT INTO t\nVALUES (1,  2),\n       (33)");
        F("do $$\nbegin\nperform 1;\n\nperform 2;\nend\n$$", lower).ShouldBe("do $$\nbegin\n\tperform 1;\n\n\tperform 2;\nend\n$$", "a blank line stays blank");
        F("create function h(int, b text) returns int as 'select 1' language sql", parameters).ShouldStartWith("CREATE FUNCTION h(\n\tINT,\n\tb TEXT\n)");
    }
}
