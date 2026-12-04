using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using WatchTower15.Internal;

namespace WatchTower15;

public partial class WatchTower15Client
{
    private static readonly string[] RequestMethods = { "GET", "POST", "PUT", "PATCH", "DELETE" };

    private static readonly Regex Placeholder = new(@"\{([A-Za-z0-9_]+)\}", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    private static readonly Regex Integer = new(@"^-?[0-9]+$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>
    /// Calls an operation of the REST API that this SDK version does not generate yet, through the same credentials, retries and errors (D15, PHP's
    /// <c>request()</c>). Every refusal is a <see cref="ClientConfigurationException"/> naming the argument, before anything is sent.
    /// </summary>
    /// <remarks>
    /// <para><paramref name="path"/> is under <c>/v1</c>, starts with <c>/</c> and holds no scheme, <c>..</c>, <c>?</c>, <c>#</c>, <c>%2e</c>, <c>%2f</c> or control
    /// character. Each <c>{placeholder}</c> is filled from <paramref name="parameters"/> (a JSON string or an integer, never empty), which it leaves.</para>
    /// <para>A GET's and a DELETE's remaining parameters go in the query by the generated calls' rule; any other method's, when some remain, as a JSON body.</para>
    /// <para>A POST, PUT and DELETE carry an <c>Idempotency-Key</c> (the caller's, else a UUIDv4) and are retried as idempotent writes; a PATCH carries
    /// none, refuses a caller's key and is retried only when it was never sent; a GET is a read. A 204 answers the envelope <c>{"data": null}</c>.</para>
    /// </remarks>
    /// <param name="method">GET, POST, PUT, PATCH or DELETE.</param>
    /// <param name="path">The path under <c>/v1</c>, its placeholders in braces.</param>
    /// <param name="parameters">The placeholders' values and the query or body; not changed.</param>
    /// <param name="requestOptions">This call's timeout, retries and idempotency key.</param>
    /// <param name="cancellationToken">Cancels the call; its cancellation surfaces unchanged.</param>
    /// <returns>The answer's whole envelope.</returns>
    public virtual async Task<Response<JsonElement>> RequestAsync(HttpMethod method, string path, JsonObject? parameters = null, RequestOptions? requestOptions = null,
        CancellationToken cancellationToken = default)
    {
        var verb = method?.Method.ToUpperInvariant();
        if (verb is null || Array.IndexOf(RequestMethods, verb) < 0)
        {
            throw new ClientConfigurationException($"`method` must be one of {string.Join(", ", RequestMethods)}, not {method?.Method ?? "null"}.");
        }

        if (!IsRequestPath(path))
        {
            throw new ClientConfigurationException(
                "`path` must be a path under /v1 that starts with \"/\" and holds no scheme, \"..\", \"?\", \"#\", encoded dots or slashes, or control characters.");
        }

        if (!Core.Has(CredentialKind.ApiKey))
        {
            throw Credentials.Missing(CredentialKind.ApiKey);
        }

        var remaining = new List<KeyValuePair<string, JsonNode?>>();
        if (parameters is not null)
        {
            foreach (var pair in parameters)
            {
                remaining.Add(pair);
            }
        }

        var filled = Placeholder.Replace(path, match =>
        {
            var name = match.Groups[1].Value;
            var index = remaining.FindIndex(p => string.Equals(p.Key, name, StringComparison.Ordinal));
            var text = index < 0 ? null : PlaceholderText(remaining[index].Value);
            if (string.IsNullOrEmpty(text))
            {
                throw new ClientConfigurationException(
                    $"`path` has the placeholder {{{name}}}, which has no value in `parameters[\"{name}\"]`: a JSON string or an integer, never empty.");
            }

            remaining.RemoveAt(index);
            return QueryBuilder.Encode(text!);
        });
        if (Holds(filled, "{", StringComparison.Ordinal) || Holds(filled, "}", StringComparison.Ordinal))
        {
            throw new ClientConfigurationException("`path` has a placeholder that cannot be filled.");
        }

        var keyed = verb is "POST" or "PUT" or "DELETE";
        var policy = verb == "GET" ? RetryPolicy.Read : keyed ? RetryPolicy.IdempotentWrite : RetryPolicy.ConnectOnly;
        var url = Core.ApiUrl + filled;
        byte[]? body = null;
        if (verb is "GET" or "DELETE")
        {
            var query = new QueryBuilder();
            foreach (var pair in remaining)
            {
                AddQuery(query, pair.Key, pair.Value);
            }

            var text = query.Build();
            url += text.Length == 0 ? string.Empty : "?" + text;
        }
        else if (remaining.Count > 0)
        {
            body = Body(remaining);
        }

        var request = new PipelineRequest("request:" + verb + " " + path, ApiKind.V1, new HttpMethod(verb), url, CredentialKind.ApiKey, policy)
        {
            Body = body,
            TakesCallerKey = keyed,
            IdempotencyKey = keyed ? OperationRunner.NewIdempotencyKey() : null,
            NoContentIsSuccess = true,
        };
        var info = await Pipeline.SendAsync(request, requestOptions, cancellationToken).ConfigureAwait(false);
        return new Response<JsonElement>(Envelope(info), info);
    }

    private static bool IsRequestPath(string? path)
    {
        if (string.IsNullOrEmpty(path) || path![0] != '/')
        {
            return false;
        }

        if (Holds(path, "://", StringComparison.Ordinal) || Holds(path, "..", StringComparison.Ordinal) || Holds(path, "?", StringComparison.Ordinal)
            || Holds(path, "#", StringComparison.Ordinal) || Holds(path, "%2e", StringComparison.OrdinalIgnoreCase) || Holds(path, "%2f", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        foreach (var c in path)
        {
            if (c < 0x20 || c == 0x7f)
            {
                return false;
            }
        }

        return true;
    }

    private static bool Holds(string text, string part, StringComparison comparison)
    {
#if NET
        return text.Contains(part, comparison);
#else
        return text.IndexOf(part, comparison) >= 0;
#endif
    }

    /// <summary>A placeholder's text: a JSON string, or an integer's digits; null for anything else (a boolean, a fraction, an object).</summary>
    private static string? PlaceholderText(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        return value.GetValueKind() switch
        {
            JsonValueKind.String => value.GetValue<string>(),
            JsonValueKind.Number when Integer.IsMatch(value.ToJsonString()) => value.ToJsonString(),
            _ => null,
        };
    }

    /// <summary>One remaining parameter in the query, by D9's rule: null left out, a boolean <c>1</c> or <c>0</c>, a list as <c>name[]=v</c>.</summary>
    private static void AddQuery(QueryBuilder query, string name, JsonNode? node)
    {
        switch (node)
        {
            case null:
                return;
            case JsonArray array:
                query.AddList(name, array.Select(item => item is null ? null : ScalarText(name, item)));
                return;
            default:
                query.Add(name, ScalarText(name, node));
                return;
        }
    }

    private static string ScalarText(string name, JsonNode node)
    {
        var kind = node is JsonValue ? node.GetValueKind() : JsonValueKind.Object;
        return kind switch
        {
            JsonValueKind.String => node.GetValue<string>(),
            JsonValueKind.Number => node.ToJsonString(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => throw new ClientConfigurationException(
                string.Format(CultureInfo.InvariantCulture, "The parameter `{0}` must be a string, a number, a boolean or a list of them.", name)),
        };
    }

    private static byte[] Body(List<KeyValuePair<string, JsonNode?>> remaining)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var pair in remaining)
            {
                writer.WritePropertyName(pair.Key);
                if (pair.Value is null)
                {
                    writer.WriteNullValue();
                }
                else
                {
                    pair.Value.WriteTo(writer);
                }
            }

            writer.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>The answer's envelope; a 204 with no body answers <c>{"data": null}</c> (REQ-06).</summary>
    private static JsonElement Envelope(ResponseInfo info)
    {
        if (info.Body.Length == 0)
        {
            using var empty = JsonDocument.Parse("{\"data\":null}");
            return empty.RootElement.Clone();
        }

        try
        {
            using var document = JsonDocument.Parse(info.Body);
            return document.RootElement.Clone();
        }
        catch (JsonException e)
        {
            throw OperationRunner.Unexpected(info.Operation, info, "the answer does not decode: " + e.Message, e);
        }
    }
}
