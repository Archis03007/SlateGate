using System.Collections.Generic;

namespace SlateGate.Core.Help
{
    public sealed class HelpItem
    {
        public string Section, Title, Keys, Text;
        public HelpItem(string section, string title, string keys, string text) { Section = section; Title = title; Keys = keys; Text = text; }
    }

    /// <summary>Everything shown in Help &amp; Shortcuts. Add an entry here when adding a feature.</summary>
    public static class HelpContent
    {
        private const string Keys = "Shortcuts", Write = "Suggestions while you type", Fill = "Fill-ins", Read = "Understand your code", Results = "Results grid", Tips = "Good to know";

        public static readonly IList<HelpItem> Items = new List<HelpItem>
        {
            new HelpItem(Keys, "Help & Shortcuts", "Ctrl+B, Ctrl+H", "Opens this window."),
            new HelpItem(Keys, "Show suggestions", "Ctrl+Space", "Opens the list at the cursor. It also opens by itself while you type."),
            new HelpItem(Keys, "Accept or close a suggestion", "Tab or Enter / Esc", "Accepts the selected item, or closes the list. When a list opens by itself after a space, Tab accepts the first item and Enter still starts a new line."),
            new HelpItem(Keys, "Format SQL", "Ctrl+K, Ctrl+Y", "Formats the selection, or the whole script when nothing is selected. One Ctrl+Z undoes it."),
            new HelpItem(Keys, "Expand a snippet", "shortcut, then Tab", "Type a snippet shortcut such as ssf and press Tab. Your snippets are listed at the bottom of this window."),
            new HelpItem(Keys, "Expand SELECT *", "Ctrl+B, Ctrl+W", "Replaces the * at the cursor with the column names."),
            new HelpItem(Keys, "Go to definition", "F12", "On a procedure, view, function or table: opens its script in a new window. On an alias, variable, temp table or CTE: jumps to where it is declared."),
            new HelpItem(Keys, "Rename alias", "F2", "Changes a table alias everywhere in the statement."),
            new HelpItem(Keys, "Refresh suggestions", "Ctrl+Shift+D", "Reads the schema again right now. Changed objects are also noticed automatically after a few seconds."),
            new HelpItem(Keys, "Open results in SlateGate Grid", "Ctrl+Shift+G", "Sort, filter, search and export the result you clicked in."),
            new HelpItem(Keys, "Fill in placeholders", "Ctrl+Shift+M", "Built into SSMS. Fills in the <name, type, value> placeholders that the INSERT fill-in leaves behind."),

            new HelpItem(Write, "Joins", "after JOIN", "Ready-made joins from foreign keys, from joins used in your views and procedures, and from matching column names. The description says where each one comes from."),
            new HelpItem(Write, "Joins through another table", "after JOIN", "When two tables are not directly related, SlateGate offers both joins, through the table in between."),
            new HelpItem(Write, "Join conditions", "after ON", "The full condition for the table you just joined."),
            new HelpItem(Write, "Procedure parameters", "EXEC dbo.Proc + Space", "All parameters at once or one by one, with their types."),
            new HelpItem(Write, "Function arguments", "typing (", "Shows the arguments of built-in functions and your own functions, with the current one in bold."),
            new HelpItem(Write, "Columns before FROM", "SELECT Cust...", "Lists the tables that have such a column. Accepting one adds the FROM for you."),
            new HelpItem(Write, "Values", "Status = + Space", "Values allowed by a CHECK constraint, and 0 / 1 for bit columns. Values from small lookup tables can be turned on in Options."),
            new HelpItem(Write, "Matching types first", "after =", "Columns and variables of the same data type are listed first."),
            new HelpItem(Write, "Other databases", "OtherDb.dbo.", "Lists the objects of other databases on the same server. The first time takes a moment to load."),
            new HelpItem(Write, "Learns what you use", "", "Tables, columns and joins you pick often move up. Stored on this PC only; clear it in Options."),
            new HelpItem(Write, "Forgives typing mistakes", "custmer", "Still finds Customers. Press Tab to accept such a match; Enter leaves your text alone."),

            new HelpItem(Fill, "GROUP BY", "GROUP BY + Space", "Fills in every selected column that is not aggregated."),
            new HelpItem(Fill, "INSERT", "INSERT INTO table + Space", "Fills in the column list and matching VALUES. Identity and computed columns are left out."),
            new HelpItem(Fill, "Automatic aliases", "after FROM / JOIN", "Adds a short alias when you accept a table."),

            new HelpItem(Read, "Hover cards", "point at a name", "Type, keys, indexes, row count and description of a table, column, procedure, function or variable."),
            new HelpItem(Read, "Live warnings", "green underline", "UPDATE or DELETE without WHERE, comparisons with NULL, unknown columns, and joins without a condition."),
            new HelpItem(Read, "Knows your script", "", "Temp tables (also from SELECT INTO), table variables, CTEs, synonyms, and inserted / deleted in triggers and OUTPUT."),

            new HelpItem(Results, "Quick totals", "select cells", "Sum, average, minimum, maximum and count of the selected cells appear in the status bar."),
            new HelpItem(Results, "SlateGate Grid", "Ctrl+Shift+G", "Click a header to sort, use its arrow button to filter, Ctrl+F to search. Export to CSV or copy as an IN (...) list."),

            new HelpItem(Tips, "A shortcut does nothing", "", "Another command may use the same keys. Every feature is also in the SlateGate menu, and keys can be changed in Tools > Options > Environment > Keyboard: search for SlateGate."),
            new HelpItem(Tips, "Suggestions show only keywords", "", "The schema is still loading, or could not be read. About SlateGate shows the last error; Refresh Suggestions tries again."),
            new HelpItem(Tips, "Turn features on or off", "", "SlateGate > Options has a switch for each feature."),
            new HelpItem(Tips, "Your data stays here", "", "SlateGate only talks to the SQL Server you are connected to. Nothing is sent anywhere else."),
        };
    }
}
