namespace WatchTower15.Internal;

/// <summary>An operation's retry policy (D11), the IR's <c>retry_policy</c>.</summary>
internal enum RetryPolicy
{
    /// <summary>A GET.</summary>
    Read,

    /// <summary>A write marked <c>x-wt15-idempotent</c>, and the ingest pushes.</summary>
    IdempotentWrite,

    /// <summary>Any other write: retried only when the request was never sent.</summary>
    ConnectOnly,
}

/// <summary>An operation's <c>success.shape</c>.</summary>
internal enum OperationShape
{
    /// <summary>An envelope's <c>data</c>.</summary>
    Data,

    /// <summary>A paged list.</summary>
    Page,

    /// <summary>A 204 with no body.</summary>
    Empty,
}

/// <summary>How a paged list is followed (WT15-API-00031 D8).</summary>
internal enum PageForm
{
    /// <summary>Not a list.</summary>
    None,

    /// <summary>A page list, followed by <c>page</c>.</summary>
    Page,

    /// <summary>A time list, followed by <c>cursor</c>.</summary>
    Cursor,

    /// <summary>A list that takes neither: its form is read from its answer.</summary>
    FromAnswer,
}

/// <summary>One row of the internal operation table (D24), copied from the IR by the emitter, never derived again.</summary>
internal sealed class OperationSpec
{
    internal OperationSpec(string id, string method, string path, string[] pathParams, string[] queryParams, string[] bodyFields, bool hasBody, bool paged,
        PageForm pageForm, RetryPolicy retryPolicy, string[] scopes, int status, OperationShape shape, bool idempotent)
    {
        Id = id;
        Method = method;
        Path = path;
        PathParams = pathParams;
        QueryParams = queryParams;
        BodyFields = bodyFields;
        HasBody = hasBody;
        Paged = paged;
        PageForm = pageForm;
        RetryPolicy = retryPolicy;
        Scopes = scopes;
        Status = status;
        Shape = shape;
        Idempotent = idempotent;
    }

    internal string Id { get; }

    internal string Method { get; }

    internal string Path { get; }

    internal IReadOnlyList<string> PathParams { get; }

    internal IReadOnlyList<string> QueryParams { get; }

    internal IReadOnlyList<string> BodyFields { get; }

    internal bool HasBody { get; }

    internal bool Paged { get; }

    internal PageForm PageForm { get; }

    internal RetryPolicy RetryPolicy { get; }

    internal IReadOnlyList<string> Scopes { get; }

    internal int Status { get; }

    internal OperationShape Shape { get; }

    internal bool Idempotent { get; }
}
