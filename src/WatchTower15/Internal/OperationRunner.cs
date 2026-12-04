using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace WatchTower15.Internal;

/// <summary>
/// The hand-written half of the seam (D24): each generated method is one call to it, by the operation's <c>success.shape</c>. It sends through the
/// client's pipeline (credentials, retries by the table's policy, keys, pacing) and decodes through the generated JSON context.
/// </summary>
internal sealed class OperationRunner
{
    private readonly ClientCore _core;
    private readonly HttpPipeline _pipeline;

    internal OperationRunner(ClientCore core, HttpPipeline pipeline)
    {
        _core = core;
        _pipeline = pipeline;
    }

    /// <summary>An operation answering an envelope's <c>data</c>.</summary>
    internal async Task<Response<T>> SendAsync<T>(OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> typeInfo,
        RequestOptions? requestOptions, CancellationToken cancellationToken)
    {
        var request = Build(operation, pathValues, options, null);
        var info = await _pipeline.SendAsync(request, requestOptions, cancellationToken).ConfigureAwait(false);
        return new Response<T>(DecodeData(operation.Id, info, typeInfo), info);
    }

    /// <summary>An operation answering a 204 with no body.</summary>
    internal async Task<Response> SendEmptyAsync(OperationSpec operation, string[] pathValues, IOperationOptions? options, RequestOptions? requestOptions,
        CancellationToken cancellationToken)
    {
        var request = Build(operation, pathValues, options, null);
        var info = await _pipeline.SendAsync(request, requestOptions, cancellationToken).ConfigureAwait(false);
        return new Response(info);
    }

    /// <summary>A paged list: nothing is sent until it is enumerated.</summary>
    internal AsyncPageable<T> Page<T>(OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> itemTypeInfo,
        RequestOptions? requestOptions, CancellationToken cancellationToken)
        where T : notnull => throw new NotImplementedException();

    /// <summary>A paged list whose envelope carries a typed <c>meta</c>.</summary>
    internal AsyncPageable<T, TMeta> Page<T, TMeta>(OperationSpec operation, string[] pathValues, IOperationOptions? options, JsonTypeInfo<T> itemTypeInfo,
        JsonTypeInfo<TMeta> metaTypeInfo, RequestOptions? requestOptions, CancellationToken cancellationToken)
        where T : notnull => throw new NotImplementedException();

    /// <summary>A new <c>Idempotency-Key</c>: a random UUIDv4, made once per call and reused on every retry (D12).</summary>
    internal static string NewIdempotencyKey() => Guid.NewGuid().ToString("D");

    /// <summary>
    /// The request of one call, everything checked before anything is sent (PHP's <c>run()</c>): the API key held; each path value non-empty and
    /// encoded; the query by D9's rule, <paramref name="adjustQuery"/> changing it for a next page; a body when the operation declares one
    /// (<c>{}</c> when no field is set); a write keyed, the caller's key or a new UUIDv4, under the table's policy (D12).
    /// </summary>
    internal PipelineRequest Build(OperationSpec operation, string[] pathValues, IOperationOptions? options, Action<QueryBuilder>? adjustQuery)
    {
        if (!_core.Has(CredentialKind.ApiKey))
        {
            throw Credentials.Missing(CredentialKind.ApiKey);
        }

        var path = operation.Path;
        for (var i = 0; i < operation.PathParams.Count; i++)
        {
            var name = operation.PathParams[i];
            var value = i < pathValues.Length ? pathValues[i] : null;
            if (string.IsNullOrEmpty(value))
            {
                throw new ClientConfigurationException(
                    string.Format(CultureInfo.InvariantCulture, "The path argument `{0}` of {1} must not be empty.", name, operation.Id));
            }

            path = path.Replace("{" + name + "}", QueryBuilder.Encode(value!));
        }

        var query = new QueryBuilder();
        options?.WriteQuery(query);
        adjustQuery?.Invoke(query);
        var text = query.Build();
        var url = _core.ApiUrl + path + (text.Length == 0 ? string.Empty : "?" + text);

        var write = !string.Equals(operation.Method, "GET", StringComparison.Ordinal);
        var request = new PipelineRequest(operation.Id, ApiKind.V1, new HttpMethod(operation.Method), url, CredentialKind.ApiKey, operation.RetryPolicy)
        {
            TakesCallerKey = write,
            IdempotencyKey = write ? NewIdempotencyKey() : null,
            NoContentIsSuccess = operation.Shape == OperationShape.Empty,
        };
        if (operation.HasBody)
        {
            request.Body = Body(options);
        }

        return request;
    }

    /// <summary>The envelope's <c>data</c> decoded; a missing or null <c>data</c>, or one that does not decode, is <see cref="UnexpectedResponseException"/>.</summary>
    internal static T DecodeData<T>(string operation, ResponseInfo info, JsonTypeInfo<T> typeInfo)
    {
        try
        {
            using var document = JsonDocument.Parse(info.Body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("data", out var data)
                || data.ValueKind == JsonValueKind.Null)
            {
                throw Unexpected(operation, info, "the answer holds no data", null);
            }

            var value = data.Deserialize(typeInfo);
            return value is null ? throw Unexpected(operation, info, "the answer holds no data", null) : value;
        }
        catch (JsonException e)
        {
            throw Unexpected(operation, info, "the answer does not decode: " + e.Message, e);
        }
    }

    /// <summary>The exception of a success by status and shape whose body does not hold what the operation promises.</summary>
    internal static UnexpectedResponseException Unexpected(string operation, ResponseInfo info, string why, Exception? inner)
    {
        var message = string.Format(CultureInfo.InvariantCulture, "WatchTower15 API: {0}: {1} (HTTP {2}{3}).", operation, why, info.Status,
            info.RequestId is null ? string.Empty : ", request " + info.RequestId);
        var exception = inner is null ? new UnexpectedResponseException(message) : new UnexpectedResponseException(message, inner);
        exception.Status = info.Status;
        exception.Operation = operation;
        exception.RequestId = info.RequestId;
        exception.Headers = info.Headers;
        info.Headers.TryGetValue("Content-Type", out var contentType);
        exception.ContentType = contentType is { Count: > 0 } ? contentType[0] : null;
        return exception;
    }

    private static byte[] Body(IOperationOptions? options)
    {
        if (options is null)
        {
            return new byte[] { (byte)'{', (byte)'}' };
        }

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            options.WriteBody(writer);
        }

        return stream.ToArray();
    }
}
