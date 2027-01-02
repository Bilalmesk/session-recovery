using System.Text.RegularExpressions;

// The parity table is a claim about the old product, and a claim that nothing checks rots. It
// already had: one whole PowerShell file never became a row, and the summary counted two rows as
// green on Windows that the Windows column itself said had only run on Linux. These checks are
// cheap and they fail the contracts job, so leaving a file out or letting the arithmetic drift
// costs something.
internal static class ParityTableContracts
{
    private static readonly string[] Statuses = ["green", "unproven", "**missing**", "**missing - blocked**"];
    private static readonly Regex RunId = new(@"\b\d{8,}\b", RegexOptions.CultureInvariant);

    internal static void Run(Action<bool, string> check)
    {
        string root = RepositoryRoot();
        string path = Path.Combine(root, "native", "PARITY.md");
        string text = File.ReadAllText(path);

        var features = FeatureRows(text);
        check(features.Count > 40, $"parity table has its feature rows ({features.Count})");
        check(features.All(row => Statuses.Contains(row[2])),
            "every parity row has a status the table defines");
        check(features.All(row => row[3].Length > 0 && (row[4] == "yes" || row[4] == "no")),
            "every parity row names a test and says whether it ran on Windows");

        // The summary is a hand-written sentence beside a table; it has to agree with the table.
        var summary = Regex.Match(text, @"(\d+) rows\. Green: (\d+)\. Unproven: (\d+)\. Missing: (\d+)\.");
        check(summary.Success, "the summary states the row counts");
        if (summary.Success)
        {
            int Count(string status) => features.Count(row => row[2] == status);
            int missing = Count("**missing**") + Count("**missing - blocked**");
            check(int.Parse(summary.Groups[1].Value) == features.Count &&
                int.Parse(summary.Groups[2].Value) == Count("green") &&
                int.Parse(summary.Groups[3].Value) == Count("unproven") &&
                int.Parse(summary.Groups[4].Value) == missing,
                "the summary counts agree with the rows");
        }

        // Every PowerShell file the old product ships produces at least one row, and every row's
        // file is still there. A file on disk with no entry is the failure this check exists for.
        // TableRows takes the section text directly. Calling SelectMany on a string iterates its
        // characters, not its rows - which is what the compiler was saying and I kept misreading.
        var listed = TableRows(Section(text, "## Source files read"))
            .Where(cells => cells.Length >= 2 && cells[0].StartsWith("`", StringComparison.Ordinal))
            .Select(cells => cells[0].Trim('`'))
            .ToArray();
        // Paths are written the way a reader finds them: src/Name.ps1 for the module files,
        // Name.ps1 for the two at the repository root.
        var onDisk = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.ps1")
            .Select(file => "src/" + Path.GetFileName(file))
            .Concat(Directory.EnumerateFiles(root, "*.ps1").Select(file => Path.GetFileName(file) ?? string.Empty))
            .ToArray();
        var uncovered = onDisk.Where(file => !listed.Contains(file)).ToArray();
        var stale = listed.Where(file => !onDisk.Contains(file)).ToArray();
        check(uncovered.Length == 0, "every shipped PowerShell file has an entry" +
            (uncovered.Length == 0 ? "" : ": missing " + string.Join(", ", uncovered)));
        check(stale.Length == 0, "every entry names a file that is still shipped" +
            (stale.Length == 0 ? "" : ": stale " + string.Join(", ", stale)));

        // A run id is evidence only if it is a real run on a Windows runner, and the ledger is
        // where that is written down. The ledger itself is excluded from the scan.
        string ledger = Section(text, "## Run ledger");
        var runs = TableRows(ledger)
            .Where(cells => cells.Length >= 5 && cells[0].All(char.IsDigit) && cells[0].Length >= 8)
            .ToArray();
        check(runs.Length > 0, "the run ledger lists the runs this file cites");
        check(runs.All(cells => cells[3].StartsWith("windows", StringComparison.OrdinalIgnoreCase)),
            "every run in the ledger ran on a Windows runner");
        check(runs.All(cells => cells[4] == "success"), "every run in the ledger concluded success");

        var cited = RunId.Matches(text.Replace(ledger, string.Empty))
            .Select(match => match.Value)
            .Distinct()
            .ToArray();
        var unknown = cited.Where(id => !runs.Any(cells => cells[0] == id)).ToArray();
        check(unknown.Length == 0, "every run id the file cites is in the ledger" +
            (unknown.Length == 0 ? "" : ": unknown " + string.Join(", ", unknown)));
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "native", "PARITY.md")))
                return directory.FullName;
        }
        throw new InvalidOperationException("The repository root with native/PARITY.md was not found.");
    }

    private static string Section(string text, string heading)
    {
        int start = text.IndexOf(heading, StringComparison.Ordinal);
        if (start < 0) return string.Empty;
        int end = text.IndexOf("\n## ", start + heading.Length, StringComparison.Ordinal);
        return end < 0 ? text[start..] : text[start..end];
    }

    private static IEnumerable<string[]> TableRows(string block) =>
        block.Split('\n')
            .Where(line => line.TrimStart().StartsWith("|", StringComparison.Ordinal))
            .Select(line => line.Trim().Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .Where(cells => cells.Length > 0 && !cells.All(cell => cell.Length > 0 && cell.All(c => c is '-' or ':')));

    private static List<string[]> FeatureRows(string text) =>
        TableRows(text)
            .Where(cells => cells.Length == 5 && cells[0] != "Feature")
            .Where(cells => Statuses.Contains(cells[2]))
            .ToList();
}
