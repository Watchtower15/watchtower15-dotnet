using System.Text.Json.Serialization.Metadata;

namespace WatchTower15.Internal;

/// <summary>
/// The hand-written half of the seam (D24): each generated method is one call to it, by the operation's <c>success.shape</c>. It sends through the
/// client's pipeline (credentials, retries by the table's policy, keys, pacing) and decodes through the generated JSON context.
/// </summary>
internal sealed class OperationRunner
{
    /// <summary>An operation answering an envelope's <c>data</c>.</summary>
    internal Task<Response<T>> SendAsync<T>(OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> typeInfo,
        RequestOptions? requestOptions, CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <summary>An operation answering a 204 with no body.</summary>
    internal Task<Response> SendEmptyAsync(OperationSpec operation, string[] pathValues, IOperationOptions? options, RequestOptions? requestOptions,
        CancellationToken cancellationToken) => throw new NotImplementedException();

    /// <summary>A paged list: nothing is sent until it is enumerated.</summary>
    internal AsyncPageable<T> Page<T>(OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> itemTypeInfo,
        RequestOptions? requestOptions, CancellationToken cancellationToken)
        where T : notnull => throw new NotImplementedException();

    /// <summary>A paged list whose envelope carries a typed <c>meta</c>.</summary>
    internal AsyncPageable<T, TMeta> Page<T, TMeta>(OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> itemTypeInfo,
        JsonTypeInfo<TMeta> metaTypeInfo, RequestOptions? requestOptions, CancellationToken cancellationToken)
        where T : notnull => throw new NotImplementedException();
}
