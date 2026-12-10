using static Dude.App.Tests.ExplorerUserExtensions;

namespace Dude.App.Tests;

/// <summary>
/// The grid's "contains" filter as a user works it on a table larger than one fetch, so the server filters: a table
/// "words" (id, word) of 600 rows, "w1" to "w600", except row 550 (non-Latin text) and row 580 (longer than 4000
/// characters, with the text searched for at its end).
/// </summary>
internal static class TableContainsFilter
{
    public const string NonLatin = "漢字 und ä";

    public const int Count = 600;

    /// <summary>
    /// Fills "words": <paramref name="number"/> turns the expression of a number (0 to 599) into the word "w" + (it + 1),
    /// and <paramref name="longText"/> gives the value of 4500 x's then "needle".
    /// </summary>
    public static string Fill(string table, Func<string, string> number, string longText, string nonLatin) => $"""
        CREATE TABLE {table}_digits (n INT);
        INSERT INTO {table}_digits VALUES (0), (1), (2), (3), (4), (5), (6), (7), (8), (9);
        INSERT INTO {table} (id, word) SELECT a.n * 100 + b.n * 10 + c.n + 1, {number("a.n * 100 + b.n * 10 + c.n + 1")} FROM {table}_digits a, {table}_digits b, {table}_digits c WHERE a.n < 6;
        UPDATE {table} SET word = {nonLatin} WHERE id = 550;
        UPDATE {table} SET word = {longText} WHERE id = 580;
        """;

    public static async Task WalkAsync(Harness h, User u, string schema)
    {
        var editor = await u.OpenTable(h, schema, "words");
        editor.Rows.Count.ShouldBe(500); // one fetch: the other rows are only on the server

        await FilterAsync(NonLatin[..2], 550);
        await FilterAsync("needle", 580);
        await FilterAsync("w59", 59, 590, 591, 592, 593, 594, 595, 596, 597, 598, 599);

        async Task FilterAsync(string text, params int[] ids)
        {
            u.ChooseFromCellMenu(h.Grid(), 0, "word", T("Table.FilterContains"));
            await u.AnswerPrompt(h, text);
            await Until(() => !editor.IsBusy && editor.Rows.Select(r => Convert.ToInt32(r[0], System.Globalization.CultureInfo.InvariantCulture)).Order().SequenceEqual(ids), $"the rows containing {text}");
            editor.StatusIsError.ShouldBeFalse();
            if (ids is [550])
            {
                editor.Rows[0][1].ShouldBe(NonLatin); // every character kept
            }

            u.Button(T("Table.ClearFilter"));
            await editor.Loaded();
        }
    }
}
