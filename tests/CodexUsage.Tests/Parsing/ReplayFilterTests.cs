using CodexUsage.Model;
using CodexUsage.Parsing;

namespace CodexUsage.Tests.Parsing;

// Ports of adapters/codex/src/parser/replay_filter/tests.rs
public class ReplayFilterTests
{
    private const string CHILD = "child";
    private const string PARENT = "parent";
    private const int PARENT_LEN = 3;

    private enum Line { Count, OwnSettings, ForeignSettings, OwnRecord, UntaggedRecord }

    private static readonly Line[] LINES =
    {
        Line.Count, Line.OwnSettings, Line.ForeignSettings, Line.OwnRecord, Line.UntaggedRecord,
    };

    private enum Parent { Missing, Unrelated, ReplayedAsPrefix, ReplayedAsSuffix }

    private readonly record struct Case(bool Spawned, bool ChildKnown, Parent Parent);

    private static CodexRawUsage Usage(ulong inputTokens) => new() { InputTokens = inputTokens, TotalTokens = inputTokens };

    private static CodexTokenUsageEvent Event(ulong inputTokens) => new()
    {
        SessionId = CHILD,
        ResponseId = null,
        RecordResponseId = null,
        Timestamp = 0,
        LastActivity = "",
        Model = "gpt-5",
        InputTokens = inputTokens,
        TotalTokens = inputTokens,
        IsFallbackModel = false,
        ServiceTier = null,
    };

    private static List<CodexRawUsage> ParentUsage(Parent parent)
    {
        switch (parent)
        {
            case Parent.Missing:
                return new List<CodexRawUsage>();
            case Parent.Unrelated:
                return Enumerable.Range(1, PARENT_LEN).Select(v => Usage((ulong)v * 7)).ToList();
            case Parent.ReplayedAsPrefix:
                return Enumerable.Range(0, PARENT_LEN).Select(v => Usage(100 + (ulong)v)).ToList();
            default:
                return Enumerable.Range(0, PARENT_LEN).Select(v => Usage(99 + (ulong)v)).ToList();
        }
    }

    private static List<ulong> CountValues(IReadOnlyList<Line> lines, Parent parent)
    {
        int plain = 0;
        var values = new List<ulong>();
        for (int index = 0; index < lines.Count; index++)
        {
            switch (lines[index])
            {
                case Line.Count:
                {
                    int replayed = parent switch
                    {
                        Parent.ReplayedAsPrefix => PARENT_LEN,
                        Parent.ReplayedAsSuffix => PARENT_LEN - 1,
                        _ => 0,
                    };
                    values.Add(plain < replayed ? 100UL + (ulong)plain : 1_000UL + (ulong)index);
                    plain++;
                    break;
                }
                case Line.OwnRecord:
                    values.Add(5_000UL + (ulong)index);
                    break;
            }
        }
        return values;
    }

    private static (List<ulong> Emitted, bool Warned) Run(IReadOnlyList<Line> lines, Case c)
    {
        var parent = ParentUsage(c.Parent);
        var filter = new CodexReplayFilter(new CodexForkReplay(
            parent,
            c.Parent == Parent.Missing ? PARENT : null,
            c.ChildKnown ? CHILD : null,
            c.Spawned));
        var values = CountValues(lines, c.Parent).GetEnumerator();
        ulong NextValue()
        {
            values.MoveNext();
            return values.Current;
        }
        var emitted = new List<ulong>();
        bool warned = false;
        Action<CodexTokenUsageEvent> visit = e => emitted.Add(e.InputTokens);
        void Note(CodexReplayResolution? resolution) => warned |= resolution is { IsMissingParent: true };
        foreach (var line in lines)
        {
            switch (line)
            {
                case Line.Count:
                    filter.Visit(Event(NextValue()), visit);
                    break;
                case Line.OwnSettings:
                    Note(filter.ObserveMarker(CodexOwnershipMarker.ThreadSettings, CHILD, visit));
                    break;
                case Line.ForeignSettings:
                    Note(filter.ObserveMarker(CodexOwnershipMarker.ThreadSettings, PARENT, visit));
                    break;
                case Line.OwnRecord:
                    Note(filter.ObserveMarker(CodexOwnershipMarker.UsageRecord, CHILD, visit));
                    filter.Visit(Event(NextValue()), visit);
                    break;
                case Line.UntaggedRecord:
                    Note(filter.ObserveMarker(CodexOwnershipMarker.UsageRecord, null, visit));
                    break;
            }
        }
        Note(filter.Finish(visit));
        return (emitted, warned);
    }

    private static (List<ulong> Emitted, bool Warned) DocumentedOutcome(IReadOnlyList<Line> lines, Case c)
    {
        var values = CountValues(lines, c.Parent);
        bool IsOwn(Line line) => c.ChildKnown && line is Line.OwnSettings or Line.OwnRecord;
        int resolution = IndexOf(lines, lines.Count, line =>
            (c.ChildKnown && line == Line.OwnRecord) || (c.Spawned && line == Line.UntaggedRecord))
            ?? lines.Count;
        int? boundary = IndexOf(lines, Math.Min(lines.Count, resolution + 1), IsOwn);
        int? foreign = boundary is { } b
            ? IndexOf(lines, b, line => c.ChildKnown && line == Line.ForeignSettings)
            : null;
        int windowEnd = boundary ?? resolution;
        int unprovenEnd = foreign ?? windowEnd;
        var usageLines = new List<(int Index, ulong Value)>();
        int valueIndex = 0;
        for (int index = 0; index < lines.Count; index++)
        {
            if (lines[index] is Line.Count or Line.OwnRecord)
            {
                if (valueIndex >= values.Count)
                {
                    break;
                }
                usageLines.Add((index, values[valueIndex++]));
            }
        }
        var window = usageLines.Where(u => u.Index < windowEnd).Select(u => u.Value).ToList();
        var parent = ParentUsage(c.Parent).Select(u => u.InputTokens).ToList();
        int matched = 0;
        for (int len = 0; len <= Math.Min(parent.Count, window.Count); len++)
        {
            if (parent.Take(len).SequenceEqual(window.Take(len))
                || parent.Skip(parent.Count - len).SequenceEqual(window.Take(len)))
            {
                matched = Math.Max(matched, len);
            }
        }
        var emitted = new List<ulong>();
        for (int ordinal = 0; ordinal < usageLines.Count; ordinal++)
        {
            var (index, value) = usageLines[ordinal];
            bool replayed = index < windowEnd && ordinal < matched;
            bool copied = foreign is { } f && boundary is { } bd && f < index && index < bd;
            if (!replayed && !copied)
            {
                emitted.Add(value);
            }
        }
        bool warned = c.Parent == Parent.Missing && usageLines.Any(u => u.Index < unprovenEnd);
        return (emitted, warned);
    }

    // lines.iter().take(limit).position(predicate)
    private static int? IndexOf(IReadOnlyList<Line> lines, int limit, Func<Line, bool> predicate)
    {
        for (int i = 0; i < Math.Min(limit, lines.Count); i++)
        {
            if (predicate(lines[i]))
            {
                return i;
            }
        }
        return null;
    }

    private static List<List<Line>> Sequences(int maxLen)
    {
        var all = new List<List<Line>> { new() };
        var frontier = new List<List<Line>> { new() };
        for (int i = 0; i < maxLen; i++)
        {
            frontier = frontier.SelectMany(prefix => LINES.Select(line => new List<Line>(prefix) { line })).ToList();
            all.AddRange(frontier);
        }
        return all;
    }

    [Fact]
    public void FilterFollowsTheDocumentedForkRuleForEveryShortRollout()
    {
        var failures = new List<string>();
        foreach (var lines in Sequences(6))
        {
            foreach (var spawned in new[] { false, true })
            {
                foreach (var childKnown in new[] { false, true })
                {
                    foreach (var parent in new[] { Parent.Missing, Parent.Unrelated, Parent.ReplayedAsPrefix, Parent.ReplayedAsSuffix })
                    {
                        var c = new Case(spawned, childKnown, parent);
                        var actual = Run(lines, c);
                        var expected = DocumentedOutcome(lines, c);
                        if (!actual.Emitted.SequenceEqual(expected.Emitted) || actual.Warned != expected.Warned)
                        {
                            failures.Add($"[{string.Join(", ", lines)}] {c}: got [{string.Join(", ", actual.Emitted)}]/{actual.Warned}, documented [{string.Join(", ", expected.Emitted)}]/{expected.Warned}");
                        }
                    }
                }
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count} cases differ, first: {string.Join("\n", failures.Take(10))}");
    }

    [Fact]
    public void ParentMatchingFindsTheLongestPrefixOrSuffix()
    {
        var alphabet = new ulong[] { 1, 2, 3 };
        var words = new List<List<ulong>> { new() };
        var frontier = new List<List<ulong>> { new() };
        for (int i = 0; i < 5; i++)
        {
            frontier = frontier.SelectMany(prefix => alphabet.Select(v => new List<ulong>(prefix) { v })).ToList();
            words.AddRange(frontier);
        }
        foreach (var parentWord in words)
        {
            var parent = parentWord.Select(Usage).ToList();
            foreach (var childWord in words)
            {
                var child = childWord.Select(Usage).ToList();
                int naive = 0;
                for (int len = 0; len <= Math.Min(parent.Count, child.Count); len++)
                {
                    if (parent.Take(len).SequenceEqual(child.Take(len))
                        || parent.Skip(parent.Count - len).SequenceEqual(child.Take(len)))
                    {
                        naive = Math.Max(naive, len);
                    }
                }
                Assert.True(
                    CodexReplayFilter.ReplayedParentLen(parent, child) == naive,
                    $"parent [{string.Join(",", parentWord)}], child [{string.Join(",", childWord)}]");
            }
        }
    }
}
