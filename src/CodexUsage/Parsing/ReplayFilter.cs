using CodexUsage.Model;

namespace CodexUsage.Parsing;

// Port of replay_filter.rs: CodexOwnershipMarker
internal enum CodexOwnershipMarker
{
    UsageRecord,
    ThreadSettings,
}

// Port of replay_filter.rs: CodexReplayResolution (Deterministic == default)
internal readonly record struct CodexReplayResolution(string? MissingParentId)
{
    public static CodexReplayResolution Deterministic => default;

    public static CodexReplayResolution MissingParent(string parentId) => new(parentId);

    public bool IsMissingParent => MissingParentId is not null;
}

// Port of replay_filter.rs: CodexReplayFilter
internal sealed class CodexReplayFilter
{
    private CodexForkReplay? _fork;
    private List<CodexTokenUsageEvent> _pending = new();
    private int? _ownStart;
    private int? _foreignStart;

    // Port of replay_filter.rs: CodexReplayFilter::new
    public CodexReplayFilter(CodexForkReplay? fork)
    {
        _fork = fork;
    }

    // Port of replay_filter.rs: CodexReplayFilter::is_done
    public bool IsDone => _fork is null;

    // Port of replay_filter.rs: CodexReplayFilter::observe_marker
    public CodexReplayResolution? ObserveMarker(
        CodexOwnershipMarker marker,
        string? threadId,
        Action<CodexTokenUsageEvent> visit)
    {
        if (_fork is not { } fork)
        {
            return null;
        }
        // thread_id.filter(|id| !id.trim().is_empty())
        if (threadId is not null && Wire.RustTrim(threadId).Length == 0)
        {
            threadId = null;
        }
        bool isOwn = threadId is not null && threadId == fork.ChildId;
        if (isOwn)
        {
            _ownStart ??= _pending.Count;
            if (marker == CodexOwnershipMarker.UsageRecord)
            {
                return ResolveLeading(visit);
            }
            return null;
        }
        if (marker == CodexOwnershipMarker.UsageRecord
            && threadId is null
            && fork.EndsAtUsageRecord)
        {
            return ResolveLeading(visit);
        }
        if (threadId is not null && fork.ChildId is not null && _ownStart is null)
        {
            _foreignStart ??= _pending.Count;
        }
        return null;
    }

    // Port of replay_filter.rs: CodexReplayFilter::finish
    public CodexReplayResolution? Finish(Action<CodexTokenUsageEvent> visit)
    {
        if (_fork is null)
        {
            return null;
        }
        return ResolveLeading(visit);
    }

    // Port of replay_filter.rs: CodexReplayFilter::visit
    public void Visit(CodexTokenUsageEvent @event, Action<CodexTokenUsageEvent> visit)
    {
        if (_fork is null)
        {
            visit(@event);
            return;
        }
        _pending.Add(@event);
    }

    // Port of replay_filter.rs: CodexReplayFilter::resolve_leading
    private CodexReplayResolution ResolveLeading(Action<CodexTokenUsageEvent> visit)
    {
        if (_fork is not { } fork)
        {
            return CodexReplayResolution.Deterministic;
        }
        int windowEnd = _ownStart ?? _pending.Count;
        int unprovenEnd;
        int copiedStart;
        int copiedEnd;
        if (_foreignStart is { } foreignStart && _ownStart is { } ownStart)
        {
            unprovenEnd = foreignStart;
            copiedStart = foreignStart;
            copiedEnd = ownStart;
        }
        else
        {
            unprovenEnd = windowEnd;
            copiedStart = 0;
            copiedEnd = 0;
        }

        bool anyReplayable = false;
        for (int i = 0; i < unprovenEnd; i++)
        {
            if (IsReplayable(_pending[i]))
            {
                anyReplayable = true;
                break;
            }
        }
        var resolution = fork.MissingParent is { } parentId && anyReplayable
            ? CodexReplayResolution.MissingParent(parentId)
            : CodexReplayResolution.Deterministic;

        var leading = new List<CodexRawUsage>();
        for (int i = 0; i < windowEnd && leading.Count < fork.ParentUsage.Count; i++)
        {
            if (IsReplayable(_pending[i]))
            {
                leading.Add(_pending[i].RawUsage());
            }
        }
        int inherited = ReplayedParentLen(fork.ParentUsage, leading);
        _fork = null;
        var taken = _pending;
        _pending = new List<CodexTokenUsageEvent>();
        for (int index = 0; index < taken.Count; index++)
        {
            var @event = taken[index];
            if (!IsReplayable(@event))
            {
                visit(@event);
            }
            else if (index < windowEnd && inherited > 0)
            {
                inherited--;
            }
            else if (!(index >= copiedStart && index < copiedEnd))
            {
                visit(@event);
            }
        }
        return resolution;
    }

    // Port of replay_filter.rs: is_replayable
    private static bool IsReplayable(CodexTokenUsageEvent @event) => @event.ResponseId is null;

    // Port of replay_filter.rs: replayed_parent_len
    internal static int ReplayedParentLen(IReadOnlyList<CodexRawUsage> parent, IReadOnlyList<CodexRawUsage> child)
    {
        int prefix = 0;
        int n = Math.Min(parent.Count, child.Count);
        while (prefix < n && parent[prefix] == child[prefix])
        {
            prefix++;
        }
        return Math.Max(prefix, LongestParentSuffixPrefix(parent, child));
    }

    // Port of replay_filter.rs: longest_parent_suffix_prefix
    private static int LongestParentSuffixPrefix(IReadOnlyList<CodexRawUsage> parent, IReadOnlyList<CodexRawUsage> child)
    {
        int patternLen = Math.Min(child.Count, parent.Count);
        if (patternLen == 0)
        {
            return 0;
        }
        var failure = new int[patternLen];
        int matched = 0;
        for (int index = 1; index < patternLen; index++)
        {
            while (matched > 0 && child[index] != child[matched])
            {
                matched = failure[matched - 1];
            }
            if (child[index] == child[matched])
            {
                matched++;
            }
            failure[index] = matched;
        }
        matched = 0;
        for (int i = parent.Count - patternLen; i < parent.Count; i++)
        {
            var usage = parent[i];
            while (matched > 0 && usage != child[matched])
            {
                matched = failure[matched - 1];
            }
            if (usage == child[matched])
            {
                matched++;
                if (matched == patternLen)
                {
                    return matched;
                }
            }
        }
        return matched;
    }
}
