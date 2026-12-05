using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Freehand.Evaluation;

/// <summary>The change on every target that both an earlier benchmark report and this run measured.</summary>
internal sealed record Comparison(string Earlier, TargetChange[] Targets)
{
    /// <summary>
    /// Compares two benchmark reports as JSON, so any target section a report gains is compared once both
    /// reports carry it. Every gate is a target, and so is each accuracy category.
    /// </summary>
    internal static Comparison Of(string earlierPath, JsonElement earlier, JsonElement now)
    {
        var targets = new List<TargetChange>();
        var earlierGates = earlier.GetProperty("Gates").EnumerateArray().ToDictionary(gate => gate.GetProperty("Name").GetString()!);
        foreach (var gate in now.GetProperty("Gates").EnumerateArray())
        {
            if (earlierGates.TryGetValue(gate.GetProperty("Name").GetString()!, out var before))
                Add(targets, gate.GetProperty("Name").GetString()!, Measured(before), Measured(gate), gate.GetProperty("Rule").GetString() == ">=");
        }
        var earlierCategories = earlier.GetProperty("Accuracy").GetProperty("Categories").EnumerateArray()
            .ToDictionary(row => row.GetProperty("Category").GetString()!);
        foreach (var row in now.GetProperty("Accuracy").GetProperty("Categories").EnumerateArray())
        {
            if (earlierCategories.TryGetValue(row.GetProperty("Category").GetString()!, out var before))
                Add(targets, "accuracy " + row.GetProperty("Category").GetString(), Accuracy(before), Accuracy(row), higherIsBetter: true);
        }
        return new Comparison(earlierPath, targets.ToArray());
    }

    /// <summary>Why an earlier report can't be compared with this run, or null when it can. A different split or test set is refused.</summary>
    internal static string? Refusal(string earlierPath, JsonElement earlier, string split, ManifestFile[] manifests)
    {
        if (!earlier.TryGetProperty("Split", out var earlierSplit) || !earlier.TryGetProperty("Manifests", out var earlierManifests)
            || !earlier.TryGetProperty("Gates", out _) || !earlier.TryGetProperty("Accuracy", out _))
            return "Comparison refused: " + earlierPath + " is not a benchmark report.";
        if (earlierSplit.GetString() != split)
            return $"Comparison refused: the earlier report used the {earlierSplit.GetString()} split and this run uses the {split} split.";
        if (!earlierManifests.EnumerateArray().Select(manifest => manifest.GetProperty("Sha256").GetString())
            .SequenceEqual(manifests.Select(manifest => manifest.Sha256)))
            return "Comparison refused: the earlier report used a different test set. Its manifests do not match this run's.";
        return null;
    }

    private static void Add(List<TargetChange> targets, string target, double? earlier, double? now, bool higherIsBetter)
    {
        if (earlier is null || now is null) return;
        var change = now.Value - earlier.Value;
        var verdict = change == 0 ? "same" : change > 0 == higherIsBetter ? "better" : "worse";
        targets.Add(new TargetChange(target, earlier.Value, now.Value, change, verdict));
    }

    private static double? Measured(JsonElement gate) =>
        gate.TryGetProperty("Measured", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    private static double? Accuracy(JsonElement category) =>
        category.GetProperty("Final").TryGetProperty("Accuracy", out var value) && value.ValueKind == JsonValueKind.Number ? value.GetDouble() : null;

    internal string Table()
    {
        var table = new StringBuilder();
        table.AppendLine("Compared with " + Earlier);
        table.AppendLine(CultureInfo.InvariantCulture, $"{"target",-24} {"earlier",14} {"now",14} {"change",14}");
        foreach (var row in Targets)
            table.AppendLine(CultureInfo.InvariantCulture,
                $"{row.Target,-24} {Format(row.Target, row.Earlier),14} {Format(row.Target, row.Now),14} {Change(row.Target, row.Change),14}  {row.Verdict}");
        return table.ToString();
    }

    private static bool IsAccuracy(string target) => target.StartsWith("accuracy", StringComparison.Ordinal);
    private static string Format(string target, double value) =>
        value.ToString(IsAccuracy(target) ? "P2" : "N0", CultureInfo.InvariantCulture);
    private static string Change(string target, double change) => IsAccuracy(target)
        ? (change * 100).ToString("+0.00;-0.00;0.00", CultureInfo.InvariantCulture) + " pp"
        : change.ToString("+#,0;-#,0;0", CultureInfo.InvariantCulture);
}

internal sealed record TargetChange(string Target, double Earlier, double Now, double Change, string Verdict);
