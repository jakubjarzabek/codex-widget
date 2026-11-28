using CodexUsage.Model;

namespace CodexUsage.Parsing;

// Port of types.rs: enum CodexTimestamp
internal abstract record CodexTimestamp
{
    private CodexTimestamp() { }

    internal sealed record String(string Value) : CodexTimestamp;

    internal sealed record Number(ulong Value) : CodexTimestamp;

    internal sealed record Invalid : CodexTimestamp
    {
        public static readonly Invalid Instance = new();
    }
}

// Ports of the `codex_record!` structs in types.rs. Every `ReadBody` is the macro's `visit_map`:
// keys are matched in document order, a repeated key overwrites the earlier value (even with null/None),
// unknown keys are skipped with IgnoredAny. `Parse` returns null where the Rust parse returns Err.

// Port of types.rs: CodexLogEntry
internal sealed class CodexLogEntry
{
    public string? EntryType { get; set; }
    public CodexTimestamp? Timestamp { get; set; }
    public CodexTimestamp? CreatedAt { get; set; }
    public CodexTimestamp? CreatedAtCamel { get; set; }
    public CodexPayload? Payload { get; set; }
    public CodexResultFields? Data { get; set; }
    public CodexResultFields? Result { get; set; }
    public CodexResultFields? Response { get; set; }
    public CodexUsageCandidate Usage { get; set; }
    public string? Model { get; set; }
    public string? ModelName { get; set; }
    public CodexModelMetadata? Metadata { get; set; }

    // Port of the `JsonText::new(line).parse::<CodexLogEntry>()` call.
    public static CodexLogEntry? Parse(ReadOnlySpan<byte> line)
    {
        return JsonText.TryParse(line, j =>
        {
            j.BeginMapStrict();
            return ReadBody(j);
        }, out CodexLogEntry? entry) ? entry : null;
    }

    internal static CodexLogEntry ReadBody(JsonText j)
    {
        var r = new CodexLogEntry();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "type": r.EntryType = Wire.ReadLossyString(j); break;
                case "timestamp": r.Timestamp = Wire.ReadLossyTimestamp(j); break;
                case "created_at": r.CreatedAt = Wire.ReadLossyTimestamp(j); break;
                case "createdAt": r.CreatedAtCamel = Wire.ReadLossyTimestamp(j); break;
                case "payload": r.Payload = Wire.ReadLossyObject(j, CodexPayload.ReadBody); break;
                case "data": r.Data = Wire.ReadLossyObject(j, CodexResultFields.ReadBody); break;
                case "result": r.Result = Wire.ReadLossyObject(j, CodexResultFields.ReadBody); break;
                case "response": r.Response = Wire.ReadLossyObject(j, CodexResultFields.ReadBody); break;
                case "usage": r.Usage = Wire.ReadDecodedUsage(j); break;
                case "model": r.Model = Wire.ReadLossyString(j); break;
                case "model_name": r.ModelName = Wire.ReadLossyString(j); break;
                case "metadata": r.Metadata = Wire.ReadLossyObject(j, CodexModelMetadata.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexPayload
internal sealed class CodexPayload
{
    public string? PayloadType { get; set; }
    public CodexInfo? Info { get; set; }
    public string? Model { get; set; }
    public string? ModelName { get; set; }
    public string? ResponseId { get; set; }
    public string? ThreadId { get; set; }
    public string? CompactionResponseId { get; set; }
    public CodexUsageCandidate Usage { get; set; }
    public CodexUsageCandidate ThreadTokenUsage { get; set; }
    public CodexModelMetadata? Metadata { get; set; }
    public CodexThreadSettings? ThreadSettings { get; set; }

    internal static CodexPayload ReadBody(JsonText j)
    {
        var r = new CodexPayload();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "type": r.PayloadType = Wire.ReadLossyString(j); break;
                case "info": r.Info = Wire.ReadLossyObject(j, CodexInfo.ReadBody); break;
                case "model": r.Model = Wire.ReadLossyString(j); break;
                case "model_name": r.ModelName = Wire.ReadLossyString(j); break;
                case "response_id": r.ResponseId = Wire.ReadLossyString(j); break;
                case "thread_id": r.ThreadId = Wire.ReadLossyString(j); break;
                case "compaction_response_id": r.CompactionResponseId = Wire.ReadLossyString(j); break;
                case "usage": r.Usage = Wire.ReadDecodedUsage(j); break;
                case "thread_token_usage": r.ThreadTokenUsage = Wire.ReadLossyRawUsage(j); break;
                case "metadata": r.Metadata = Wire.ReadLossyObject(j, CodexModelMetadata.ReadBody); break;
                case "thread_settings": r.ThreadSettings = Wire.ReadLossyObject(j, CodexThreadSettings.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexThreadSettings
internal sealed class CodexThreadSettings
{
    public string? ServiceTier { get; set; }

    internal static CodexThreadSettings ReadBody(JsonText j)
    {
        var r = new CodexThreadSettings();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "service_tier": r.ServiceTier = Wire.ReadLossyString(j); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexInfo
internal sealed class CodexInfo
{
    public CodexUsageCandidate LastTokenUsage { get; set; }
    public CodexUsageCandidate TotalTokenUsage { get; set; }
    public string? Model { get; set; }
    public string? ModelName { get; set; }
    public CodexModelMetadata? Metadata { get; set; }

    internal static CodexInfo ReadBody(JsonText j)
    {
        var r = new CodexInfo();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "last_token_usage": r.LastTokenUsage = Wire.ReadLossyRawUsage(j); break;
                case "total_token_usage": r.TotalTokenUsage = Wire.ReadLossyRawUsage(j); break;
                case "model": r.Model = Wire.ReadLossyString(j); break;
                case "model_name": r.ModelName = Wire.ReadLossyString(j); break;
                case "metadata": r.Metadata = Wire.ReadLossyObject(j, CodexModelMetadata.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexResultFields
internal sealed class CodexResultFields
{
    public CodexTimestamp? Timestamp { get; set; }
    public CodexTimestamp? CreatedAt { get; set; }
    public CodexTimestamp? CreatedAtCamel { get; set; }
    public CodexUsageCandidate Usage { get; set; }
    public string? Model { get; set; }
    public string? ModelName { get; set; }
    public CodexModelMetadata? Metadata { get; set; }

    internal static CodexResultFields ReadBody(JsonText j)
    {
        var r = new CodexResultFields();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "timestamp": r.Timestamp = Wire.ReadLossyTimestamp(j); break;
                case "created_at": r.CreatedAt = Wire.ReadLossyTimestamp(j); break;
                case "createdAt": r.CreatedAtCamel = Wire.ReadLossyTimestamp(j); break;
                case "usage": r.Usage = Wire.ReadDecodedUsage(j); break;
                case "model": r.Model = Wire.ReadLossyString(j); break;
                case "model_name": r.ModelName = Wire.ReadLossyString(j); break;
                case "metadata": r.Metadata = Wire.ReadLossyObject(j, CodexModelMetadata.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexModelMetadata
internal sealed class CodexModelMetadata
{
    public string? Model { get; set; }

    internal static CodexModelMetadata ReadBody(JsonText j)
    {
        var r = new CodexModelMetadata();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "model": r.Model = Wire.ReadLossyString(j); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexSessionMeta
internal sealed class CodexSessionMeta
{
    public string? EntryType { get; set; }
    public CodexTimestamp? Timestamp { get; set; }
    public CodexSessionMetaPayload? Payload { get; set; }

    // Port of the `JsonText::new(line).parse::<CodexSessionMeta>()` call.
    public static CodexSessionMeta? Parse(ReadOnlySpan<byte> line)
    {
        return JsonText.TryParse(line, j =>
        {
            j.BeginMapStrict();
            return ReadBody(j);
        }, out CodexSessionMeta? meta) ? meta : null;
    }

    internal static CodexSessionMeta ReadBody(JsonText j)
    {
        var r = new CodexSessionMeta();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "type": r.EntryType = Wire.ReadLossyString(j); break;
                case "timestamp": r.Timestamp = Wire.ReadLossyTimestamp(j); break;
                case "payload": r.Payload = Wire.ReadLossyObject(j, CodexSessionMetaPayload.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexSessionMetaPayload
internal sealed class CodexSessionMetaPayload
{
    public string? Id { get; set; }
    public string? ForkedFromId { get; set; }
    public CodexHistoryBase? HistoryBase { get; set; }
    public CodexSessionSource? Source { get; set; }

    internal static CodexSessionMetaPayload ReadBody(JsonText j)
    {
        var r = new CodexSessionMetaPayload();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "id": r.Id = Wire.ReadLossyString(j); break;
                case "forked_from_id": r.ForkedFromId = Wire.ReadLossyString(j); break;
                case "history_base": r.HistoryBase = Wire.ReadLossyObject(j, CodexHistoryBase.ReadBody); break;
                case "source": r.Source = Wire.ReadLossyObject(j, CodexSessionSource.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexHistoryBase (a plain `#[derive(Deserialize)]` struct with no fields: any object)
internal sealed class CodexHistoryBase
{
    internal static CodexHistoryBase ReadBody(JsonText j)
    {
        bool first = true;
        while (j.NextKey(ref first, out _))
        {
            j.IgnoreValue();
        }
        j.EndMap();
        return new CodexHistoryBase();
    }
}

// Port of types.rs: CodexSessionSource
internal sealed class CodexSessionSource
{
    public CodexSubagent? Subagent { get; set; }

    internal static CodexSessionSource ReadBody(JsonText j)
    {
        var r = new CodexSessionSource();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "subagent": r.Subagent = Wire.ReadLossyObject(j, CodexSubagent.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexSubagent
internal sealed class CodexSubagent
{
    public CodexThreadSpawn? ThreadSpawn { get; set; }

    internal static CodexSubagent ReadBody(JsonText j)
    {
        var r = new CodexSubagent();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "thread_spawn": r.ThreadSpawn = Wire.ReadLossyObject(j, CodexThreadSpawn.ReadBody); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}

// Port of types.rs: CodexThreadSpawn
internal sealed class CodexThreadSpawn
{
    public string? ParentThreadId { get; set; }

    internal static CodexThreadSpawn ReadBody(JsonText j)
    {
        var r = new CodexThreadSpawn();
        bool first = true;
        while (j.NextKey(ref first, out var key))
        {
            switch (key)
            {
                case "parent_thread_id": r.ParentThreadId = Wire.ReadLossyString(j); break;
                default: j.IgnoreValue(); break;
            }
        }
        j.EndMap();
        return r;
    }
}
