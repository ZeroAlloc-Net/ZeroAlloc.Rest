using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using Xunit;
using ZeroAlloc.Rest.Integration.Tests.TestInterfaces;
using ZeroAlloc.Rest.SystemTextJson;

namespace ZeroAlloc.Rest.Integration.Tests;

// HttpError.Headers is backed by a compact read-only map the generated client carries. It must
// answer as the Dictionary of read-only lists it replaced: the same keys, in the same order, with
// the same values, and lookups that ignore case.
public sealed class ErrorHeadersTests
{
    [Fact]
    public async Task Headers_MatchTheDictionaryTheyReplaced_InKeysOrderAndValues()
    {
        var response = ResponseWithManyHeaders();
        var error = await FailAsync(response);

        var expected = CopyAsBefore(response);

        Assert.Equal(expected.Keys.ToArray(), error.Headers.Keys.ToArray());
        Assert.Equal(expected.Keys.ToArray(), error.Headers.Select(kvp => kvp.Key).ToArray());
        Assert.Equal(expected.Count, error.Headers.Count);
        foreach (var (key, values) in expected)
        {
            Assert.Equal(values, error.Headers[key]);
            Assert.Equal(values, error.Headers[key.ToUpperInvariant()]);
            Assert.Equal(values, error.Headers[key.ToLowerInvariant()]);
            Assert.True(error.Headers.ContainsKey(key.ToLowerInvariant()));
        }
        Assert.Equal(expected.Values.Select(v => v.ToArray()), error.Headers.Values.Select(v => v.ToArray()));
    }

    [Fact]
    public async Task Headers_KeepTheValuesOfAMultiValueHeader_InOrder()
    {
        var error = await FailAsync(ResponseWithManyHeaders());

        Assert.Equal(["a", "b", "c"], error.Headers["X-Multi"]);
    }

    // Response headers come first and content headers after; a name in both keeps its first
    // spelling and takes the content header's values, as the dictionary's indexer did.
    [Fact]
    public async Task ANameInBothHeaderSets_KeepsTheFirstSpelling_AndTheLaterValues()
    {
        var response = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) };
        response.Headers.TryAddWithoutValidation("X-Shared", "from-response");
        response.Content.Headers.TryAddWithoutValidation("x-shared", "from-content");
        var error = await FailAsync(response);

        var expected = CopyAsBefore(response);

        Assert.Equal(expected.Keys.ToArray(), error.Headers.Keys.ToArray());
        Assert.Equal("X-Shared", error.Headers.Keys.Single(k => k.StartsWith("X-S", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(["from-content"], error.Headers["X-SHARED"]);
    }

    [Fact]
    public async Task Lookups_OfAbsentNames_BehaveLikeADictionary()
    {
        var error = await FailAsync(ResponseWithManyHeaders());

        Assert.False(error.Headers.TryGetValue("X-Absent", out var absent));
        Assert.Null(absent);
        Assert.False(error.Headers.ContainsKey("X-Absent"));
        Assert.Throws<KeyNotFoundException>(() => error.Headers["X-Absent"]);
        Assert.Throws<ArgumentNullException>(() => error.Headers[null!]);
        Assert.True(error.Headers.TryGetValue("x-request-id", out var present));
        Assert.Equal(["req-9"], present);
    }

    [Fact]
    public async Task AValueList_IsReadOnly_AndTheSameListComesBackOnEveryRead()
    {
        var error = await FailAsync(ResponseWithManyHeaders());

        var list = error.Headers["X-Multi"];
        Assert.Same(list, error.Headers["x-multi"]);
        Assert.Same(list, error.Headers.Single(kvp => string.Equals(kvp.Key, "X-Multi", StringComparison.Ordinal)).Value);
        Assert.IsAssignableFrom<IList<string>>(list);
        Assert.Throws<NotSupportedException>(() => ((IList<string>)list).Add("d"));
        Assert.Throws<NotSupportedException>(() => ((IList<string>)list)[0] = "changed");
    }

    // Content that cannot tell its length has no header, so the response has none at all, and every
    // such error of a client shares one empty map. Reading an error body asks the content for its
    // length, so a response with content that knows it has Content-Length at least.
    [Fact]
    public async Task AResponseWithoutHeaders_GivesAnEmptyMap_ThatIsShared()
    {
        var first = await FailUnreadAsync(NoHeaders(HttpStatusCode.NotFound));
        var second = await FailUnreadAsync(NoHeaders(HttpStatusCode.InternalServerError));

        Assert.Empty(first.Headers);
        Assert.False(first.Headers.TryGetValue("Content-Type", out _));
        Assert.Empty(first.Headers.Keys);
        Assert.Empty(first.Headers.Values);
        Assert.Same(first.Headers, second.Headers);
    }

    [Fact]
    public async Task NoResponse_GivesTheSameEmptyMap()
    {
        using var refusing = new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("refused")))
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        IUnreadFailureApi client = new UnreadFailureApiClient(refusing, new SystemTextJsonSerializer());

        var transport = await client.GetUserResultAsync(1);
        var status = await FailUnreadAsync(NoHeaders(HttpStatusCode.NotFound));

        Assert.Empty(transport.Error.Headers);
        Assert.Same(transport.Error.Headers, status.Headers);
    }

    [Fact]
    public async Task AReadBody_AddsItsContentLength_AsBefore()
    {
        var response = new HttpResponseMessage(HttpStatusCode.NotFound);
        var error = await FailAsync(response);

        Assert.Equal(
            CopyAsBefore(response).Select(kvp => kvp.Key + "=" + string.Join("|", kvp.Value)).ToArray(),
            error.Headers.Select(kvp => kvp.Key + "=" + string.Join("|", kvp.Value)).ToArray());
        Assert.Equal(["0"], error.Headers["content-length"]);
    }

    [Fact]
    public async Task ParsedHeaders_KeepTheTextTheBclEnumerationGives()
    {
        var response = ResponseWithManyHeaders();
        var error = await FailAsync(response);

        // Retry-After and Content-Type are parsed headers: the enumeration prints the parsed value.
        Assert.Equal(CopyAsBefore(response)["Retry-After"], error.Headers["Retry-After"]);
        Assert.Equal(CopyAsBefore(response)["Content-Type"], error.Headers["Content-Type"]);
        Assert.Equal(TimeSpan.FromSeconds(30), error.GetRetryAfter());
    }

    private static HttpResponseMessage NoHeaders(HttpStatusCode status)
        => new(status) { Content = new NoLengthContent() };

    private sealed class NoLengthContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => Task.CompletedTask;

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static HttpResponseMessage ResponseWithManyHeaders()
    {
        var content = new ByteArrayContent("{}"u8.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/problem+json");
        content.Headers.TryAddWithoutValidation("Content-Language", "nl-NL");
        var response = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = content };
        response.Headers.TryAddWithoutValidation("X-Request-Id", "req-9");
        response.Headers.TryAddWithoutValidation("X-Multi", "a");
        response.Headers.TryAddWithoutValidation("X-Multi", "b");
        response.Headers.TryAddWithoutValidation("X-Multi", "c");
        response.Headers.TryAddWithoutValidation("Retry-After", "30");
        response.Headers.TryAddWithoutValidation("Vary", "Accept, Accept-Encoding");
        response.Headers.TryAddWithoutValidation("Server", "stub");
        response.Headers.TryAddWithoutValidation("Date", "Tue, 15 Nov 1994 08:12:31 GMT");
        return response;
    }

    // What the client built before the compact map: one Dictionary that ignores case, response
    // headers then content headers, each value list read-only.
    private static Dictionary<string, IReadOnlyList<string>> CopyAsBefore(HttpResponseMessage response)
    {
        var copy = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var kvp in response.Headers)
            copy[kvp.Key] = new List<string>(kvp.Value).AsReadOnly();
        foreach (var kvp in response.Content.Headers)
            copy[kvp.Key] = new List<string>(kvp.Value).AsReadOnly();
        return copy;
    }

    private static async Task<HttpError> FailUnreadAsync(HttpResponseMessage response)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(response)))
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        IUnreadFailureApi client = new UnreadFailureApiClient(http, new SystemTextJsonSerializer());
        var result = await client.GetUserResultAsync(1).ConfigureAwait(false);
        Assert.True(result.IsFailure);
        return result.Error;
    }

    private static async Task<HttpError> FailAsync(HttpResponseMessage response)
    {
        using var http = new HttpClient(new StubHandler((_, _) => Task.FromResult(response)))
        {
            BaseAddress = new Uri("http://localhost/"),
        };
        IUserApi client = new UserApiClient(http, new SystemTextJsonSerializer());
        var result = await client.GetUserResultAsync(1).ConfigureAwait(false);
        Assert.True(result.IsFailure);
        return result.Error;
    }
}
